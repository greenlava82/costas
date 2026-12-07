// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Globalization;
using Ft8Client.App.Engine;
using Ft8Client.App.Remote;
using Ft8Client.App.Services;
using Ft8Client.App.Services.Notifications;
using Ft8Client.Audio.Backends;
using Ft8Client.Audio.Dsp;
using Ft8Client.Audio.Timing;
using Ft8Client.Core;
using Ft8Client.Core.Wspr;
using Ft8Client.Core.Bands;
using Ft8Client.Core.Decoding;
using Ft8Client.Core.Geo;
using Ft8Client.Core.Services;
using Ft8Client.Core.Time;
using Ft8Client.Core.Transmit;
using Ft8Client.Data;
using Ft8Client.Data.Adif;
using Ft8Client.Data.Database;
using Ft8Client.Data.Log;
using Ft8Client.Data.Neighbours;
using Ft8Client.Data.Reference;
using Ft8Client.Data.Secrets;
using Ft8Client.Data.Settings;
using Ft8Client.Decoding;
using Ft8Client.Integrations.Crash;
using Ft8Client.Integrations.Net;
using Ft8Client.Integrations.Time;
using Ft8Client.Integrations.Usage;
using Ft8Client.Rig;
using Ft8Client.Rig.DxLab;
using Serilog;
using Ft8Client.App.Localization;

namespace Ft8Client.App;

/// <summary>
/// Composition root: builds and owns every service. Simulation is the default when no radio is configured; nothing is
/// keyed at start-up.
/// </summary>
public sealed class AppHost : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly List<IDisposable> _disposables = [];
    private static readonly TimeSpan RecoveryInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RecoveryRetry = TimeSpan.FromSeconds(10);
    private readonly SemaphoreSlim _deviceLock = new(1, 1);
    private IAudioInput? _input;
    private volatile bool _inputDown;
    private SlotRecorder? _recorder;
    private DateTime _inputRetryUtc;
    private DateTime _outputRetryUtc;
    private DateTime _rigRetryUtc;
    // The radio is set up but could not be opened (switched off at start, say): retried until it opens.
    private volatile bool _rigRetry;
    private IAudioOutput? _output;
    private Jt9PersistentDecoder? _decoder;
    private NullAudioOutput? _mutedOutput;
    private volatile ServiceStatus? _rigOpenStatus;
    private CapturePump? _pump;
    private SimulatedKeyboardAudio? _keyboardSim;
    private KeyboardRadio _keyboardRadio = new();
    private int _keyboardRadioBusy;
    private ChimePlayer? _chime;
    private DesktopNotifications? _notifications;
    private SlotLoop? _loop;
    private WorkQueue? _work;
    private WorkQueue? _stats;
    private IRig _rig;
    private string? _rigKey;
    // Costas's own retunes running, and how many have finished: a poll that read the radio before or during one of them
    // must not take the old frequency for the operator changing band by hand.
    private int _retunesRunning;
    private int _retunesDone;
    private string? _inputId;
    private string? _outputId;
    private string? _audioProblem;
    private DateTime _usageDay;
    private DateTime _usageStartedUtc;
    private int _usageContacts;
    private UsageHistory? _usageHistory;
    private Dictionary<string, object>? _pendingRadioUsage;
    private readonly UsageThrottle _usageThrottle = new(TimeSpan.FromHours(1));
    private readonly DecodeHealthStats _decodeHealth = new();

    // Usage events whose first use on this computer is reported once ("feature_first_use"), to see how many installs
    // ever try each feature. Views and windows count by name, logged contacts by mode.
    private static readonly HashSet<string> TrackedFeatures = new(StringComparer.Ordinal)
    {
        "station_called", "cq_started", "caller_answered", "caller_dismissed", "call_when_free", "auto_call_started", "hunt_added", "call_blocked",
        "hunt_go", "cluster_go", "tune", "contest_start", "contest_export", "macro_sent", "remote_connected", "remote_action", "view_opened",
        "window_opened", "contact_logged",
    };

    // Services whose health changes are counted: the logbooks and the online feeds.
    private static readonly HashSet<string> TrackedServices = new(StringComparer.Ordinal)
    {
        ServiceNames.Qrz, ServiceNames.Lotw, ServiceNames.Eqsl, ServiceNames.ClubLog, ServiceNames.HrdLog, ServiceNames.Wsprnet, ServiceNames.Cloudlog,
        ServiceNames.Psk,
        ServiceNames.Rbn, ServiceNames.Cluster, ServiceNames.Pota, ServiceNames.Dxpeditions, ServiceNames.LogCopy,
    };
    private TaskCompletionSource _clockRecheck = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private AppHost(CommandLine args, AppPaths paths, AppSettingsAccessor settings)
    {
        Args = args;
        Paths = paths;
        Settings = settings;
        CorrectedClock = new CorrectedClock(SystemClock.Instance);
        Clock = CorrectedClock;
        Guard = new ChildProcessGuard();
        Secrets = args.Secrets ?? SecretStoreFactory.Create();
        Database = new SqliteDatabase(paths.Database);
        Qsos = new QsoRepository(Database);
        Uploads = new UploadQueueRepository(Database);
        EqslInbox = new EqslInboxRepository(Database);
        SyncState = new SyncStateRepository(Database);
        Cache = new CallsignCacheRepository(Database);
        Spots = new SpotRepository(Database);
        WsprSpots = new WsprSpotRepository(Database);
        BandStats = new BandStatRepository(Database);
        Countries = ReferenceData.LoadCountries(paths);
        Frequencies = ReferenceData.LoadFrequencies(paths);
        Frequencies.Licence = SettingsMapper.Licence(Settings.Current);
        _rig = new SimulatedRig(Clock);
    }

    /// <summary>Command line.</summary>
    public CommandLine Args { get; }

    /// <summary>Data folders.</summary>
    public AppPaths Paths { get; }

    /// <summary>Settings.</summary>
    public AppSettingsAccessor Settings { get; }

    /// <summary>Clock: the PC clock plus the correction from internet time, when that is on.</summary>
    public IClock Clock { get; }

    /// <summary>The same clock, for its correction.</summary>
    public CorrectedClock CorrectedClock { get; }

    /// <summary>Child process guard.</summary>
    public ChildProcessGuard Guard { get; }

    /// <summary>Credential store.</summary>
    public ISecretStore Secrets { get; }

    /// <summary>Database.</summary>
    public SqliteDatabase Database { get; }

    /// <summary>Contacts.</summary>
    public QsoRepository Qsos { get; }

    /// <summary>Upload queue.</summary>
    public UploadQueueRepository Uploads { get; }

    /// <summary>Holds just-logged contacts back from QRZ, eQSL, LoTW and UDP while they can still be corrected.</summary>
    public LogHold LogHold { get; private set; } = null!;

    /// <summary>Persisted incoming eQSL cards.</summary>
    public EqslInboxRepository EqslInbox { get; }

    /// <summary>Sync state.</summary>
    public SyncStateRepository SyncState { get; }

    /// <summary>Lookup cache.</summary>
    public CallsignCacheRepository Cache { get; }

    /// <summary>Reports of my signal.</summary>
    public SpotRepository Spots { get; }

    /// <summary>WSPR signals heard (docs/10-wspr.md).</summary>
    public WsprSpotRepository WsprSpots { get; }

    /// <summary>Per-slot decode counts.</summary>
    public BandStatRepository BandStats { get; }

    /// <summary>Country file.</summary>
    public CountryFile Countries { get; }

    /// <summary>Frequency table.</summary>
    public FrequencyTable Frequencies { get; }

    /// <summary>True when running without a radio (no radio configured, or --simulate).</summary>
    public bool Simulating { get; private set; }

    /// <summary>What the app runs against (decided at start-up).</summary>
    public StartupPlan Plan { get; private set; } = null!;

    /// <summary>The session.</summary>
    public Session Session { get; private set; } = null!;

    /// <summary>The transmitter.</summary>
    public Transmitter Transmitter { get; private set; } = null!;

    /// <summary>The transmit audio level per band, adjusted from the radio's ALC when automatic level is on.</summary>
    public TxLevelController TxLevel { get; private set; } = null!;

    /// <summary>Reads ALC and SWR while transmitting.</summary>
    public TxMeterMonitor TxMeters { get; private set; } = null!;

    /// <summary>The slot clock.</summary>
    public SlotClock SlotClock { get; private set; } = null!;

    /// <summary>Reads PSK (and later RTTY) from the continuous audio while the session is in a keyboard mode.</summary>
    public KeyboardSession Keyboard { get; private set; } = null!;

    /// <summary>QRZ background work.</summary>
    public QrzService Qrz { get; private set; } = null!;

    /// <summary>Optional eQSL uploads.</summary>
    public EqslService Eqsl { get; private set; } = null!;

    /// <summary>Optional Wavelog or Cloudlog uploads.</summary>
    public CloudlogService Cloudlog { get; private set; } = null!;

    /// <summary>Optional Club Log real-time uploads.</summary>
    public ClubLogService ClubLog { get; private set; } = null!;

    /// <summary>HRDLog.net uploads.</summary>
    public HrdLogService HrdLog { get; private set; } = null!;

    /// <summary>Optional WSPRnet uploads of the WSPR signals heard.</summary>
    public WsprnetService Wsprnet { get; private set; } = null!;

    /// <summary>Publishing station events to the operator's MQTT broker.</summary>
    public MqttService Mqtt { get; private set; } = null!;

    /// <summary>
    /// Costas's Club Log application key, from the build (CI's CLUBLOG_API_KEY secret; Club Log asks that keys stay out of
    /// public repositories). Null in a build without it, where Club Log uploads cannot run.
    /// </summary>
    public static string? ClubLogApiKey { get; } = BuildValue("ClubLogApiKey")?.Trim() is { Length: > 0 } k ? k : null;

    /// <summary>Decode journal and WAV saving (null in simulation).</summary>
    public RecordingService? Recording { get; private set; }

    /// <summary>LoTW confirmations, uploads and user list.</summary>
    public LotwService Lotw { get; private set; } = null!;

    /// <summary>The Hunt list and its alerts.</summary>
    public HuntService Hunt { get; private set; } = null!;

    /// <summary>Club Log's most-wanted list for the rarity meter.</summary>
    public MostWantedService MostWanted { get; private set; } = null!;

    /// <summary>Daily history of the comparison with stations near me.</summary>
    public NeighbourHistoryService NeighbourHistory { get; private set; } = null!;
    /// <summary>POTA spots and worked parks, for the park line under Why.</summary>
    public PotaService Pota { get; private set; } = null!;

    /// <summary>NG3K's announced DXpeditions.</summary>
    public DxpeditionService Dxpeditions { get; private set; } = null!;

    /// <summary>Update checks.</summary>
    public UpdateService Updates { get; private set; } = null!;

    /// <summary>Anonymous usage statistics (Aptabase): off in simulation and when turned off in Settings, Privacy.</summary>
    public UsageReporter Usage { get; private set; } = null!;

    /// <summary>The Aptabase app key this build was made with (from CI), or null: then no statistics are sent.</summary>
    public static string? UsageAppKey { get; } =
        typeof(AppHost).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "AptabaseAppKey")?.Value is { Length: > 0 } k && AptabaseClient.HostFor(k) is not null ? k.Trim() : null;

    /// <summary>Crash and error reports (Sentry), or null when this build has none or they were off at start.</summary>
    public CrashReporter? Crashes { get; private init; }

    /// <summary>The Sentry DSN this build was made with (from CI), or null: then no crash reports are sent.</summary>
    public static string? CrashDsn { get; } = BuildValue("SentryDsn")?.Trim();

    /// <summary>The form relay that Report a problem posts to (from CI's <c>FEEDBACK_URL</c>), or null: then only email and Copy are offered.</summary>
    public static Uri? FeedbackEndpoint { get; } = Ft8Client.Integrations.Feedback.FeedbackClient.EndpointFrom(BuildValue("FeedbackUrl"));

    /// <summary>The address Report a problem's email button writes to (from CI's <c>FEEDBACK_EMAIL</c>), or null.</summary>
    public static string? FeedbackEmail { get; } =
        BuildValue("FeedbackEmail") is { } e && Ft8Client.Integrations.Feedback.FeedbackMail.IsAddress(e) ? e.Trim() : null;

    private static string? BuildValue(string key) =>
        typeof(AppHost).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value is { Length: > 0 } v ? v : null;

    /// <summary>WSJT-X UDP interop.</summary>
    public UdpInteropService Udp { get; private set; } = null!;

    /// <summary>Logged contacts sent to loggers as ADIF over UDP or through N3FJP's API.</summary>
    public LoggerLinkService Loggers { get; private set; } = null!;

    /// <summary>
    /// Sends a contact from the log to every logger that is set up again (Log view, "Send to loggers again"): WSJT-X UDP,
    /// ADIF over UDP and N3FJP. Returns what was sent, or why nothing was.
    /// </summary>
    /// <param name="q">The contact.</param>
    public async Task<string> ResendToLoggersAsync(QsoRecord q)
    {
        var lines = new List<string>();
        if (Settings.Current.Udp.Enabled && Udp is not null) lines.Add(Udp.Resend(q));
        if (Loggers is not null && await Loggers.ResendAsync(q).ConfigureAwait(false) is { Length: > 0 } other) lines.Add(other);
        return lines.Count > 0
            ? string.Join(" ", lines)
            : Loc.T("Nothing is set up to receive logged contacts. Turn on WSJT-X UDP, ADIF over UDP or N3FJP in Settings › Other programs, then try again.");
    }

    /// <summary>The read-only shared CAT port for other programs.</summary>
    public CatShareService CatShare { get; private set; } = null!;

    /// <summary>The radio's transmit power setting, for the desk and the phone.</summary>
    public RadioPowerService RadioPower { get; private set; } = null!;

    /// <summary>The radio's receive and tuner settings, for the phone's Radio tab.</summary>
    public RadioControlsService RadioControls { get; private set; } = null!;

    /// <summary>The amplifier and tuner paired with a FlexRadio, through the radio's own API.</summary>
    public FlexAccessoryService Accessories { get; private set; } = null!;

    private int _disposeStarted;

    /// <summary>Remote control from a phone on the home network.</summary>
    public RemoteControlService Remote { get; private set; } = null!;

    /// <summary>PSK Reporter feed, query and uploads.</summary>
    public PskReporterService Psk { get; private set; } = null!;

    /// <summary>Reverse Beacon Network spots of my callsign.</summary>
    public ReverseBeaconService Rbn { get; private set; } = null!;

    /// <summary>DX cluster spots (display only).</summary>
    public DxClusterService Cluster { get; private set; } = null!;

    /// <summary>The audio backend.</summary>
    public IAudioBackend AudioBackend { get; private set; } = new NullAudioBackend();

    /// <summary>Desktop notifications for Hunt list alerts and callers. No backend until the app picks one.</summary>
    public DesktopNotifications Notifications => _notifications ??= new DesktopNotifications(() => SettingsMapper.Notifications(Settings.Current), Clock);

    /// <summary>The new-caller chime.</summary>
    public ChimePlayer Chime => _chime ??= new ChimePlayer(() => AudioBackend, () => Settings.Current.Profile.Audio.OutputId);

    /// <summary>The capture pump, when live audio is running (input level, dropouts).</summary>
    public CapturePump? Pump => _pump;

    /// <summary>The radio.</summary>
    public IRig Rig => _rig;

    /// <summary>jt9 path in use, or null.</summary>
    public string? Jt9Path { get; private set; }

    /// <summary>The jt9 host, when jt9 was found: how it runs and how often it was started.</summary>
    public Jt9PersistentDecoder? Decoder => _decoder;

    /// <summary>Measured SNTP result.</summary>
    public SntpResult? Sntp { get; private set; }

    /// <summary>This copy's hold on the data folder; released last on shutdown.</summary>
    public SingleInstance? Instance { get; private init; }

    /// <summary>Builds everything and starts receiving. Throws <see cref="AlreadyRunningException"/> if another copy has the data folder.</summary>
    public static async Task<AppHost> StartAsync(CommandLine args)
    {
        var paths = args.Home is null ? AppPaths.Default() : new AppPaths(args.Home);
        // Builds from before the rename to Costas kept their data under the old name: bring it across once.
        string? migrated = null;
        Exception? migrationError = null;
        if (args.Home is null && !AppPaths.RootFromEnvironment)
        {
            try
            {
                migrated = LegacyMigration.MigrateFolder(paths.Root, AppPaths.LegacyRoot());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                migrationError = ex;
            }
        }
        paths.EnsureCreated();
        // Before the log file and the database are opened: a second copy must not touch either.
        var instance = SingleInstance.TryAcquire(paths.Root) ?? throw new AlreadyRunningException(paths.Root);
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(paths.Logs, "app-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
            // Warnings and errors also go to Sentry Logs, scrubbed, once crash reports have started (same switch).
            .WriteTo.Sink(new SentryLogSink(), Serilog.Events.LogEventLevel.Warning)
            .CreateLogger();
        if (migrated is not null) Log.Information("{Note}", migrated);
        if (migrationError is not null) Log.Warning(migrationError, "Could not bring data across from {Legacy}", AppPaths.LegacyRoot());
        var store = new SettingsStore(paths.Settings);
        var settings = new AppSettingsAccessor(store, store.Load());
        if (store.LoadProblem is { } settingsProblem) Log.Warning("{Problem}", settingsProblem);
        // The app's text language, before any text is made: it is read once, so a change in Settings takes a restart.
        Loc.UseAtStart(Translations.Load(UiLanguage.Resolve(settings.Current.Appearance.Language, SystemLanguage.Code())));
        // Before anything else can fail, so a crash while starting is reported too. Simulation is known for sure only
        // once the host has read its plan; until then the command line says.
        AppHost? started = null;
        var crashes = StartCrashReports(paths, settings, () => started?.Simulating ?? args.SimulateFolder is not null);
        var host = new AppHost(args, paths, settings) { Crashes = crashes, Instance = instance };
        started = host;
        await host.InitializeAsync().ConfigureAwait(false);
        return host;
    }

    private async Task InitializeAsync()
    {
        var s = Settings.Current;
        Log.Information("{Product} {Version} starting; data in {Root}", AppInfo.ProductName, AppInfo.Version, Paths.Root);
        try
        {
            var moved = LegacyMigration.MigrateSecrets(Secrets, s.Profiles.Select(p => p.Id));
            if (moved > 0) Log.Information("Moved {Count} saved credentials to their new names", moved);
            var split = LegacyMigration.SplitLotwPassword(Secrets, s.Profiles.Select(p => p.Id));
            if (split > 0) Log.Information("Gave {Count} station profiles their own copy of the LoTW password", split);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            Log.Warning(ex, "Could not move saved credentials to their new names");
        }
        Jt9Decoder.CleanTempRoot(Paths.Temp);
        WsprdDecoder.CleanTempRoot(Paths.Temp);

        // Each jt9 found is tried until one starts, so a bundled copy that cannot run here gives way to an installed one.
        Jt9Path = Jt9Locator.Find(s.Paths.Jt9, path =>
        {
            if (Jt9Locator.Runs(path)) return true;
            Log.Warning("jt9 at {Path} does not start here; looking for another", path);
            return false;
        });
        IDecoder decoder;
        if (Jt9Path is null)
        {
            decoder = new NullDecoder(Jt9Locator.IsAppImage(s.Paths.Jt9)
                ? Loc.T("jt9 not found. Costas cannot run jt9 from inside the WSJT-X AppImage: clear the jt9 decoder path in Settings to use the one that comes with Costas.")
                : Loc.T("jt9 not found. Reinstall Costas, or set the path to jt9 in Settings."));
        }
        else
        {
            var version = Jt9Locator.Version(Jt9Path);
            decoder = _decoder = new Jt9PersistentDecoder(
                new Jt9Options(Jt9Path, Paths.Temp, Threads: Jt9Locator.SupportsMultithread(Jt9Path) ? Math.Min(4, Environment.ProcessorCount) : 0),
                version, Guard);
            Log.Information("Decoder: {Jt9} ({Version}). {How}", Jt9Path, version ?? "version unknown", _decoder.Description);
        }

        var config = SettingsMapper.ToConfig(s);
        Plan = StartupPlan.Decide(Args, s, FindSamples());
        Simulating = Plan.Replaying;
        // A real radio's RTTY power cap is remembered across a crash; a simulated one is not, so it never touches the real power.
        if (!Simulating) _keyboardRadio = new KeyboardRadio(SavedRttyCap(s), SaveRttyCap);

        // Audio.
        ISlotSource source;
        SimulatedPartner? partner = null;
        if (Plan.ReplayFolder is { } folder && (Directory.Exists(folder) || File.Exists(folder)))
        {
            var sim = new SimulatedSlotSource(folder);
            if (Plan.Partner)
            {
                partner = SimulatedPartner.FromFile(Args.PartnerFile ?? Path.Combine(FindSamples(), "partners.txt"));
                sim.Mixer = partner.Mix;
            }
            source = sim;
            AudioBackend = new NullAudioBackend();
            _output = AudioBackend.OpenOutput(NullAudioBackend.DeviceId, 48_000);
        }
        else
        {
            var recorder = new SlotRecorder();
            source = new LiveSlotSource(recorder);
            if (OperatingSystem.IsWindows()) AudioBackend = new WasapiAudioBackend();
            else if (OperatingSystem.IsLinux())
            {
                if (PortAudioBackend.TryCreate(out var why) is { } pa) AudioBackend = pa;
                else
                {
                    _audioProblem = why;
                    Log.Warning("No audio on Linux: {Why}", why);
                }
            }
            RebindAudioDevices();
            OpenAudio(recorder);
        }

        Transmitter = new Transmitter(_rig, _output, Clock, Frequencies);
        TxLevel = new TxLevelController(Transmitter, Settings);
        LogHold = new LogHold(Uploads, Qsos, () => Clock.UtcNow);
        var log = new DatabaseSessionLog(Qsos, Uploads, () => Settings.Current.Profile.Id,
            () => !Simulating && Settings.Current.Qrz.LogbookEnabled && Settings.Current.Qrz.UploadOnComplete,
            () => TxMeters.PowerWatts, () => !Simulating && Settings.Current.Profile.Eqsl.UploadOnComplete, (call, band) => Pota?.ParkFor(call, band),
            LogHold, () => !Simulating && Settings.Current.Profile.Cloudlog.UploadOnComplete,
            () => !Simulating && Settings.Current.Profile.ClubLog.UploadOnComplete,
            () => Settings.Current.Operating.MetersInComment && TxMeters.LastOver is { } over ? Core.Messages.LogComment.Meters(over.Watts, over.Swr) : null,
            () => !Simulating && Settings.Current.Profile.HrdLog.UploadOnComplete);
        Session = new Session(config, decoder, source, Transmitter, Clock, Countries, Frequencies, log);
        // WSPR is decoded by wsprd, which WSJT-X ships beside jt9. Without it WSPR still opens, and says why it hears nothing.
        if (WsprdLocator.Find(Jt9Path) is { } wsprd)
        {
            Session.AttachWspr(new WsprdDecoder(new WsprdOptions(wsprd, Paths.Temp), Guard), WsprSpots);
            Log.Information("WSPR decoder: {Wsprd}", wsprd);
        }
        else
        {
            Session.AttachWspr(new NullWsprDecoder(Loc.T("wsprd not found. Reinstall Costas, or install WSJT-X.")), WsprSpots);
        }
        // What follows the start of a transmission (the log write, the journal, the screen) runs on its own thread, in
        // order, so a slow disk or a locked database never holds up the slot thread, which also releases PTT.
        _work = new WorkQueue("SessionWork", ex => Log.Error(ex, "Deferred session work failed"));
        Session.Defer = _work.Post;
        TxMeters = new TxMeterMonitor(Transmitter, () => _rig)
        {
            SwrStopAt = () => Settings.Current.Profile.Audio.StopOnHighSwr ? SwrGuard.DefaultLimit : null,
        };
        TxMeters.SwrTripped += swr =>
        {
            // Power, ALC, band and mode with it, so a misread SWR (one mode or power level only) can be told from a real one.
            var r = TxMeters.TrippedReading;
            Log.Warning("Transmit stopped: SWR {Swr:0.0} held at or above {Limit} (power {Watts} W, ALC {Alc}, {Band} {Mode})", swr, SwrGuard.DefaultLimit,
                r?.Watts?.ToString("0", CultureInfo.InvariantCulture) ?? "?", r?.Alc?.ToString("0.00", CultureInfo.InvariantCulture) ?? "?",
                Settings.Current.Operating.Band, Settings.Current.Operating.Mode);
            _ = Session.HaltAsync(SwrGuard.StopText(swr));
        };
        TxMeters.Measured += r => Session.SetTxMeters(TxLevel.OnMeasured(r));
        TxMeters.Read += Session.SetTxMetersLive;
        if (partner is not null) Session.Transmitting += partner.OnTransmitted;
        // The per-slot decode count is a statistic: it is saved on its own thread, so a busy database delays only it (not
        // the decode, the late transmit plan, or a contact waiting to be logged), and a save that still fails is logged
        // and skipped instead of escaping the decode task (Sentry COSTAS-6).
        _stats = new WorkQueue("BandStats", ex => Log.Warning(ex, "Band activity statistic not saved"));
        Session.SlotDecoded += (slot, mode, decodes) =>
        {
            var band = Settings.Current.Operating.Band;
            var count = decodes.Count;
            _stats.Post(() => BandStats.Add(slot, band, ModeInfo.Name(mode), count));
        };
        Session.SetLogIndex(LogIndexBuilder.Build(Qsos, config.MyCall, Countries, SettingsMapper.ConfirmationSource(s)));
        Session.SetService(ServiceNames.Decoder, Jt9Path is null
            ? new ServiceStatus(ServiceHealth.Down, Loc.T("jt9 not found"), Clock.UtcNow)
            : new ServiceStatus(ServiceHealth.Ok, Loc.T("Ready"), Clock.UtcNow));
        Session.SetService(ServiceNames.Audio, _output is NullAudioOutput
            ? new ServiceStatus(ServiceHealth.Ok, Loc.T("Simulation"), Clock.UtcNow)
            : _input is null ? new ServiceStatus(ServiceHealth.Down, _audioProblem ?? Loc.T("No input device configured"), Clock.UtcNow)
            : new ServiceStatus(ServiceHealth.Ok, Loc.T("Receiving"), Clock.UtcNow));

        await OpenRigAsync().ConfigureAwait(false);

        Keyboard = new KeyboardSession(Session, Clock);
        Keyboard.SetRtty(SettingsMapper.Rtty(s), s.Operating.RttyUnshiftOnSpace);
        Keyboard.SetAfc(s.Operating.KeyboardAfc);
        if (_pump is not null) _pump.Continuous = Keyboard.Input;
        Keyboard.Start();
        if (Plan.ReplayFolder is not null)
        {
            _keyboardSim = new SimulatedKeyboardAudio(FindSamples(), Keyboard, () => Session.Config.Mode, Clock, Plan.ReplayFolder);
            _keyboardSim.Start();
        }

        SlotClock = new SlotClock(Clock, config.Mode, s.Operating.PttLeadMs);
        SlotClock.Event += Session.OnSlotEvent;
        _loop = new SlotLoop(SlotClock, Transmitter);
        _loop.Start();

        Qrz = new QrzService(Session, Settings, Secrets, Qsos, Uploads, SyncState, Cache, Countries, Clock);
        Qrz.LogChanged += RebuildLogIndex;
        Qrz.Start();
        Eqsl = new EqslService(Session, Settings, Secrets, Qsos, Uploads, EqslInbox, SyncState, Clock, uploadsAllowed: !Simulating);
        Eqsl.LogChanged += RebuildLogIndex;
        Eqsl.Start();
        Cloudlog = new CloudlogService(Session, Settings, Secrets, Qsos, Uploads, SyncState, Countries, Clock, uploadsAllowed: !Simulating);
        Cloudlog.LogChanged += RebuildLogIndex;
        Cloudlog.Start();
        ClubLog = new ClubLogService(Session, Settings, Secrets, Qsos, Uploads, Clock, ClubLogApiKey, uploadsAllowed: !Simulating);
        ClubLog.Start();
        HrdLog = new HrdLogService(Session, Settings, Secrets, Qsos, Uploads, Clock, uploadsAllowed: !Simulating);
        HrdLog.Start();
        Wsprnet = new WsprnetService(Session, Settings, WsprSpots, Clock, uploadsAllowed: !Simulating);
        Wsprnet.Start();
        Mqtt = new MqttService(Session, Transmitter, Settings, Secrets, Clock, allowed: !Simulating,
            stats: new DashboardStatsSource(Qsos, Uploads, SyncState, Spots, Countries, ReferenceData.LoadAdifTable(), Settings, Secrets));
        Mqtt.Start();

        Psk = new PskReporterService(Session, Settings, Spots, Countries, Frequencies, Clock, uploadsAllowed: !Simulating);
        Psk.Start();

        Rbn = new ReverseBeaconService(Session, Settings, Spots, Cache, Countries, Clock);
        Rbn.Start();

        // While replaying, the cluster's spots come from the recorded lines beside the recordings, never a node.
        Cluster = new DxClusterService(Session, Settings, Spots, Clock, replay: Simulating ? () => ClusterReplayLines(Plan.ReplayFolder) : null);
        Cluster.Start();

        Lotw = new LotwService(Session, Settings, Secrets, Qsos, SyncState, Countries, Paths, Clock, Guard, allowed: !Simulating);
        Lotw.LogChanged += RebuildLogIndex;
        Lotw.UsersChanged += Session.SetLotwUsers;
        LogHold.Released += Lotw.OnLogged;
        Lotw.Start();

        Hunt = new HuntService(Session, Settings, Countries, ReferenceData.LoadAdifTable(), Psk, Clock);
        Hunt.Start();

        MostWanted = new MostWantedService(Paths, () => Settings.Current.Profile.Callsign, Clock);
        _ = MostWanted.StartAsync();

        NeighbourHistory = new NeighbourHistoryService(new NeighbourHistoryStore(Paths.NeighbourHistory),
            () => Settings.Current.PskReporter is { FeedEnabled: true, CompareNeighbours: true }, Clock, record: !Simulating);
        NeighbourHistory.Load();
        Session.Changed += NeighbourHistory.OnSnapshot;
        Pota = new PotaService(() => Settings.Current.Pota.SpotsEnabled, () => Settings.Current.Profile.Callsign, Clock,
            st => Session.SetService(ServiceNames.Pota, st));
        Pota.Changed += Session.SetParks;
        Pota.SetWorked(WorkedParksFromLog());
        log.Stored += Pota.OnLogged;
        Pota.Start();
        Dxpeditions = new DxpeditionService(() => Settings.Current.Dxpeditions.Enabled, () => Settings.Current.Profile.Callsign, Clock,
            st => Session.SetService(ServiceNames.Dxpeditions, st), Path.Combine(Paths.Cache, "adxo.xml"));
        Dxpeditions.Start();
        // SuperFox signatures are checked online with WSJT-X's service (display only), unless switched off.
        var foxHttp = Ft8Client.Integrations.Net.HttpFactory.Create(Settings.Current.Profile.Callsign, timeout: Ft8Client.Integrations.SuperFox.FoxVerifyClient.Timeout);
        _disposables.Add(foxHttp);
        var foxVerify = new Ft8Client.Integrations.SuperFox.FoxVerifyClient(foxHttp);
        Session.VerifyFox = (sig, slot) => Settings.Current.Dxpeditions.VerifySuperFox && !Simulating
            ? foxVerify.CheckAsync(sig, slot, _cts.Token)
            : Task.FromResult(Core.Stations.FoxCheck.None);

        Updates = new UpdateService(Settings, Path.Combine(Paths.Temp, "updates"), Paths.Logs);
        Updates.Start();

        StartUsage(log);

        Udp = new UdpInteropService(Session, Settings, offAir: Simulating);
        LogHold.Released += Udp.OnLogged;
        Udp.Start();
        Loggers = new LoggerLinkService(Settings, st => Session.SetService(ServiceNames.Loggers, st), () => Clock.UtcNow);
        LogHold.Released += Loggers.OnLogged;

        CatShare = new CatShareService(Settings, () => _rig);
        CatShare.Start();

        RadioPower = new RadioPowerService(() => _rig, () => Transmitter.Transmitting || Session.Snapshot.Transmitting);
        RadioPower.Start();
        // The WSPR beacon takes its settings, the radio's power and the power it restores from here.
        Session.WsprSettings = () => Settings.Current.Profile.Wspr;
        Session.RadioWatts = () => RadioPower.Power?.Watts;
        Session.PowerFloor = () => RadioPower.Power is { } p ? (BeaconPowerService.FloorPercent(p), p.MinWatts) : null;
        Session.RadioPowerRange = () => RadioPower.Power is { } r ? (r.MaxWatts, r.MinWatts) : null;
        Session.BeaconPower = new BeaconPowerService(RadioPower);
        Session.HopBand = (band, mode) => SetBandAsync(band, mode);
        // Read only while a phone has its Radio tab open, so the radio is not asked about them otherwise.
        RadioControls = new RadioControlsService(() => _rig, () => Transmitter.Transmitting || Session.Snapshot.Transmitting,
            () => Remote?.Control.RadioWanted == true);
        RadioControls.Start();
        Accessories = new FlexAccessoryService(Session, Settings, () => Transmitter.Transmitting || Session.Snapshot.Transmitting, Simulating);
        Accessories.Start();
        Remote = new RemoteControlService(Session, Settings, Secrets, Clock, new HostTuning(this), () => new RemoteContext
        {
            Units = SettingsMapper.Units(Settings.Current),
            ShowRepeats = Settings.Current.Ranking.ShowRepeats,
            QrzName = Session.NameOf,
            QrzLookup = Session.LookupOf,
            Log = () => Session.LogIndex,
            Countries = Countries,
            MostWantedRank = MostWanted.Current.RankOf,
            Bands = Frequencies.Bands,
            Hunt = () => this.Hunt.Recent().FirstOrDefault() is { } h ? Core.Hunting.HuntText.Alert(h, Countries, SettingsMapper.Units(Settings.Current)) : null,
        }, RadioPower, RadioControls, SwitchProfileForRemoteUser);
        Remote.Usage += (name, props) => Usage?.Track(name, props);
        Remote.Start();

        if (!Simulating)
        {
            Recording = new RecordingService(Session, Settings, Paths.Journal, Paths.Wav, Clock);
            Recording.Start();
        }

        Supervise("Clock check", ClockCheckLoopAsync);
        Supervise("Radio poll", RigPollLoopAsync);
        Supervise("Audio device recovery", DeviceRecoveryLoopAsync);
        Supervise("Receive level", ReceiveLevelLoopAsync);
        if (!Simulating) Supervise("Log backup", BackupLoopAsync);
        StartLogCopy();
        var confirmedBy = SettingsMapper.ConfirmationSource(s);
        var rttyPower = s.Operating.RttyPowerPercent;
        var correctClock = s.Operating.CorrectClock;
        Settings.Changed += _ =>
        {
            if (SettingsMapper.ConfirmationSource(Settings.Current) != confirmedBy)
            {
                confirmedBy = SettingsMapper.ConfirmationSource(Settings.Current);
                RebuildLogIndex();
            }
            Frequencies.Licence = SettingsMapper.Licence(Settings.Current);
            TxLevel.Apply();
            Pota.Wake();
            Dxpeditions.Wake();
            if (Settings.Current.Operating.CorrectClock != correctClock)
            {
                correctClock = Settings.Current.Operating.CorrectClock;
                _clockRecheck.TrySetResult();
            }
            Session.Reconfigure(SettingsMapper.ToConfig(Settings.Current));
            Keyboard.SetRtty(SettingsMapper.Rtty(Settings.Current), Settings.Current.Operating.RttyUnshiftOnSpace);
            Keyboard.SetAfc(Settings.Current.Operating.KeyboardAfc);
            if (Settings.Current.Operating.RttyPowerPercent != rttyPower)
            {
                rttyPower = Settings.Current.Operating.RttyPowerPercent;
                Task.Run(ApplyKeyboardRadioAsync);
            }
        };
    }

    // Crash reports follow the usage statistics switch, and are never sent from a build server or in simulation. The
    // operator's callsigns, grids and name are read for every report, so a change in Settings is honoured at once.
    private static CrashReporter? StartCrashReports(AppPaths paths, AppSettingsAccessor settings, Func<bool> simulating)
    {
        if (string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            return CrashReporter.Start(CrashDsn, Path.Combine(paths.Root, "crash-reports"),
                () => !simulating() && settings.Current.Usage.Enabled,
                () => settings.Current.Profiles.SelectMany(p => new[] { p.Callsign, p.Grid, p.OperatorName, p.Qth }),
                environment: UpdateService.BuiltAsDevelopment ? CrashReporter.DevelopmentEnvironment : CrashReporter.ProductionEnvironment);
        }
        catch (Exception ex)
        {
            // Crash reports are optional; a bad DSN must not stop Costas starting.
            Log.Warning(ex, "Crash reports could not start");
            return null;
        }
    }

    // Anonymous statistics. The User-Agent leaves the callsign out on purpose: these requests must not identify the station.
    private void StartUsage(DatabaseSessionLog log)
    {
        AptabaseClient? client = null;
        // Never from a build server: CI starts the installed app to test it.
        if (UsageAppKey is { } key && !string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase))
        {
            var http = HttpFactory.Create(string.Empty, timeout: TimeSpan.FromSeconds(10));
            _disposables.Add(http);
            client = new AptabaseClient(http, key);
        }
        Usage = new UsageReporter(client, () => !Simulating && Settings.Current.Usage.Enabled, () => Clock.UtcNow, mirror: (name, props) =>
        {
            CrashReporter.Count(name, props);
            NoteFirstUse(name, props);
        });
        Usage.Start();
        _usageDay = Clock.UtcNow.Date;
        _usageStartedUtc = Clock.UtcNow;
        TrackStarted();
        if (Updates.LastUpdateResult is { } updated)
            Usage.Track("update_result", new Dictionary<string, object> { ["result"] = updated, ["install"] = Updates.InstallKind, ["channel"] = Updates.ChannelName });
        if (_pendingRadioUsage is { } radio) Usage.Track("radio_connect", radio);
        _pendingRadioUsage = null;
        log.Stored += q =>
        {
            Interlocked.Increment(ref _usageContacts);
            Usage.Track("contact_logged", UsageEvents.BandMode(q.Band, q.Mode));
        };
        // A guard refusing every slot, or a service going up and down, counts once an hour.
        Transmitter.Refused += reason =>
        {
            if (_usageThrottle.Allow("tx:" + reason, Clock.UtcNow))
                Usage.Track("tx_refused", new Dictionary<string, object> { ["reason"] = reason, ["mode"] = Settings.Current.Operating.Mode });
        };
        TxMeters.SwrTripped += _ => Usage.Track("tx_stopped", new Dictionary<string, object> { ["reason"] = "swr", ["mode"] = Settings.Current.Operating.Mode });
        Session.ServiceHealthChanged += (name, health) =>
        {
            if (!TrackedServices.Contains(name) || health == ServiceHealth.Off) return;
            var h = health.ToString().ToLowerInvariant();
            if (_usageThrottle.Allow($"svc:{name}:{h}", Clock.UtcNow))
                Usage.Track("service_status", new Dictionary<string, object> { ["service"] = name, ["health"] = h });
        };
        Session.FullDecodeFinished += (mode, count, elapsed) =>
        {
            if (_decodeHealth.Add(ModeInfo.Name(mode), count, elapsed ?? TimeSpan.Zero, elapsed is not null) is { } report) Usage.Track("decode_health", report);
        };
    }

    /// <summary>Records the start of this run, with the install facts and adoption figures kept on this computer.</summary>
    private void TrackStarted()
    {
        StartFacts? facts = null;
        if (Usage.Allowed)
        {
            var history = UsageHistoryFile();
            lock (history)
            {
                if (history.Touch(Clock.UtcNow)) history.Save(UsageHistoryPath);
                facts = new StartFacts(Updates.InstallKind, Updates.ChannelName, history.AgeDays(Clock.UtcNow), history.ActiveDaysIn30(Clock.UtcNow),
                    history.FeaturesUsed.Count);
            }
        }
        Usage.Track("app_started", UsageEvents.Started(Settings.Current, Jt9Path is not null, facts));
    }

    private string UsageHistoryPath => Path.Combine(Paths.Root, "usage-history.json");

    private UsageHistory UsageHistoryFile() => _usageHistory ??= UsageHistory.Load(UsageHistoryPath);

    // Called for every event that is allowed: the first time a feature is used on this computer, say so once.
    private void NoteFirstUse(string name, IReadOnlyDictionary<string, object>? props)
    {
        if (!TrackedFeatures.Contains(name)) return;
        var feature = name switch
        {
            "view_opened" when props?.GetValueOrDefault("view") is { } v => $"view:{v}",
            "window_opened" when props?.GetValueOrDefault("window") is { } w => $"window:{w}",
            "contact_logged" when props?.GetValueOrDefault("mode") is { } m => $"logged:{m}",
            "contact_logged" => null,
            _ => name,
        };
        if (feature is null) return;
        var history = UsageHistoryFile();
        bool first;
        int age;
        lock (history)
        {
            first = history.FirstUse(feature);
            if (first) history.Save(UsageHistoryPath);
            age = history.AgeDays(Clock.UtcNow);
        }
        if (first)
            Usage.Track("feature_first_use", new Dictionary<string, object> { ["feature"] = feature, ["install_age"] = UsageHistory.AgeBucket(age) });
    }

    // The radio's connection result for the usage statistics: the kind of radio and Hamlib model, ok or why not. A
    // result from before the statistics started (the first open at start-up) waits for them.
    private void TrackRadio(string mode, int? model, string result)
    {
        var p = new Dictionary<string, object> { ["rig"] = mode, ["result"] = result };
        if (model is { } m) p["rig_model"] = m.ToString(CultureInfo.InvariantCulture);
        if (Usage is null) _pendingRadioUsage = p;
        else Usage.Track("radio_connect", p);
    }

    // One "app_running" a day for runs left open across midnight UTC, so they still count as active that day.
    private void TrackDay()
    {
        var today = Clock.UtcNow.Date;
        if (today == _usageDay) return;
        _usageDay = today;
        if (Usage.Allowed)
        {
            var history = UsageHistoryFile();
            lock (history)
                if (history.Touch(Clock.UtcNow)) history.Save(UsageHistoryPath);
        }
        Usage.Track("app_running", UsageEvents.BandMode(Settings.Current.Operating.Band, Settings.Current.Operating.Mode));
    }

    /// <summary>Rebuilds the log index from the database (after sync, import or edit).</summary>
    public void RebuildLogIndex()
    {
        Session.SetLogIndex(LogIndexBuilder.Build(Qsos, Settings.Current.Profile.Callsign, Countries, SettingsMapper.ConfirmationSource(Settings.Current)));
        Pota?.SetWorked(WorkedParksFromLog());
    }

    // Parks in the log under this station call, like the log index.
    // samples/dxcluster/spots.txt, looked for in the replay folder and the folders above it (--simulate samples/ft8 too).
    private static IReadOnlyList<string> ClusterReplayLines(string? folder)
    {
        for (var dir = folder is null ? null : new DirectoryInfo(Path.GetFullPath(folder)); dir is not null; dir = dir.Parent)
        {
            var file = Path.Combine(dir.FullName, "dxcluster", "spots.txt");
            if (!File.Exists(file)) continue;
            try
            {
                return File.ReadAllLines(file);
            }
            catch (IOException ex)
            {
                Log.Warning(ex, "Could not read the recorded DX cluster spots");
                return [];
            }
        }
        return [];
    }

    private Core.Pota.WorkedParks WorkedParksFromLog() =>
        PotaAdif.Worked(Qsos.List().Where(q => string.Equals(q.StationCallsign, Settings.Current.Profile.Callsign, StringComparison.OrdinalIgnoreCase)));

    // The radio settings of a keyboard mode (RTTY power cap, speech processor check), shown when something needs doing.
    // PSK and RTTY transmit is held back until they are on the radio, so the first RTTY over never goes at full power.
    private async Task ApplyKeyboardRadioAsync()
    {
        BeginKeyboardRadio(Session.Config.Mode);
        try
        {
            var note = await _keyboardRadio.ApplyAsync(_rig, Session.Config.Mode, Settings.Current.Operating.RttyPowerPercent, _cts.Token)
                .ConfigureAwait(false);
            Session.SetRadioNote(note);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            EndKeyboardRadio();
        }
    }

    private void BeginKeyboardRadio(Mode mode)
    {
        Interlocked.Increment(ref _keyboardRadioBusy);
        if (mode == Mode.Rtty && Settings.Current.Operating.RttyPowerPercent is > 0 and < 100)
            Session.HoldKeyboardTransmit(Loc.T("Setting the RTTY power cap on the radio; send again in a moment."));
    }

    private void EndKeyboardRadio()
    {
        if (Interlocked.Decrement(ref _keyboardRadioBusy) == 0) Session.HoldKeyboardTransmit(null);
    }

    // The cap an earlier run left on this radio (after a crash), or null.
    private static RttyPowerCap? SavedRttyCap(AppSettings s) =>
        s.Operating.RttyPowerCap is { } c && string.Equals(c.RigKey, RigKey(s.Profile.Rig), StringComparison.Ordinal)
            ? new RttyPowerCap(c.Restore, c.Capped)
            : null;

    private void SaveRttyCap(RttyPowerCap? cap) => Settings.Update(s => s.Operating.RttyPowerCap = cap is null
        ? null
        : new RttyPowerCapOptions { Restore = cap.Restore, Capped = cap.Capped, RigKey = _rigKey ?? RigKey(s.Profile.Rig) });

    /// <summary>Changes band and mode: sets the dial through the radio.</summary>
    public async Task SetBandAsync(string band, Mode mode)
    {
        Interlocked.Increment(ref _retunesRunning);
        try
        {
            await SetBandCoreAsync(band, mode).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Increment(ref _retunesDone);
            Interlocked.Decrement(ref _retunesRunning);
        }
    }

    private async Task SetBandCoreAsync(string band, Mode mode)
    {
        var oldMode = Session.Config.Mode;
        var modeChanged = mode != oldMode;
        // Held from before the session changes mode until the RTTY cap is on, so no over can key the radio between.
        if (modeChanged) BeginKeyboardRadio(mode);
        try
        {
            Settings.Update(s =>
            {
                s.Operating.Band = band;
                s.Operating.Mode = ModeInfo.Name(mode);
            });
            SlotClock.SetMode(mode);
            Session.SetBand(band, mode);
            Usage?.Track("band_changed", UsageEvents.BandMode(band, ModeInfo.Name(mode)));
            await StopTransmitterForRetuneAsync().ConfigureAwait(false);
            if (Frequencies.Find(band, mode) is { } e)
            {
                try
                {
                    await RigTuning.TuneAsync(_rig, e.DialHz, RigMode.PktUsb, _cts.Token).ConfigureAwait(false);
                    Session.SetDial(e.DialHz);
                }
                catch (RigException ex)
                {
                    Session.SetService(ServiceNames.Radio, new ServiceStatus(ServiceHealth.Down, ex.Message, Clock.UtcNow));
                }
            }
            // The power cap does not depend on the dial: it goes on (or comes off) even if the radio refused the frequency.
            if (modeChanged) await ApplyKeyboardRadioAsync().ConfigureAwait(false);
        }
        finally
        {
            if (modeChanged) EndKeyboardRadio();
        }
    }

    // The radio must never change frequency with PTT keyed, and a transmission prepared for the old dial (checked
    // against the old band edges) must not start after it.
    private async Task StopTransmitterForRetuneAsync()
    {
        if (Transmitter.Transmitting) await Transmitter.HaltAsync().ConfigureAwait(false);
        else Transmitter.CancelPending();
    }

    /// <summary>
    /// Tunes to a dial frequency the operator typed or saved, on the band it belongs to (changing band if needed).
    /// The band-edge guard still applies to every transmission. Returns why it could not, or null.
    /// </summary>
    public async Task<string?> TuneDialAsync(long hz)
    {
        Interlocked.Increment(ref _retunesRunning);
        try
        {
            return await TuneDialCoreAsync(hz).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Increment(ref _retunesDone);
            Interlocked.Decrement(ref _retunesRunning);
        }
    }

    private async Task<string?> TuneDialCoreAsync(long hz)
    {
        var mode = Session.Config.Mode;
        if (Transmitter.Transmitting) return Loc.T("Wait until this transmission ends to change frequency.");
        if (BandPlan.BandOf(hz) is not { } band) return Loc.F("{0} MHz is outside the amateur bands.", DialText.Mhz(hz));
        if (!Frequencies.Entries.Any(e => string.Equals(e.Band, band, StringComparison.OrdinalIgnoreCase)))
            return Loc.F("Costas has no transmit limits for {0}, so it does not tune there.", BandPlan.Display(band));
        if (!string.Equals(band, Session.Config.Band, StringComparison.OrdinalIgnoreCase))
        {
            Settings.Update(s => s.Operating.Band = band);
            Session.SetBand(band, mode);
        }
        await StopTransmitterForRetuneAsync().ConfigureAwait(false);
        try
        {
            await RigTuning.TuneAsync(_rig, hz, RigMode.PktUsb, _cts.Token).ConfigureAwait(false);
            Session.SetDial(hz);
            return null;
        }
        catch (RigException ex)
        {
            Session.SetService(ServiceNames.Radio, new ServiceStatus(ServiceHealth.Down, ex.Message, Clock.UtcNow));
            return Loc.F("The radio did not take the frequency: {0}", ex.Message);
        }
    }

    /// <summary>
    /// Switches to the station profile a remote user is linked to, when they tap Operate as on their phone (owner decision
    /// D25). Refused, with the reason, while the station is busy, so nothing goes out under another operator's callsign and
    /// the contact in progress is left alone. A user with no profile linked, or one since deleted, operates as the active
    /// profile. Returns the refusal, or the profile now in use when it changed.
    /// </summary>
    public (string? Refusal, string? NowAs) SwitchProfileForRemoteUser(string userId)
    {
        var s = Settings.Current;
        var linked = s.Remote.Users.FirstOrDefault(u => u.Id == userId)?.ProfileId;
        if (linked is null || linked == s.ActiveProfile || s.Profiles.FirstOrDefault(p => p.Id == linked) is not { } profile)
            return (null, null);
        if (ProfileSwitch.RemoteRefusal(Session.Snapshot, profile.Name) is { } busy) return (busy, null);
        // Before the switch, so the desk's chip turns amber as it shows the new callsign.
        RemoteProfileSwitchUtc = Clock.UtcNow;
        Activate(profile);
        Log.Information("Remote user switched to the {Profile} profile ({Call})", profile.Name, profile.Callsign);
        return (null, RemoteProfileOffers.Label(profile));
    }

    /// <summary>When a remote user last switched the station profile, for the desk's callsign chip; null if never.</summary>
    public DateTime? RemoteProfileSwitchUtc { get; private set; }

    /// <summary>
    /// Switches to another station profile from the desk's callsign chip: only when the station is idle, as everywhere
    /// (D25). Returns the refusal, or null when it switched or <paramref name="profileId"/> is already in use or unknown.
    /// </summary>
    public string? SwitchProfileAtDesk(string profileId)
    {
        var s = Settings.Current;
        if (profileId == s.Profile.Id || s.Profiles.FirstOrDefault(p => p.Id == profileId) is not { } profile) return null;
        if (ProfileSwitch.DeskRefusal(Session.Snapshot) is { } busy) return busy;
        Activate(profile);
        Log.Information("Switched to the {Profile} profile ({Call}) at the desk", profile.Name, profile.Callsign);
        return null;
    }

    // As Settings does after a switch: the profile's own Tx level, log index and (if it differs) radio and audio.
    private void Activate(StationProfile profile)
    {
        Settings.Update(x => x.ActiveProfile = profile.Id);
        TxLevel.Apply();
        RebuildLogIndex();
        _ = ReopenDevicesAsync();
    }

    /// <summary>
    /// Opens the radio and the transmit audio output from the current settings, so Setup's transmit test uses the radio
    /// just chosen. Each is reopened only when its settings changed (or the radio is down). The input device is
    /// reopened by restarting the app in v1; the status says so when it changed.
    /// </summary>
    public async Task ReopenDevicesAsync()
    {
        await _deviceLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await ReopenDevicesCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _deviceLock.Release();
        }
    }

    private async Task ReopenDevicesCoreAsync()
    {
        var a = Settings.Current.Profile.Audio;
        IAudioOutput? closed = null;
        if (!Simulating && AudioBackend is not NullAudioBackend
            && (!string.Equals(a.OutputId, _outputId, StringComparison.Ordinal) || Transmitter.OutputFault is not null))
        {
            if (Transmitter.Transmitting) await Transmitter.HaltAsync().ConfigureAwait(false);
            closed = _output;
            _output = null;
            _outputId = a.OutputId;
            try
            {
                if (a.OutputId is not null) _output = AudioBackend.OpenOutput(a.OutputId, 48_000);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
            {
                Log.Warning(ex, "Audio output could not be opened");
            }
        }
        if (!string.Equals(RigKey(Settings.Current.Profile.Rig), _rigKey, StringComparison.Ordinal)
            || Session.Snapshot.Services[ServiceNames.Radio].Health == ServiceHealth.Down)
        {
            await OpenRigAsync().ConfigureAwait(false);
        }
        else
        {
            Transmitter.SetOutput(Plan.MutesTransmitAudio(Settings.Current.Profile.Rig) ? _mutedOutput ??= new NullAudioOutput { RealTime = true } : _output);
        }
        closed?.Dispose(); // after the transmitter has let go of it
        if (!Simulating && AudioBackend is not NullAudioBackend && !string.Equals(a.InputId, _inputId, StringComparison.Ordinal))
        {
            SwitchInput(a.InputId);
        }
    }

    // A new input chosen in Station setup takes effect at once, the same swap the recovery loop makes when a device
    // comes back. It used to wait for a restart, so a first-time setup ended with nothing decoding and "Audio retrying".
    private void SwitchInput(string? id)
    {
        var (oldPump, oldInput) = (_pump, _input);
        (_pump, _input) = (null, null);
        oldPump?.Dispose();
        if (oldInput is not null) CloseQuietly(oldInput);
        _inputId = id;
        _inputDown = false;
        if (id is null)
        {
            Session.SetService(ServiceNames.Audio, new ServiceStatus(ServiceHealth.Down, Loc.T("No input device configured"), Clock.UtcNow));
            return;
        }
        if (StartInput(id) is { } why)
        {
            _inputRetryUtc = DateTime.UtcNow + RecoveryRetry;
            Session.SetService(ServiceNames.Audio, new ServiceStatus(ServiceHealth.Down, Loc.F("The input device could not be opened: {0}", why), Clock.UtcNow));
            return;
        }
        Log.Information("Audio input changed; receiving from the new device");
        Session.SetService(ServiceNames.Audio, new ServiceStatus(ServiceHealth.Ok, Loc.T("Receiving"), Clock.UtcNow));
    }

    /// <summary>
    /// Closes the radio so Setup's port scan can open its serial port. The radio indicator says so and transmit is
    /// refused until <see cref="ReopenDevicesAsync"/> opens it again.
    /// </summary>
    public async Task ReleaseRigAsync()
    {
        await _deviceLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await ReleaseRigCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _deviceLock.Release();
        }
    }

    private async Task ReleaseRigCoreAsync()
    {
        _rigRetry = false; // Setup's port scan needs the port: no retry may take it back
        if (Transmitter.Transmitting) await Transmitter.HaltAsync().ConfigureAwait(false);
        var old = _rig;
        var rig = new VoxRig(Session.Snapshot.DialHz);
        _rig = rig;
        _rigKey = null;
        _rigOpenStatus = null;
        Transmitter.SetRig(rig);
        Session.SetService(ServiceNames.Radio, new ServiceStatus(ServiceHealth.Down, Loc.T("Looking for the radio…"), Clock.UtcNow));
        await old.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the open radio back: its dial and mode, or why it cannot be reached. Null state for audio-only, where there
    /// is nothing to read.
    /// </summary>
    public async Task<(RigState? State, string? Problem)> CheckRigAsync(CancellationToken ct)
    {
        var status = Session.Snapshot.Services[ServiceNames.Radio];
        if (status.Health == ServiceHealth.Down) return (null, status.Message);
        if (_rig is VoxRig) return (null, null);
        try
        {
            return (await _rig.GetStateAsync(ct).ConfigureAwait(false), null);
        }
        catch (RigException ex)
        {
            return (null, ex.Message);
        }
    }

    private static string RigKey(RigSettings r) => string.Join('|', r.Mode, r.Model, r.Port, r.Baud, r.Ptt, r.PttPort, r.Config);

    private void OpenAudio(SlotRecorder recorder)
    {
        var a = Settings.Current.Profile.Audio;
        // Each device on its own: an output that fails must not drop an input that is already capturing (the status
        // then said "No input device configured" while receive worked), and the reason is shown, not only logged.
        _recorder = recorder;
        if (a.InputId is not null && AudioBackend is not NullAudioBackend && StartInput(a.InputId) is { } why)
        {
            _audioProblem = Loc.F("The input device could not be opened: {0}", why);
        }
        if (a.OutputId is not null && AudioBackend is not NullAudioBackend)
        {
            try
            {
                _output = AudioBackend.OpenOutput(a.OutputId, 48_000);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
            {
                Log.Warning(ex, "Audio output could not be opened");
                _audioProblem ??= Loc.F("The output device could not be opened: {0}", ex.Message);
            }
        }
        _inputId = a.InputId;
        _outputId = a.OutputId;
    }

    // Opens the capture device and its pump; the previous ones must be closed already. Returns why it failed, or null.
    private string? StartInput(string id)
    {
        IAudioInput? input = null;
        try
        {
            input = AudioBackend.OpenInput(id, 48_000);
            var pump = NewPump(input, _recorder!, Keyboard?.Input);
            input.Stopped += OnInputStopped;
            // Current before it starts: a device that stops at once must find itself the one in use.
            (_input, _pump) = (input, pump);
            _inputDown = false;
            input.Start();
            pump.Start();
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            Log.Warning(ex, "Audio input could not be opened");
            if (ReferenceEquals(_input, input)) (_input, _pump) = (null, null);
            if (input is not null) CloseQuietly(input);
            return ex.Message;
        }
    }

    // Every new pump (start-up, a USB re-plug, a Setup input change) feeds the keyboard modes' continuous stream too;
    // before the keyboard session exists it is wired up when that is made.
    internal static CapturePump NewPump(IAudioInput input, SlotRecorder recorder, SpscRingBuffer? keyboardInput) =>
        new(input, recorder) { Continuous = keyboardInput };

    private void OnInputStopped(object? sender, string why)
    {
        // A closed input reports its own stop too; only the one in use matters.
        if (!ReferenceEquals(sender, _input)) return;
        _inputDown = true;
        Log.Warning("Audio input stopped: {Why}", why);
        Session?.SetService(ServiceNames.Audio, new ServiceStatus(ServiceHealth.Down,
            Loc.F("{0}. Costas opens it again when the device is back.", why.TrimEnd('.')), Clock.UtcNow));
    }

    // A device that has gone away can fail on the way out too; it is being dropped either way.
    private static void CloseQuietly(IDisposable device)
    {
        try
        {
            device.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException)
        {
            Log.Debug(ex, "Closing a lost audio device failed");
        }
    }

    // Brings back what went away while Costas was open, typically a radio switched off with its USB audio and serial
    // port: the audio input and output are reopened as soon as their device is listed again, and a radio that could not
    // be opened is retried. Nothing waits for Station setup or a restart. rigctld restarts itself for a radio that was
    // open (RigctldRig), so only a radio that never opened is retried here.
    private async Task DeviceRecoveryLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(RecoveryInterval, _cts.Token).ConfigureAwait(false);
                if (Simulating) continue;
                await _deviceLock.WaitAsync(_cts.Token).ConfigureAwait(false);
                try
                {
                    if (AudioBackend is not NullAudioBackend)
                    {
                        // The saved device came back under a new id (another USB port, a driver reinstall): switch to it.
                        if (RebindAudioDevices()) await ReopenDevicesCoreAsync().ConfigureAwait(false);
                        RecoverInput();
                        RecoverOutput();
                    }
                    if (_rigRetry && DateTime.UtcNow >= _rigRetryUtc) await RecoverRigAsync().ConfigureAwait(false);
                }
                finally
                {
                    _deviceLock.Release();
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException)
            {
                // Listing devices can fail while Windows is still setting one up; the next pass tries again.
                Log.Debug(ex, "Device recovery pass failed");
            }
        }
    }

    // Finds the saved input and output in the device lists by id, or by name when Windows gave the device a new id, and
    // saves the new id. Also records the name of a device saved before names were kept. True when an id changed.
    private bool RebindAudioDevices()
    {
        if (AudioBackend is NullAudioBackend) return false;
        var a = Settings.Current.Profile.Audio;
        if (a.InputId is null && a.OutputId is null) return false;
        var input = a.InputId is null ? null : AudioDeviceMatch.Find(AudioBackend.ListInputs(), a.InputId, a.InputName);
        var output = a.OutputId is null ? null : AudioDeviceMatch.Find(AudioBackend.ListOutputs(), a.OutputId, a.OutputName);
        var changed = (input is not null && input.Id != a.InputId) || (output is not null && output.Id != a.OutputId);
        var named = (input is not null && input.Name != a.InputName) || (output is not null && output.Name != a.OutputName);
        if (!changed && !named) return false;
        if (changed) Log.Information("Audio device found under a new id: input {Input}, output {Output}", input?.Name, output?.Name);
        Settings.Update(s =>
        {
            if (input is not null) (s.Profile.Audio.InputId, s.Profile.Audio.InputName) = (input.Id, input.Name);
            if (output is not null) (s.Profile.Audio.OutputId, s.Profile.Audio.OutputName) = (output.Id, output.Name);
        });
        return changed;
    }

    private void RecoverInput()
    {
        var id = Settings.Current.Profile.Audio.InputId;
        // Only the device in use comes back (Station setup switches to a new one itself).
        if (id is null || !string.Equals(id, _inputId, StringComparison.Ordinal)) return;
        if ((_input is not null && !_inputDown) || DateTime.UtcNow < _inputRetryUtc) return;
        if (!AudioBackend.ListInputs().Any(d => string.Equals(d.Id, id, StringComparison.Ordinal))) return;
        var (oldPump, oldInput) = (_pump, _input);
        (_pump, _input) = (null, null);
        oldPump?.Dispose();
        if (oldInput is not null) CloseQuietly(oldInput);
        if (StartInput(id) is { } why)
        {
            _inputRetryUtc = DateTime.UtcNow + RecoveryRetry;
            Session.SetService(ServiceNames.Audio, new ServiceStatus(ServiceHealth.Down, Loc.F("The input device could not be opened: {0}", why), Clock.UtcNow));
            return;
        }
        Log.Information("Audio input is back; receiving again");
        Session.SetService(ServiceNames.Audio, new ServiceStatus(ServiceHealth.Ok, Loc.T("Receiving"), Clock.UtcNow));
    }

    private void RecoverOutput()
    {
        var id = Settings.Current.Profile.Audio.OutputId;
        if (id is null || !string.Equals(id, _outputId, StringComparison.Ordinal)) return;
        var lost = Transmitter.OutputFault;
        if ((_output is not null && lost is null) || DateTime.UtcNow < _outputRetryUtc) return;
        // A fault mid-transmission halts it; the swap waits until PTT is down.
        if (Transmitter.Transmitting) return;
        if (!AudioBackend.ListOutputs().Any(d => string.Equals(d.Id, id, StringComparison.Ordinal))) return;
        IAudioOutput fresh;
        try
        {
            fresh = AudioBackend.OpenOutput(id, 48_000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            Log.Warning(ex, "Audio output could not be reopened");
            _outputRetryUtc = DateTime.UtcNow + RecoveryRetry;
            return;
        }
        var old = _output;
        _output = fresh;
        Transmitter.SetOutput(Plan.MutesTransmitAudio(Settings.Current.Profile.Rig) ? _mutedOutput ??= new NullAudioOutput() : _output);
        if (old is not null) CloseQuietly(old); // after the transmitter has let go of it
        if (lost is not null) Session.ClearFault(lost);
        Log.Information("Audio output is back");
    }

    private async Task RecoverRigAsync()
    {
        _rigRetryUtc = DateTime.UtcNow + RecoveryRetry;
        // A serial port that is not there yet would only start rigctld to fail; wait for Windows to list it.
        var port = RigctldRig.CleanSerialPort(Settings.Current.Profile.Rig.Port, OperatingSystem.IsWindows());
        if (port is not null && IsSerialPortName(port) && !RigctldRig.SerialPorts().Contains(port, StringComparer.OrdinalIgnoreCase)) return;
        await OpenRigAsync(track: false).ConfigureAwait(false);
        if (!_rigRetry)
        {
            Log.Information("Radio is back: {Radio}", _rig.Name);
            TrackRadio(Settings.Current.Profile.Rig.Mode, Settings.Current.Profile.Rig.Model, "recovered");
        }
    }

    private static bool IsSerialPortName(string port) =>
        port.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || port.StartsWith("/dev/", StringComparison.Ordinal);

    private async Task OpenRigAsync(bool track = true)
    {
        _rigRetry = false;
        string? usage = null;
        var r = Settings.Current.Profile.Rig;
        var old = _rig;
        IRig rig;
        ServiceStatus status;
        var dialHz = Frequencies.Find(Settings.Current.Operating.Band, SettingsMapper.ToConfig(Settings.Current).Mode)?.DialHz ?? 14_074_000;
        if (Plan.SimulatedRig)
        {
            rig = new SimulatedRig(Clock, dialHz);
            status = new ServiceStatus(ServiceHealth.Ok, Loc.T("Simulated radio"), Clock.UtcNow);
        }
        else if (r.Mode == RigModes.None)
        {
            // Nothing set up: no made-up radio. The Down status makes the transmit guard refuse.
            rig = new VoxRig(dialHz);
            status = new ServiceStatus(ServiceHealth.Down, Loc.T("No radio set up. Open Station setup to choose your radio."), Clock.UtcNow);
            usage = "not_set_up";
        }
        else if (r.Mode == RigModes.Vox)
        {
            rig = new VoxRig(Frequencies.Find(Settings.Current.Operating.Band, SettingsMapper.ToConfig(Settings.Current).Mode)?.DialHz ?? 14_074_000);
            status = new ServiceStatus(ServiceHealth.Ok, Loc.T("Audio only (VOX)"), Clock.UtcNow);
            usage = "ok";
        }
        else if (HamlibModel.IsDxLabCommander(r.Model))
        {
            // DXLab Commander keeps the radio's port; Costas talks to Commander's command port itself (owner request
            // 2026-11-22). Keying is CAT through Commander, or the radio's VOX.
            if (r.Ptt is not ("cat" or "vox"))
            {
                rig = new VoxRig(dialHz);
                status = new ServiceStatus(ServiceHealth.Down, Loc.T("With DXLab Commander, keying must be CAT (through Commander) or VOX. Change it in Station setup."), Clock.UtcNow);
                usage = "wrong_ptt";
            }
            else
            {
                if (old is DxLabCommanderRig)
                {
                    if (Transmitter is { Transmitting: true }) await Transmitter.HaltAsync().ConfigureAwait(false);
                    var placeholder = new VoxRig(dialHz);
                    _rig = placeholder;
                    Transmitter?.SetRig(placeholder);
                    await old.DisposeAsync().ConfigureAwait(false);
                    old = placeholder;
                }
                try
                {
                    rig = await DxLabCommanderRig.ConnectAsync(r.Port, Clock, CultureInfo.CurrentCulture, _cts.Token, pttViaCat: r.Ptt == "cat").ConfigureAwait(false);
                    status = new ServiceStatus(ServiceHealth.Ok, rig.Name, Clock.UtcNow);
                    usage = "ok";
                }
                catch (RigException ex)
                {
                    rig = new VoxRig(dialHz);
                    status = new ServiceStatus(ServiceHealth.Down, ex.Message, Clock.UtcNow);
                    _rigRetry = true;
                    usage = "failed";
                }
            }
        }
        else
        {
            var exe = HamlibModels.Find("rigctld", Settings.Current.Paths.HamlibDir, r.Model);
            if (exe is null || r.Model is null || (string.IsNullOrEmpty(r.Port) && !HamlibModels.IsTestModel(r.Model)))
            {
                // Without a port rigctld would fall back to a default serial port and talk to whatever is there.
                rig = new VoxRig(dialHz);
                status = new ServiceStatus(ServiceHealth.Down,
                    exe is null ? Loc.T("rigctld (Hamlib) not found. Reinstall Costas, or set the Hamlib folder in Settings.")
                    : r.Model is null ? Loc.T("No radio model chosen. Open Station setup to choose your radio.")
                    : Loc.T("No port chosen for the radio. Open Station setup and press Test connection to find it."), Clock.UtcNow);
                usage = exe is null ? "rigctld_missing" : r.Model is null ? "no_model" : "no_port";
            }
            else if (HamlibModel.SerialPortProblem(r.Model.Value, r.Port) is { } wrongPort)
            {
                // A network-only model (FlexRadio 6xxx) given a COM port: rigctld would look for a host called COM5 and
                // the radio would never answer. Say what to change instead of "rigctld is not answering".
                rig = new VoxRig(dialHz);
                status = new ServiceStatus(ServiceHealth.Down, wrongPort, Clock.UtcNow);
                usage = "wrong_port_type";
            }
            else
            {
                if (old is RigctldRig)
                {
                    // The old rigctld may hold the same serial port (a new baud rate or PTT setting): on Windows the new
                    // one could not open it. Let go of the old radio first.
                    if (Transmitter is { Transmitting: true }) await Transmitter.HaltAsync().ConfigureAwait(false);
                    var placeholder = new VoxRig(dialHz);
                    _rig = placeholder;
                    Transmitter?.SetRig(placeholder);
                    await old.DisposeAsync().ConfigureAwait(false);
                    old = placeholder;
                }
                try
                {
                    var port = RigctldRig.CleanSerialPort(r.Port, OperatingSystem.IsWindows());
                    var pttPort = RigctldRig.CleanSerialPort(r.PttPort, OperatingSystem.IsWindows());
                    var opened = await RigctldRig.StartAsync(new RigctldOptions(exe, r.Model.Value, port, r.Baud, r.Ptt, pttPort, r.Config, r.PowerOnAtStart), Guard, Clock, _cts.Token)
                        .ConfigureAwait(false);
                    opened.MaxPowerOverride = () => Settings.Current.Profile.Rig.MaxPowerWatts;
                    rig = opened;
                    status = new ServiceStatus(ServiceHealth.Ok, rig.Name, Clock.UtcNow);
                    usage = "ok";
                }
                catch (RigException ex)
                {
                    rig = new VoxRig(dialHz);
                    status = new ServiceStatus(ServiceHealth.Down, ex.Message, Clock.UtcNow);
                    _rigRetry = true;
                    usage = "failed";
                }
            }
        }
        _rigKey = RigKey(r);
        if (track && usage is not null) TrackRadio(r.Mode, r.Mode == RigModes.Hamlib ? r.Model : null, usage);
        rig.Faulted += (sender, f) =>
        {
            // A radio already replaced can still report a late fault while it shuts down; that is not this radio's state.
            if (!ReferenceEquals(sender, _rig)) return;
            // Logged, so a "transmit keeps stopping" report's log shows what the radio link did.
            Log.Warning("Radio fault: {Message}", f.Message);
            Session?.SetService(ServiceNames.Radio, new ServiceStatus(ServiceHealth.Down, f.Message, f.TimeUtc));
        };
        if (rig is RigctldRig hamlib)
        {
            hamlib.ReadFailed += (sender, why) =>
            {
                if (ReferenceEquals(sender, _rig)) Log.Information("{Why}", why);
            };
        }
        _rig = rig;
        Transmitter?.SetRig(rig);
        if (Plan.MutesTransmitAudio(r))
        {
            Transmitter?.SetOutput(_mutedOutput ??= new NullAudioOutput { RealTime = true });
            if (HamlibModels.IsTestModel(r.Model) && status.Health == ServiceHealth.Ok)
                status = status with { Message = Loc.T("Hamlib test radio (transmit audio muted)") };
        }
        else
        {
            Transmitter?.SetOutput(_output);
        }
        _rigOpenStatus = status.Health == ServiceHealth.Ok ? status : null;
        // The old radio's mode no longer applies; the next poll reads the new one's. No radio set up and no simulation
        // keeps the "why is it quiet" line hidden (rule 2).
        Session?.SetRigMode(null);
        Session?.SetRadioSetUp(Plan.SimulatedRig || r.Mode != RigModes.None);
        Session?.SetService(ServiceNames.Radio, status);
        if (Session is not null && status.Health == ServiceHealth.Ok) _ = ApplyKeyboardRadioAsync();
        if (!ReferenceEquals(old, rig)) await old.DisposeAsync().ConfigureAwait(false);
        CatShare?.RadioChanged();
    }

    private async Task RigPollLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1000, _cts.Token).ConfigureAwait(false);
                // The full poll's four commands share the radio's line with the PTT command, so it never runs during
                // a transmission or with one about to start. On the air, the dial alone is read, so a VFO moved
                // during the transmission still meets the band-edge check (Session.SetDial).
                var poll = PollNow(Transmitter.Transmitting, Transmitter.Pending is not null);
                if (poll == RadioPoll.Nothing) continue;
                var retunes = Volatile.Read(ref _retunesDone);
                if (Volatile.Read(ref _retunesRunning) > 0) continue;
                if (poll == RadioPoll.FrequencyOnly)
                {
                    var hz = await _rig.GetFrequencyAsync(_cts.Token).ConfigureAwait(false);
                    if (Volatile.Read(ref _retunesRunning) == 0 && Volatile.Read(ref _retunesDone) == retunes && hz != Session.Snapshot.DialHz)
                        Session.SetDial(hz);
                    continue;
                }
                var st = await _rig.GetStateAsync(_cts.Token).ConfigureAwait(false);
                // Costas retuned while this poll was out: what it read may be the old frequency.
                if (Volatile.Read(ref _retunesRunning) > 0 || Volatile.Read(ref _retunesDone) != retunes) continue;
                if (BandPlan.BandChange(Session.Config.Band, st.FrequencyHz) is { } band) await FollowRadioBandAsync(band, st.FrequencyHz).ConfigureAwait(false);
                else if (st.FrequencyHz != Session.Snapshot.DialHz) Session.SetDial(st.FrequencyHz);
                Session.SetPassband(st.PassbandHz);
                // A VOX setup has no CAT: its mode is a placeholder, not something the radio reported.
                Session.SetRigMode(_rig is VoxRig ? null : st.Mode);
                // Recovery after a fault, only for a radio that opened properly: a placeholder for a missing or
                // failed radio answers polls too, and must not turn the indicator green (that would allow transmit).
                if (_rigOpenStatus is { } ok && Session.Snapshot.Services[ServiceNames.Radio].Health != ServiceHealth.Ok)
                    Session.SetService(ServiceNames.Radio, ok with { SinceUtc = Clock.UtcNow });
            }
            catch (Exception ex) when (ex is RigException or ObjectDisposedException)
            {
                // ObjectDisposedException: the radio was replaced or restarted mid-poll. Keep polling the new one.
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    // What the radio poll reads: the whole state when idle, the dial alone while on the air, nothing while PTT is
    // about to be keyed for a prepared transmission (its PTT command must not wait behind a poll).
    internal static RadioPoll PollNow(bool transmitting, bool pending) =>
        pending ? RadioPoll.Nothing : transmitting ? RadioPoll.FrequencyOnly : RadioPoll.State;

    // The operator changed band on the radio itself: the radio is right, so Costas moves to that band (menu, station list,
    // per-band transmit level, saved band) without retuning it. A transmission prepared for the old band never starts.
    private async Task FollowRadioBandAsync(string band, long dialHz)
    {
        var mode = Session.Config.Mode;
        Log.Information("Radio changed band to {Band} ({Dial} Hz); following it", band, dialHz);
        Settings.Update(s => s.Operating.Band = band);
        Session.SetBand(band, mode, dialHz);
        Usage?.Track("band_changed", UsageEvents.BandMode(band, ModeInfo.Name(mode)));
        await StopTransmitterForRetuneAsync().ConfigureAwait(false);
    }

    // Once a second: is receive audio arriving, and is it silent or clipping? A fault that lasts half a minute of receiving
    // goes on the status line (the radio mutes its audio while transmitting, so those seconds and two after do not count).
    // The same readings, classified as Setup's meter does them, settle into the level the "why is it quiet" line uses.
    private async Task ReceiveLevelLoopAsync()
    {
        var watch = new ReceiveLevelWatch();
        var trend = new InputLevelTrend();
        CapturePump? pump = null;
        long samples = 0;
        var txUntil = DateTime.MinValue;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(_cts.Token).ConfigureAwait(false))
            {
                try
                {
                    var now = Clock.UtcNow;
                    if (Transmitter.Transmitting) txUntil = now + TimeSpan.FromSeconds(2);
                    var current = _pump;
                    if (current is null)
                    {
                        // No input device (none configured, or it failed): the Audio indicator already says so.
                        if (watch.Problem != ReceiveLevelProblem.None) Session.SetReceiveLevelWarning(null);
                        watch = new ReceiveLevelWatch();
                        if (trend.Clear()) Session.SetInputLevel(null, null);
                        pump = null;
                        continue;
                    }
                    if (!ReferenceEquals(current, pump))
                    {
                        pump = current;
                        samples = current.SamplesReceived;
                        current.TakePeakDbfs();
                        if (trend.Clear()) Session.SetInputLevel(null, null);
                        continue;
                    }
                    var total = current.SamplesReceived;
                    var peak = current.TakePeakDbfs();
                    if (watch.Update(total - samples, peak, now < txUntil)) Session.SetReceiveLevelWarning(ReceiveLevelWatch.Text(watch.Problem));
                    if (now >= txUntil)
                    {
                        var level = total == samples ? InputLevelState.NoAudio : InputLevelClassifier.Classify(current.LevelDbfs, peak);
                        trend.Add(level, level == InputLevelState.NoAudio ? InputLevelClassifier.SilenceDbfs : current.LevelDbfs);
                        Session.SetInputLevel(trend.State, trend.RmsDbfs);
                    }
                    samples = total;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warning(ex, "Receive level check failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // Runs a background loop under the supervisor, so an unexpected error restarts it instead of ending it for the session.
    private void Supervise(string name, Func<Task> loop) => _ = Task.Run(() => LoopSupervisor.RunAsync(name, loop, _cts.Token));

    /// <summary>Daily copies of the log and settings (<see cref="LogBackup"/>), in <see cref="AppPaths.Backups"/>.</summary>
    public LogBackup? Backup { get; private set; }

    // Takes a copy of the log and settings at start-up if the newest is a day old, then checks hourly. A copy that
    // cannot be written is logged and tried again at the next check.
    private async Task BackupLoopAsync()
    {
        var backup = Backup ??= new LogBackup(Database, Paths.Backups, Paths.Settings);
        while (!_cts.IsCancellationRequested)
        {
            var now = DateTime.UtcNow;
            if (backup.IsDue(now))
            {
                try
                {
                    var path = backup.Run(now);
                    Log.Information("Backed up the log to {Path}", path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
                {
                    Log.Warning(ex, "Could not back up the log to {Folder}", backup.Folder);
                }
            }
            await Task.Delay(TimeSpan.FromHours(1), _cts.Token).ConfigureAwait(false);
        }
    }

    /// <summary>The ADIF copy of the log in <see cref="AppPaths.Backups"/> (<see cref="LogCopyService"/>).</summary>
    public LogCopyService? LogCopy { get; private set; }

    // Starts the ADIF log copy. Unlike the daily database copies it also runs in simulation: it holds nothing the log
    // does not, and the Settings page shows it. Every write to the log asks for a rewrite.
    private void StartLogCopy()
    {
        var copy = LogCopy = new LogCopyService(new AdifLogMirror(() => Qsos.List(), Paths.Backups), Clock);
        copy.StatusChanged += st => Session.SetService(ServiceNames.LogCopy, st.Error is null
            ? new ServiceStatus(ServiceHealth.Ok, Loc.T("ADIF log copy written"), Clock.UtcNow)
            : new ServiceStatus(ServiceHealth.Down, st.NextTryUtc is { } t ? Loc.F("Could not write the ADIF log copy: {0} Trying again at {1:HH:mm}.", st.Error, t.ToLocalTime()) : Loc.F("Could not write the ADIF log copy: {0} Trying again later.", st.Error), Clock.UtcNow));
        Qsos.Changed += copy.Request;
        Supervise("Log copy", () => copy.RunAsync(_cts.Token));
    }

    // Measures the PC clock against internet time at start and then hourly, every 15 minutes while correcting (a PC
    // clock that is off usually drifts too), and 5 minutes after no server answered.
    private async Task ClockCheckLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var recheck = _clockRecheck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var r = await new SntpClient().MeasureAsync(_cts.Token).ConfigureAwait(false);
                if (r is not null) Sntp = r;
                await ApplyClockCorrectionAsync().ConfigureAwait(false);
                TrackDay();
                var wait = r is null ? TimeSpan.FromMinutes(5)
                    : Settings.Current.Operating.CorrectClock ? TimeSpan.FromMinutes(15) : TimeSpan.FromHours(1);
                await Task.WhenAny(Task.Delay(wait, _cts.Token), recheck.Task).ConfigureAwait(false);
                _cts.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    // Sets the correction from the latest measurement and the setting, and tells the session the offset that remains.
    // A change waits for a transmission in progress to end; the slot clock then takes it at the next slot boundary.
    private async Task ApplyClockCorrectionAsync()
    {
        var r = Sntp;
        var current = CorrectedClock.Correction;
        var next = ClockCorrection.Next(Settings.Current.Operating.CorrectClock, r?.Offset, r?.RoundTrip ?? TimeSpan.Zero, current);
        if (next != current)
        {
            for (var i = 0; i < 30 && Transmitter.Transmitting; i++) await Task.Delay(TimeSpan.FromSeconds(1), _cts.Token).ConfigureAwait(false);
            CorrectedClock.SetCorrection(next);
            Log.Information("Clock correction {Old:+0.000;-0.000} s -> {New:+0.000;-0.000} s (SNTP {Offset:+0.000;-0.000} s, round trip {Rtt:0} ms)",
                current.TotalSeconds, next.TotalSeconds, r?.Offset.TotalSeconds ?? 0, r?.RoundTrip.TotalMilliseconds ?? 0);
        }
        if (r is not null) Session.SetClockOffset((r.Offset - next).TotalSeconds, stepped: next != current);
    }

    /// <summary>The repository's or app's samples folder.</summary>
    public static string FindSamples()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            var p = Path.Combine(dir.FullName, "samples");
            if (Directory.Exists(p)) return p;
        }
        return Path.Combine(AppContext.BaseDirectory, "samples");
    }

    /// <summary>
    /// Switches the radio off as Costas closes, when the profile asks for it: never in simulation, never when Costas is
    /// closing to update itself (it reopens at once), and only for a radio on Hamlib. Gives up after 5 seconds.
    /// </summary>
    internal async Task<bool> PowerOffOnExitAsync()
    {
        if (Simulating || !Settings.Current.Profile.Rig.PowerOffAtClose || Updates is { Applying: true } || _rig is not RigctldRig rig) return false;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var off = await rig.PowerOffAsync(cts.Token).ConfigureAwait(false);
        if (off) Log.Information("Switched the radio off on exit");
        else Log.Warning("Switching the radio off on exit failed: the radio or its Hamlib driver did not accept set_powerstat");
        return off;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // Once only: a UI test stops the app before its window goes, then disposes it again on the way out.
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0) return;
        try
        {
            await Transmitter.HaltAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Halt on exit failed");
        }
        try
        {
            // The operator's own power comes back if RTTY capped it.
            using var restore = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            if (await _keyboardRadio.RestoreAsync(_rig, restore.Token).ConfigureAwait(false) is { } why)
                Log.Warning("Exit: {Why}", why);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Restoring the radio's power on exit failed");
        }
        _cts.Cancel();
        if (Remote is not null) await Remote.DisposeAsync().ConfigureAwait(false);
        if (CatShare is not null) await CatShare.DisposeAsync().ConfigureAwait(false);
        if (RadioPower is not null) await RadioPower.DisposeAsync().ConfigureAwait(false);
        if (RadioControls is not null) await RadioControls.DisposeAsync().ConfigureAwait(false);
        if (Accessories is not null) await Accessories.DisposeAsync().ConfigureAwait(false);
        _loop?.Dispose();
        // After the slot thread has stopped posting: a contact still waiting to be written reaches the log.
        _work?.Dispose();
        _stats?.Dispose();
        _pump?.Dispose();
        _keyboardSim?.Dispose();
        Keyboard?.Dispose();
        _input?.Dispose();
        _output?.Dispose();
        _mutedOutput?.Dispose();
        LogHold?.ReleaseAll(); // before the services that send a released contact on stop
        Qrz?.Dispose();
        Lotw?.Dispose();
        if (Eqsl is not null) await Eqsl.DisposeAsync().ConfigureAwait(false);
        if (Cloudlog is not null) await Cloudlog.DisposeAsync().ConfigureAwait(false);
        if (ClubLog is not null) await ClubLog.DisposeAsync().ConfigureAwait(false);
        if (HrdLog is not null) await HrdLog.DisposeAsync().ConfigureAwait(false);
        if (Wsprnet is not null) await Wsprnet.DisposeAsync().ConfigureAwait(false);
        if (Mqtt is not null) await Mqtt.DisposeAsync().ConfigureAwait(false);
        Udp?.Dispose();
        Loggers?.Dispose();
        Updates?.Dispose();
        if (Usage is not null)
        {
            Usage.Track("app_closed", new Dictionary<string, object>
            {
                ["length"] = UsageEvents.RunLength(Clock.UtcNow - _usageStartedUtc),
                ["contacts"] = UsageEvents.Capped(_usageContacts),
            });
            await Usage.DisposeAsync().ConfigureAwait(false);
        }
        Pota?.Dispose();
        Dxpeditions?.Dispose();
        Recording?.Dispose();
        NeighbourHistory?.Flush();
        if (Psk is not null) await Psk.DisposeAsync().ConfigureAwait(false);
        if (Rbn is not null) await Rbn.DisposeAsync().ConfigureAwait(false);
        if (Cluster is not null) await Cluster.DisposeAsync().ConfigureAwait(false);
        await PowerOffOnExitAsync().ConfigureAwait(false);
        await _rig.DisposeAsync().ConfigureAwait(false);
        foreach (var d in _disposables) d.Dispose();
        // Last: an update starts the new version as soon as this returns, and it must be able to take the lock.
        Instance?.Dispose();
        _decoder?.Dispose();
        _notifications?.Dispose();
        Guard.Dispose();
        Crashes?.Dispose();
        await Log.CloseAndFlushAsync().ConfigureAwait(false);
    }
}
