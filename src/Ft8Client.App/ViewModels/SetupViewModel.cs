// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ft8Client.App.Services;
using Ft8Client.Audio.Backends;
using Ft8Client.Audio.Dsp;
using Ft8Client.Core.Decoding;
using Ft8Client.Core.Messages;
using Ft8Client.Data.Secrets;
using Ft8Client.Data.Settings;
using Ft8Client.Rig;
using Ft8Client.Rig.Flex;
using Ft8Client.App.Localization;

namespace Ft8Client.App.ViewModels;

/// <summary>The six-step first-run setup. Every step can be revisited from the menu.</summary>
public sealed partial class SetupViewModel : ObservableObject
{
    /// <summary>Step names for the left rail.</summary>
    public static readonly IReadOnlyList<string> StepNames = ["Station", "Radio", "Audio", "Transmit test", "Clock check", "QRZ"];

    private readonly AppHost _host;
    private IReadOnlyList<HamlibModel> _allModels = [];
    private CancellationTokenSource? _scan;
    private InputLevelMonitor? _monitor;

    /// <summary>Creates the wizard from current settings.</summary>
    public SetupViewModel(AppHost host)
    {
        _host = host;
        var s = host.Settings.Current;
        Callsign = s.Profile.Callsign;
        Grid = s.Profile.Grid;
        UnitsKm = s.Appearance.Units == "km";
        AudioOnly = s.Profile.Rig.Mode == RigModes.Vox;
        var networkModel = s.Profile.Rig.Model is { } m && HamlibModel.IsNetworkModel(m);
        Port = networkModel ? string.Empty : RigctldRig.CleanSerialPort(s.Profile.Rig.Port, OperatingSystem.IsWindows()) ?? string.Empty;
        NetworkAddress = networkModel && IsNetworkAddress(s.Profile.Rig.Port)
            ? s.Profile.Rig.Port!
            : HamlibModel.DefaultAddressFor(s.Profile.Rig.Model ?? 0) ?? (networkModel ? string.Empty : "127.0.0.1:4532");
        Baud = s.Profile.Rig.Baud?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        Ptt = s.Profile.Rig.Ptt;
        PttPort = RigctldRig.CleanSerialPort(s.Profile.Rig.PttPort, OperatingSystem.IsWindows()) ?? string.Empty;
        HamlibConfig = s.Profile.Rig.Config ?? string.Empty;
        PowerOnAtStart = s.Profile.Rig.PowerOnAtStart;
        PowerOffAtClose = s.Profile.Rig.PowerOffAtClose;
        foreach (var p in RigctldRig.SerialPorts()) Ports.Add(p);
        RefreshPttPortChoices();
        foreach (var d in host.AudioBackend.ListInputs()) Inputs.Add(d);
        foreach (var d in host.AudioBackend.ListOutputs()) Outputs.Add(d);
        // A saved device is found by id, or by name when Windows gave it a new id. With nothing saved yet the radio's
        // USB sound card is offered (the operator still sees and saves it). A saved device that is not plugged in
        // stays saved: leaving the list blank must not forget it.
        var audio = s.Profile.Audio;
        Input = AudioDeviceMatch.Find(Inputs, audio.InputId, audio.InputName)
                ?? (audio.InputId is null ? AudioDeviceMatch.SuggestRadio(Inputs) : null);
        Output = AudioDeviceMatch.Find(Outputs, audio.OutputId, audio.OutputName)
                 ?? (audio.OutputId is null ? AudioDeviceMatch.SuggestRadio(Outputs) : null);
        _missingInput = Input is null && audio.InputId is not null ? (audio.InputId, audio.InputName) : null;
        _missingOutput = Output is null && audio.OutputId is not null ? (audio.OutputId, audio.OutputName) : null;
        AudioMissingText = MissingText(_missingInput?.Name, _missingOutput?.Name);
        LogbookKey = host.Secrets.Get(SecretNames.QrzLogbookKey(s.Profile.Id)) ?? string.Empty;
        QrzUser = host.Secrets.Get(SecretNames.QrzUsername) ?? string.Empty;
        QrzPassword = host.Secrets.Get(SecretNames.QrzPassword) ?? string.Empty;
        UploadSpots = s.PskReporter.UploadSpots;
        _ = LoadModelsAsync(s.Profile.Rig.Model);
        Track("setup_opened", "first_time", s.SetupComplete ? "no" : "yes");
        if (!host.Simulating) _ = SearchFlexAsync();
    }

    // FlexRadio ---------------------------------------------------------------

    /// <summary>FlexRadios heard on the network, each offered with a "Use this radio" button.</summary>
    public ObservableCollection<FlexFoundRadio> FoundRadios { get; } = [];

    /// <summary>A FlexRadio was found.</summary>
    public bool HasFoundRadios => FoundRadios.Count > 0;

    /// <summary>What setting up a found FlexRadio did, or what is missing.</summary>
    [ObservableProperty]
    public partial string FlexNote { get; set; } = string.Empty;

    private bool _searchingFlex;

    /// <summary>
    /// Listens for FlexRadio discovery broadcasts for a few seconds. Nothing is shown unless a radio answers, so
    /// stations without one never see it.
    /// </summary>
    [RelayCommand]
    private async Task SearchFlexAsync()
    {
        if (_searchingFlex) return;
        _searchingFlex = true;
        try
        {
            var radios = await FlexDiscovery.ListenAsync(TimeSpan.FromSeconds(4), CancellationToken.None);
            foreach (var r in radios)
            {
                if (!FoundRadios.Any(f => f.Info.Ip == r.Ip)) FoundRadios.Add(new FlexFoundRadio(r));
            }
            OnPropertyChanged(nameof(HasFoundRadios));
        }
        finally
        {
            _searchingFlex = false;
        }
    }

    /// <summary>
    /// Sets Costas up for a found FlexRadio in one go: Hamlib's SmartSDR Slice model for the slice being operated (the
    /// transmit slice, as the radio reports it), the radio's address, CAT keying, and its DAX audio devices when they are
    /// there. Then it tests the connection. Nothing is transmitted.
    /// </summary>
    [RelayCommand]
    private async Task UseFlexRadioAsync(FlexFoundRadio? radio)
    {
        if (radio is null || Busy) return;
        AudioOnly = false;
        FlexNote = Loc.F("Asking the {0} which slice you operate…", radio.Info.Model);
        var slices = await FlexSliceProbe.ProbeAsync(radio.Info.Ip, radio.Info.Port, CancellationToken.None);
        if (ApplyFlex(radio, FlexSlice.Pick(slices))) await ScanAsync();
    }

    /// <summary>Fills in the radio and audio for <paramref name="radio"/> operated on <paramref name="slice"/>; false when Hamlib cannot.</summary>
    internal bool ApplyFlex(FlexFoundRadio radio, FlexSlice? slice)
    {
        var index = slice?.Index ?? 0;
        var model = _allModels.FirstOrDefault(m => m.Number == HamlibModel.SmartSdrSliceA + index);
        if (model is null)
        {
            FlexNote = Loc.T("This computer's Hamlib has no SmartSDR Slice models, which talk to the radio directly; they need Hamlib 4.6 or newer.")
                + (OperatingSystem.IsLinux() ? Loc.T(" Update your distribution's Hamlib (libhamlib-utils), then come back.") : Loc.T(" Use SmartSDR CAT with Kenwood › TS-2000 instead (see the manual)."));
            return false;
        }
        Manufacturer = model.Manufacturer;
        Model = model;
        NetworkAddress = radio.Info.Address;
        Ptt = "cat";
        OnPropertyChanged(nameof(PttChoice));
        OnPropertyChanged(nameof(UsesPttLine));

        RefreshAudioDevices();
        var channel = slice is { DaxChannel: > 0 } ? slice.DaxChannel : 1;
        var input = AudioDeviceMatch.SuggestFlex(Inputs, transmit: false, channel);
        var output = AudioDeviceMatch.SuggestFlex(Outputs, transmit: true);
        if (input is not null) Input = input;
        if (output is not null) Output = output;
        var sliceText = slice is null ? Loc.T("slice A (the radio did not say which slice is open)") : Loc.F("slice {0}", (slice.Letter.Length > 0 ? slice.Letter : model.Model[^1..]));
        var audioText = input is not null && output is not null
            ? Loc.F("Audio: {0} in, {1} out.", input.Name, output.Name)
            : OperatingSystem.IsLinux()
                ? Loc.T("Its audio devices were not found: in RimuDAX choose DAX mode with TX and RX1 on (and turn on DAX on the slice in RimuSDR), then pick rimu.dax.rx1 and rimu.dax.tx on the Audio step.")
                : Loc.T("Its audio devices were not found: start SmartSDR DAX, then pick DAX Audio RX and DAX Audio TX on the Audio step.");
        FlexNote = Loc.F("Set up for the {0} at {1}, {2}, keyed by CAT. {3}", radio.Info.Model, radio.Info.Address, sliceText, audioText);
        return true;
    }

    /// <summary>Replaces the radio list Hamlib gave, for tests.</summary>
    internal void UseModelsForTests(IReadOnlyList<HamlibModel> models)
    {
        _modelsForTests = true;
        _allModels = models;
    }

    // Set by UseModelsForTests: the radio list read from Hamlib in the background then leaves the test's list (and the
    // make and model a test's search chose) alone, however late it finishes.
    private volatile bool _modelsForTests;

    // Lists the audio devices again, keeping the chosen ones: an SDR program's virtual devices can appear after Setup opened.
    private void RefreshAudioDevices()
    {
        var input = Input;
        var output = Output;
        Inputs.Clear();
        foreach (var d in _host.AudioBackend.ListInputs()) Inputs.Add(d);
        Outputs.Clear();
        foreach (var d in _host.AudioBackend.ListOutputs()) Outputs.Add(d);
        Input = input is null ? null : AudioDeviceMatch.Find(Inputs, input.Id, input.Name);
        Output = output is null ? null : AudioDeviceMatch.Find(Outputs, output.Id, output.Name);
    }

    // Usage statistics for the wizard: which steps are reached and how the radio and transmit tests go. Choices and
    // results only; never the callsign, grid, port, address or QRZ details.
    private int _furthest;
    private bool _skipping;
    private bool _finished;

    private void Track(string name, string key, string value) => _host.Usage?.Track(name, key, value);

    private void Track(string name, Dictionary<string, object> props) => _host.Usage?.Track(name, props);

    private string RadioKind => AudioOnly ? "vox" : Model is null ? "none" : IsNetwork ? "network" : "serial";

    /// <summary>Raised when the wizard closes.</summary>
    public event Action? Close;

    /// <summary>Step names.</summary>
    public IReadOnlyList<string> Steps => StepNames;

    /// <summary>Current step 0 to 5.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NextText), nameof(CanBack), nameof(CanSkip))]
    public partial int Step { get; set; }

    /// <summary>"Next" or "Finish".</summary>
    public string NextText => Step == 5 ? Loc.T("Finish") : Loc.T("Next");

    /// <summary>Back is available.</summary>
    public bool CanBack => Step > 0;

    /// <summary>Steps 4 to 6 can be skipped.</summary>
    public bool CanSkip => Step >= 3;

    /// <summary>A message for the current step.</summary>
    [ObservableProperty]
    public partial string Message { get; set; } = string.Empty;

    // Step 1 ---------------------------------------------------------------

    /// <summary>Callsign.</summary>
    [ObservableProperty]
    public partial string Callsign { get; set; }

    /// <summary>Grid.</summary>
    [ObservableProperty]
    public partial string Grid { get; set; }

    /// <summary>Kilometres instead of miles.</summary>
    [ObservableProperty]
    public partial bool UnitsKm { get; set; }

    // Step 2 ---------------------------------------------------------------

    /// <summary>Manufacturers that Hamlib supports.</summary>
    public ObservableCollection<string> Manufacturers { get; } = [];

    /// <summary>Chosen manufacturer; fills <see cref="Models"/>.</summary>
    [ObservableProperty]
    public partial string? Manufacturer { get; set; }

    /// <summary>Baud rate choices ("Automatic" tries the common rates).</summary>
    public IReadOnlyList<string> BaudChoices { get; } = ["Automatic", "4800", "9600", "19200", "38400", "57600", "115200"];

    /// <summary>Chosen baud rate as shown.</summary>
    public string BaudChoice
    {
        get => string.IsNullOrEmpty(Baud) ? "Automatic" : Baud;
        set => Baud = value == "Automatic" ? string.Empty : value;
    }

    /// <summary>PTT choices.</summary>
    public IReadOnlyList<PttChoice> PttChoices => PttChoice.All;

    /// <summary>Chosen PTT method.</summary>
    public PttChoice? PttChoice
    {
        get => PttChoice.All.FirstOrDefault(c => c.Value == Ptt);
        set
        {
            if (value is null) return;
            Ptt = value.Value;
            OnPropertyChanged();
        }
    }

    /// <summary>Why the radio list is empty (Hamlib missing or failing), or empty when it loaded.</summary>
    [ObservableProperty]
    public partial string ModelListProblem { get; set; } = string.Empty;

    /// <summary>"Same as the CAT port", then the serial ports, for RTS or DTR keying.</summary>
    public ObservableCollection<string> PttPortChoices { get; } = [];

    /// <summary>Separate serial port that RTS or DTR keys, or empty to key the CAT port's line.</summary>
    [ObservableProperty]
    public partial string PttPort { get; set; }

    /// <summary>The PTT port as shown.</summary>
    public string PttPortChoice
    {
        get => string.IsNullOrEmpty(PttPort) ? SameAsCatPort : PttPort;
        set
        {
            // Refilling the list clears the drop-down's selection, which writes null back: that is not a choice.
            if (_refreshingPttPorts) return;
            PttPort = value is null || value == SameAsCatPort ? string.Empty : value;
        }
    }

    private bool _refreshingPttPorts;

    /// <summary>The PTT port choice applies: keying by RTS or DTR.</summary>
    public bool UsesPttLine => Ptt is "rts" or "dtr";

    /// <summary>Extra Hamlib settings for rigctld's -C, for example civaddr=0x94.</summary>
    [ObservableProperty]
    public partial string HamlibConfig { get; set; }

    /// <summary>Ask Hamlib to switch the radio on when Costas starts.</summary>
    [ObservableProperty]
    public partial bool PowerOnAtStart { get; set; }

    /// <summary>Switch the radio off when Costas closes.</summary>
    [ObservableProperty]
    public partial bool PowerOffAtClose { get; set; }

    /// <summary>Whether Hamlib settings are empty or comma-separated name=value pairs.</summary>
    public static bool IsHamlibConfig(string? config) =>
        string.IsNullOrWhiteSpace(config) || HamlibConfigPattern().IsMatch(config);

    // name=value pairs separated by commas; no spaces or commas inside a value, which rigctld's -C cannot carry.
    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*[A-Za-z_][A-Za-z0-9_]*=[^,=\s]+(\s*,\s*[A-Za-z_][A-Za-z0-9_]*=[^,=\s]+)*\s*$")]
    private static partial System.Text.RegularExpressions.Regex HamlibConfigPattern();

    private static string SameAsCatPort => Loc.T("Same as the CAT port");

    private static string ConfigProblem => Loc.T("Enter the Hamlib settings as name=value pairs separated by commas, for example civaddr=0x94.");

    private void RefreshPttPortChoices()
    {
        var chosen = PttPortChoice;
        _refreshingPttPorts = true;
        try
        {
            PttPortChoices.Clear();
            PttPortChoices.Add(SameAsCatPort);
            foreach (var p in Ports) PttPortChoices.Add(p);
            if (!PttPortChoices.Contains(chosen)) PttPortChoices.Add(chosen);
        }
        finally
        {
            _refreshingPttPorts = false;
        }
        OnPropertyChanged(nameof(PttPortChoice));
    }

    /// <summary>Matching models.</summary>
    public ObservableCollection<HamlibModel> Models { get; } = [];

    /// <summary>Chosen model.</summary>
    [ObservableProperty]
    public partial HamlibModel? Model { get; set; }

    /// <summary>The selected model uses a TCP server instead of a serial port.</summary>
    public bool IsNetwork => Model?.IsNetwork == true;

    /// <summary>False when the manufacturer has only one model (FLRig and similar): it is picked already, so the row is hidden.</summary>
    public bool ShowModel => Models.Count != 1;

    /// <summary>The program the selected network model connects to: "rigctld", "flrig".</summary>
    public string ServerName => Model?.ServerName ?? "rigctld";

    /// <summary>Label for the address box: "Flrig server (host:port)".</summary>
    public string ServerLabel => Loc.F("{0}{1} server (host:port)", char.ToUpperInvariant(ServerName[0]), ServerName[1..]);

    /// <summary>Existing rigctld, flrig or other server, in host:port form.</summary>
    [ObservableProperty]
    public partial string NetworkAddress { get; set; } = "127.0.0.1:4532";

    /// <summary>
    /// What Test connection says when a network model's server does not work. <paramref name="reachable"/> is whether a
    /// plain TCP connection to <paramref name="address"/> got through: when it did not, nothing listens there (the program
    /// that should provide it is not running, or uses another port); when it did, the program is there but did not answer
    /// Hamlib. For NET rigctl it names the usual providers and points FlexRadio owners at the SmartSDR Slice models, which
    /// reach the radio with no helper program.
    /// </summary>
    internal static string NetworkProblemText(int model, string serverName, string address, bool reachable, string? problem)
    {
        var text = reachable
            ? Loc.F("{0} accepted the connection, but the radio did not answer through it. {1} The program there may not answer the commands Hamlib starts with, or may not be connected to the radio.", address, problem)
            : Loc.F("Nothing is listening at {0}: the program that should run the {1} server is not running, or listens on another address or port.", address, serverName);
        if (HamlibModel.IsDxLabCommander(model))
        {
            return reachable
                ? Loc.F("DXLab Commander accepted the connection at {0}, but did not report the radio's frequency. {1} Check that Commander itself is connected to the radio (its main window shows the frequency).", address, problem)
                : Loc.F("Nothing is listening at {0}. Start DXLab Commander first, and check its Network Service settings: the port is Commander's Base Port plus 2 (52002 for the default 52000).", address);
        }
        if (model == 2)
        {
            text += reachable
                ? Loc.T(" Check the program's own window for errors and which radio or slice its port is for.")
                : Loc.T(" Start it first: rigctld, Hamlib Launcher, or the Hamlib port of an SDR program's CAT helper (such as RimuCAT), and keep it running.");
            text += Loc.T(" A FlexRadio can also be reached directly, with nothing else running: choose FlexRadio › SmartSDR Slice A (the slice you operate) and the radio's IP address with port 4992.");
        }
        else if (reachable)
        {
            text += Loc.F(" Check that {0} is connected to the radio.", serverName);
        }
        return text;
    }

    // Whether a TCP connection to host:port gets through within 3 s.
    private static async Task<bool> CanConnectAsync(string address, CancellationToken ct)
    {
        if (!Uri.TryCreate("tcp://" + address, UriKind.Absolute, out var uri)) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var tcp = new System.Net.Sockets.TcpClient();
            await tcp.ConnectAsync(uri.IdnHost, uri.Port, timeout.Token);
            return true;
        }
        catch (System.Net.Sockets.SocketException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>Whether an address contains a host and a valid TCP port.</summary>
    public static bool IsNetworkAddress(string? address) =>
        !string.IsNullOrWhiteSpace(address)
        && Uri.TryCreate("tcp://" + address, UriKind.Absolute, out var uri)
        && !string.IsNullOrEmpty(uri.Host) && uri.Port is > 0 and <= 65535
        && string.IsNullOrEmpty(uri.UserInfo) && uri.AbsolutePath == "/"
        && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);

    private static bool IsDefaultAddress(string address) =>
        Enumerable.Range(1, 20).Select(HamlibModel.DefaultAddressFor).Contains(address.Trim(), StringComparer.Ordinal);

    /// <summary>The message shown when the server address is not host:port.</summary>
    public string AddressProblem => Model is { } m && m.IsNetwork && HamlibModel.ExampleAddressFor(m.Number) is null
        ? Loc.F("Enter the {0} server as host:port: the address and TCP port set up in {1}.", ServerName, ServerName)
        : Loc.F("Enter the {0} server as host:port, for example {1}.", ServerName, AddressPlaceholder);

    /// <summary>Example shown in the empty address box: the model's default, or a made-up radio address for SmartSDR.</summary>
    public string AddressPlaceholder => Model is { } m && m.IsNetwork ? HamlibModel.ExampleAddressFor(m.Number) ?? "host:port" : "127.0.0.1:4532";

    /// <summary>
    /// A note about the chosen model, shown under the radio fields: FlexRadio 6xxx connects only over the network, so a
    /// SmartSDR CAT COM port needs Kenwood TS-2000 instead.
    /// </summary>
    public string? ModelNote => AudioOnly ? null : Model?.SetupNote;

    /// <summary>Serial ports.</summary>
    public ObservableCollection<string> Ports { get; } = [];

    /// <summary>Chosen port.</summary>
    [ObservableProperty]
    public partial string Port { get; set; }

    /// <summary>Baud (blank = scan).</summary>
    [ObservableProperty]
    public partial string Baud { get; set; }


    /// <summary>PTT method.</summary>
    [ObservableProperty]
    public partial string Ptt { get; set; }

    /// <summary>Audio and VOX only.</summary>
    [ObservableProperty]
    public partial bool AudioOnly { get; set; }

    /// <summary>Frequency read back from the radio.</summary>
    [ObservableProperty]
    public partial string Readback { get; set; } = string.Empty;

    /// <summary>A scan or test is running.</summary>
    [ObservableProperty]
    public partial bool Busy { get; set; }

    /// <summary>The result of each step of the connection test.</summary>
    public ObservableCollection<CheckLine> RadioChecks { get; } = [];

    // Step 3 ---------------------------------------------------------------

    /// <summary>Input devices.</summary>
    public ObservableCollection<AudioDevice> Inputs { get; } = [];

    /// <summary>Output devices.</summary>
    public ObservableCollection<AudioDevice> Outputs { get; } = [];

    private (string? Id, string? Name)? _missingInput;
    private (string? Id, string? Name)? _missingOutput;

    /// <summary>Says which saved audio device is not plugged in now, or empty.</summary>
    [ObservableProperty]
    public partial string AudioMissingText { get; set; } = string.Empty;

    private static string MissingText(string? input, string? output)
    {
        string Name(string? n) => string.IsNullOrEmpty(n) ? Loc.T("the saved device") : $"\"{n}\"";
        if (input is null && output is null) return string.Empty;
        var what = input is not null && output is not null
            ? Loc.F("Input {0} and output {1} are not connected right now, so the list is blank.", Name(input), Name(output))
            : input is not null ? Loc.F("Input {0} is not connected right now, so the list is blank.", Name(input))
            : Loc.F("Output {0} is not connected right now, so the list is blank.", Name(output));
        return what + " " + Loc.T("Costas keeps your choice and uses it again when the device is back: check the radio is on and its USB cable is plugged in. Or pick another device.");
    }

    /// <summary>Input.</summary>
    [ObservableProperty]
    public partial AudioDevice? Input { get; set; }

    /// <summary>Output.</summary>
    [ObservableProperty]
    public partial AudioDevice? Output { get; set; }

    /// <summary>Input level in dBFS (meter).</summary>
    [ObservableProperty]
    public partial double LevelDb { get; set; } = -120;

    /// <summary>What the input level means and what to change.</summary>
    [ObservableProperty]
    public partial string LevelText { get; set; } = string.Empty;

    /// <summary>The input level has been in the good band for 5 seconds.</summary>
    [ObservableProperty]
    public partial bool InputPassed { get; set; }

    /// <summary>The result of the output check.</summary>
    [ObservableProperty]
    public partial string OutputResult { get; set; } = string.Empty;

    // Step 4 ---------------------------------------------------------------

    /// <summary>Which radio the test tone goes through, or why there is none.</summary>
    [ObservableProperty]
    public partial string TestRadio { get; set; } = string.Empty;

    /// <summary>The operator confirms the radio transmitted.</summary>
    [ObservableProperty]
    public partial bool ToneConfirmed { get; set; }

    // Step 5 ---------------------------------------------------------------

    /// <summary>Clock result.</summary>
    [ObservableProperty]
    public partial string ClockResult { get; set; } = Loc.T("Not measured yet.");

    // Step 6 ---------------------------------------------------------------

    /// <summary>Logbook key.</summary>
    [ObservableProperty]
    public partial string LogbookKey { get; set; }

    /// <summary>QRZ username, for callsign lookups.</summary>
    [ObservableProperty]
    public partial string QrzUser { get; set; }

    /// <summary>QRZ password, for callsign lookups.</summary>
    [ObservableProperty]
    public partial string QrzPassword { get; set; }

    /// <summary>Upload my reception spots to PSK Reporter.</summary>
    [ObservableProperty]
    public partial bool UploadSpots { get; set; }

    /// <summary>Sync progress.</summary>
    [ObservableProperty]
    public partial string SyncProgress { get; set; } = string.Empty;

    partial void OnManufacturerChanged(string? value)
    {
        Models.Clear();
        foreach (var m in _allModels.Where(m => string.Equals(m.Manufacturer, value, StringComparison.Ordinal))) Models.Add(m);
        Model = PickModel(Models, Model);
        OnPropertyChanged(nameof(ShowModel));
        Readback = string.Empty;
    }

    /// <summary>
    /// The model to show after the manufacturer changes: the current one if it is still listed, else the only model
    /// when there is just one (FLRig, TRXManager and similar), so its own fields (a host:port box, not a COM port)
    /// appear without a second pick.
    /// </summary>
    public static HamlibModel? PickModel(IReadOnlyList<HamlibModel> models, HamlibModel? current) =>
        current is not null && models.Contains(current) ? current
        : models.Count == 1 ? models[0]
        : null;

    partial void OnModelChanged(HamlibModel? value)
    {
        // Switching between network models (NET rigctl at 4532, FLRig at 12345) moves an untouched default address
        // to the new model's default; an address the operator typed is kept.
        if (value?.DefaultAddress is { } address && (!IsNetworkAddress(NetworkAddress) || IsDefaultAddress(NetworkAddress)))
            NetworkAddress = address;
        // A network model with no useful default (FlexRadio 6xxx, SmartSDR): another program's default address would
        // only point at the wrong server, so leave the box empty for the operator to fill in.
        else if (value is { IsNetwork: true, DefaultAddress: null } && IsDefaultAddress(NetworkAddress))
            NetworkAddress = string.Empty;
        OnPropertyChanged(nameof(ModelNote));
        OnPropertyChanged(nameof(AddressPlaceholder));
        OnPropertyChanged(nameof(IsNetwork));
        OnPropertyChanged(nameof(ServerName));
        OnPropertyChanged(nameof(ServerLabel));
        Readback = string.Empty;
        RadioChecks.Clear();
        _searchedOnNext = false; // a different radio gets its own search on Next
    }

    partial void OnInputChanged(AudioDevice? value)
    {
        if (Step == 2) StartMonitor();
    }

    partial void OnOutputChanged(AudioDevice? value) => OutputResult = string.Empty;

    partial void OnBaudChanged(string value) => OnPropertyChanged(nameof(BaudChoice));

    partial void OnPttChanged(string value)
    {
        OnPropertyChanged(nameof(PttChoice));
        OnPropertyChanged(nameof(UsesPttLine));
    }

    partial void OnPttPortChanged(string value) => OnPropertyChanged(nameof(PttPortChoice));

    partial void OnAudioOnlyChanged(bool value)
    {
        if (value) Ptt = "vox";
        else if (Ptt == "vox") Ptt = "cat";
        OnPropertyChanged(nameof(PttChoice));
        OnPropertyChanged(nameof(ModelNote));
    }

    partial void OnStepChanged(int value)
    {
        if (value > _furthest && value < StepNames.Count)
        {
            _furthest = value;
            Track("setup_step", new Dictionary<string, object> { ["step"] = StepNames[value], ["skipped"] = _skipping ? "yes" : "no" });
        }
        Message = string.Empty;
        if (value == 2) StartMonitor();
        else StopMonitor();
        if (value == 3) DescribeTestRadio();
        if (value == 4) _ = MeasureClockAsync();
    }

    /// <summary>Next / Finish.</summary>
    [RelayCommand]
    private async Task NextAsync()
    {
        if (Busy) return; // a connection test is running; Stop it first
        if (!Validate(out var why))
        {
            Message = why;
            return;
        }
        if (Step == 5)
        {
            await FinishAsync();
            return;
        }
        // A radio chosen with "Find automatically" and never tested has no port, and could never open: find it now. If
        // that fails the results stay on screen; a second Next moves on and the radio can be set up later.
        if (Step == 1 && NeedsPortSearch && !_searchedOnNext)
        {
            _searchedOnNext = true;
            await ScanAsync();
            if (string.IsNullOrEmpty(Port))
            {
                Message = Loc.T("Costas could not find the radio. Fix what is listed above and press Test connection, or press Next to set up the radio later.");
                return;
            }
        }
        // The transmit test must go through the radio and output chosen here, not the ones the app started with.
        if (Step is 1 or 2) await ApplyDevicesAsync();
        Step++;
    }

    private bool _searchedOnNext;

    // A serial radio is chosen but no port: it cannot open until the port is found.
    private bool NeedsPortSearch =>
        !AudioOnly && Model is not null && !IsNetwork && !HamlibModels.IsTestModel(Model.Number) && string.IsNullOrEmpty(Port);

    /// <summary>Back.</summary>
    [RelayCommand]
    private void Back()
    {
        if (Busy) return;
        if (Step > 0) Step--;
    }

    /// <summary>Skip a skippable step.</summary>
    [RelayCommand]
    private async Task SkipAsync()
    {
        if (Busy) return;
        if (Step == 5)
        {
            await FinishAsync();
            return;
        }
        _skipping = true;
        Step++;
        _skipping = false;
    }

    /// <summary>
    /// Test connection: checks each link in turn (rigctld, the serial port, the radio's answer) and lists a ✓ or ✗ line
    /// for each, with what to fix. Finds the port and baud rate when they are not set, then opens the radio with the
    /// chosen settings (the same connection the transmit test and operating use) and reads its dial and mode back.
    /// Never keys the radio.
    /// </summary>
    [RelayCommand]
    private async Task ScanAsync()
    {
        if (Busy) return; // one test at a time: two would fight over the same serial ports
        if (Model is null)
        {
            Message = Loc.T("Choose your radio first.");
            return;
        }
        RadioChecks.Clear();
        Message = string.Empty;
        if (IsNetwork && !IsNetworkAddress(NetworkAddress))
        {
            Check(false, AddressProblem);
            return;
        }
        if (!IsHamlibConfig(HamlibConfig))
        {
            Check(false, ConfigProblem);
            return;
        }
        // DXLab Commander is reached directly, without rigctld.
        var commander = HamlibModel.IsDxLabCommander(Model.Number);
        var exe = commander ? null : HamlibModels.Find("rigctld", _host.Settings.Current.Paths.HamlibDir, Model.Number);
        if (exe is null && !commander)
        {
            Check(false, HamlibMissing);
            return;
        }
        if (!commander) Check(true, Loc.T("Found rigctld (Hamlib)."));
        Busy = true;
        Readback = string.Empty;
        var scan = new CancellationTokenSource();
        _scan = scan;
        var ct = scan.Token;
        try
        {
            if (IsNetwork)
            {
                Message = Loc.F("Connecting to {0} at {1}…", ServerName, NetworkAddress.Trim());
                // Costas reaches the server through its own rigctld (or, for Commander, directly), whose errors are about
                // that hop; a plain connection first tells "nothing there" apart from "there, but not answering".
                var reachable = await CanConnectAsync(NetworkAddress.Trim(), ct);
                if (!reachable)
                {
                    Message = string.Empty;
                    Check(false, NetworkProblemText(Model?.Number ?? 0, ServerName, NetworkAddress.Trim(), reachable: false, null));
                    return;
                }
                Message = Loc.F("Connected to {0}; waiting for the radio to answer through it (up to 40 s)…", NetworkAddress.Trim());
                await ApplyDevicesAsync();
                var (networkState, networkProblem) = await _host.CheckRigAsync(ct);
                Message = string.Empty;
                Track("setup_radio_test", RadioTestProps(networkState is null ? "no_answer" : "ok"));
                if (networkState is null)
                {
                    Check(false, NetworkProblemText(Model?.Number ?? 0, ServerName, NetworkAddress.Trim(), reachable: true, networkProblem));
                    return;
                }
                Readback = Loc.F("{0} MHz {1}", MainViewModel.FormatFrequency(networkState.FrequencyHz), networkState.Mode);
                Check(true, Loc.F("The radio answered through {0} at {1}: {2}.", ServerName, NetworkAddress.Trim(), Readback));
                Check(null, Loc.T("Keying (PTT) is checked on the Transmit test step."));
                return;
            }
            if (!string.IsNullOrEmpty(Port) && !await CheckPortAsync())
            {
                await ApplyDevicesAsync();
                return;
            }
            if (string.IsNullOrEmpty(Port) || string.IsNullOrEmpty(Baud))
            {
                await _host.ReleaseRigAsync(); // the open radio would hold its serial port
                int[] bauds = int.TryParse(Baud, out var b) ? [b] : [115200, 38400, 19200, 9600, 4800];
                if (string.IsNullOrEmpty(Port))
                {
                    // A radio switched on after Setup opened (its USB port appears only then) must be searched too.
                    foreach (var p in RigctldRig.SerialPorts().Where(p => !Ports.Contains(p))) Ports.Add(p);
                    RefreshPttPortChoices();
                }
                var ports = string.IsNullOrEmpty(Port) ? Ports.ToList() : [Port];
                // Searching every port: one another program holds (WSJT-X, flrig, the radio maker's software) cannot
                // answer, so say so instead of "no answer from the radio", and don't spend a rigctld start on it.
                var busy = new List<string>();
                if (string.IsNullOrEmpty(Port))
                {
                    foreach (var p in ports.ToList())
                    {
                        var (open, _) = await Task.Run(() => SerialPortProbe.TryOpen(p), ct);
                        if (open == PortOpenResult.InUse)
                        {
                            busy.Add(p);
                            ports.Remove(p);
                        }
                    }
                }
                var progress = new Progress<(string Port, int Baud)>(t => Message = Loc.F("Trying {0} at {1} baud…", t.Port, t.Baud));
                var hit = await RigctldRig.ScanAsync(exe!, Model.Number, ports, bauds, _host.Guard, _host.Clock, ct, progress, NormalizedConfig);
                Message = string.Empty;
                if (hit is not { } h)
                {
                    Track("setup_radio_test", RadioTestProps(ports.Count == 0 && busy.Count == 0 ? "no_ports" : busy.Count > 0 ? "port_busy" : "not_found"));
                    await ApplyDevicesAsync();
                    if (busy.Count > 0)
                        Check(false, busy.Count == 1
                            ? Loc.F("{0} is in use by another program. Close WSJT-X, JTDX, Flrig, OmniRig or the radio's own software, then test again.", busy[0])
                            : Loc.F("{0} are in use by another program. Close WSJT-X, JTDX, Flrig, OmniRig or the radio's own software, then test again.", string.Join(", ", busy)));
                    Check(false, (ports.Count == 0 && busy.Count == 0 ? Loc.T("No serial ports were found. Check the radio's USB cable and its driver. ")
                        : ports.Count == 0 ? string.Empty : busy.Count == 0 ? Loc.T("No answer from the radio on any port. ") : Loc.T("No answer from the radio on the other ports. ")) + NoAnswerAdvice);
                    return;
                }
                Port = h.Port;
                Baud = h.Baud.ToString(CultureInfo.InvariantCulture);
                Check(true, Loc.F("Found the radio on {0} at {1} baud.", h.Port, h.Baud));
            }
            Message = Loc.F("Connecting to the radio on {0}…", Port);
            await ApplyDevicesAsync();
            var (state, problem) = await _host.CheckRigAsync(ct);
            Message = string.Empty;
            Track("setup_radio_test", RadioTestProps(state is null ? "no_answer" : "ok"));
            if (state is null)
            {
                Check(false, Loc.F("The radio did not answer on {0} at {1} baud. {2} {3}", Port, Baud, problem, NoAnswerAdvice));
                return;
            }
            Readback = Loc.F("{0} MHz {1}", MainViewModel.FormatFrequency(state.FrequencyHz), state.Mode);
            Check(true, Loc.F("The radio answered: {0}.", Readback));
            Check(null, Loc.T("Keying (PTT) is checked on the Transmit test step."));
        }
        catch (OperationCanceledException)
        {
            Message = string.Empty;
            Track("setup_radio_test", RadioTestProps("stopped"));
            Check(false, Loc.T("Test stopped."));
            await ApplyDevicesAsync();
        }
        finally
        {
            if (ReferenceEquals(_scan, scan)) _scan = null;
            scan.Dispose();
            Busy = false;
        }
    }

    private Dictionary<string, object> RadioTestProps(string result)
    {
        var p = new Dictionary<string, object> { ["result"] = result, ["link"] = RadioKind };
        if (Model is not null) p["rig_model"] = Model.Number.ToString(CultureInfo.InvariantCulture);
        return p;
    }

    /// <summary>Stops a running connection test.</summary>
    [RelayCommand]
    private void CancelScan() => _scan?.Cancel();

    // Opens the chosen port on its own before rigctld is started, so a missing port or one held by another program is
    // reported as such instead of as "the radio does not answer".
    private async Task<bool> CheckPortAsync()
    {
        var present = RigctldRig.SerialPorts();
        foreach (var p in present.Where(p => !Ports.Contains(p))) Ports.Add(p);
        RefreshPttPortChoices();
        if (!present.Contains(Port, StringComparer.OrdinalIgnoreCase))
        {
            Check(false, Loc.F("{0} is not on this computer now. Check the radio's USB cable and that it is switched on, then choose the port again.", Port));
            return false;
        }
        await _host.ReleaseRigAsync(); // the app's own radio connection would hold the port
        var port = Port;
        var (result, detail) = await Task.Run(() => SerialPortProbe.TryOpen(port));
        switch (result)
        {
            case PortOpenResult.Opened:
                Check(true, Loc.F("{0} opens.", Port));
                return await CheckPttPortAsync();
            case PortOpenResult.InUse:
                Check(false, Loc.F("{0} is in use by another program. Close WSJT-X, JTDX, Flrig, OmniRig or the radio's own software, then test again.", Port));
                return false;
            case PortOpenResult.Missing:
                Check(false, Loc.F("{0} is not on this computer now. Check the radio's USB cable and that it is switched on, then choose the port again.", Port));
                return false;
            default:
                Check(false, Loc.F("{0} could not be opened: {1}", Port, detail));
                return false;
        }
    }

    // A separate RTS or DTR keying port must be there and free too, or rigctld cannot start.
    private async Task<bool> CheckPttPortAsync()
    {
        if (!UsesPttLine || string.IsNullOrEmpty(PttPort) || string.Equals(PttPort, Port, StringComparison.OrdinalIgnoreCase)) return true;
        var port = PttPort;
        var (result, detail) = await Task.Run(() => SerialPortProbe.TryOpen(port));
        switch (result)
        {
            case PortOpenResult.Opened:
                Check(true, Loc.F("The PTT port {0} opens.", port));
                return true;
            case PortOpenResult.InUse:
                Check(false, Loc.F("The PTT port {0} is in use by another program. Close it, then test again.", port));
                return false;
            case PortOpenResult.Missing:
                Check(false, Loc.F("The PTT port {0} is not on this computer now. Check the interface's USB cable, then choose the port again.", port));
                return false;
            default:
                Check(false, Loc.F("The PTT port {0} could not be opened: {1}", port, detail));
                return false;
        }
    }

    private static string HamlibMissing =>
        Loc.T("Hamlib (rigctl and rigctld), which Costas uses to talk to the radio, was not found. Reinstall Costas, or set the Hamlib folder in Settings › Advanced.");

    private static string NoAnswerAdvice =>
        Loc.T("Check that the radio is on, the model is right, and the radio's CAT (CI-V) baud rate matches. On Icom radios also check the CI-V address and that CI-V USB Echo Back is off.");

    private void Check(bool? ok, string text) => RadioChecks.Add(new CheckLine(ok, text));

    /// <summary>
    /// Two-second test tone through the radio chosen on the Radio step. Afterwards it says whether the radio reported
    /// PTT on during the tone, and the ALC and SWR it read.
    /// </summary>
    [RelayCommand]
    private async Task SendTestToneAsync()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            await ApplyDevicesAsync();
            DescribeTestRadio();
            var s = _host.Session.Snapshot;
            var radio = s.Services[Engine.ServiceNames.Radio];
            var (state, problem) = await _host.CheckRigAsync(CancellationToken.None);
            var rigFault = radio.Health == Core.Services.ServiceHealth.Down ? radio.Message : problem;
            // Check the band limits against the dial the radio is on now, not the band last chosen in the app.
            var dial = state?.FrequencyHz ?? s.DialHz;
            var band = Core.Bands.BandPlan.BandOf(dial) ?? s.Band;
            var why = await _host.Transmitter.TuneAsync(1500, 2.0, new Engine.TxGuardInput(band, dial, s.ClockOffsetSeconds, 100, rigFault, true));
            if (why is not null)
            {
                Track("setup_tone", "result", "refused");
                Message = Loc.T("No tone was sent. ") + why;
                return;
            }
            Message = Loc.T("Sending a 2-second tone at 1500 Hz…");
            await Task.Delay(500);
            var ptt = await _host.Rig.ReadPttAsync(CancellationToken.None);
            Track("setup_tone", new Dictionary<string, object> { ["result"] = "sent", ["ptt"] = ptt switch { true => "on", false => "off", null => "unknown" } });
            var keyed = ptt switch
            {
                true => Loc.T("The radio reported transmit during the tone."),
                false => Loc.T("PTT was sent, but the radio reported it was not transmitting. Check the PTT method on the Radio step."),
                null => Loc.T("The radio cannot report whether it transmitted; watch its TX light."),
            };
            var meters = await _host.TxMeters.Idle;
            Message = meters is null
                ? keyed + Loc.T(" Did the radio transmit?")
                : Loc.F("{0} Meters during the tone: {1}. ", keyed, TxMeterText.Summary(meters)) + (meters.Warning ?? Loc.T("Within limits. Did the radio transmit?"));
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Saves the radio and audio choices and opens them, so the transmit test uses them.</summary>
    private async Task ApplyDevicesAsync()
    {
        _host.Settings.Update(SaveDevices);
        await _host.ReopenDevicesAsync();
    }

    private void SaveDevices(AppSettings s)
    {
        s.Profile.Rig.Mode = AudioOnly ? RigModes.Vox : Model is null ? RigModes.None : RigModes.Hamlib;
        s.Profile.Rig.Model = Model?.Number;
        s.Profile.Rig.Port = IsNetwork ? NetworkAddress.Trim() : string.IsNullOrEmpty(Port) ? null : Port;
        s.Profile.Rig.Baud = !IsNetwork && int.TryParse(Baud, out var b) ? b : null;
        s.Profile.Rig.Ptt = Ptt;
        s.Profile.Rig.PttPort = UsesPttLine && !string.IsNullOrEmpty(PttPort) ? PttPort : null;
        s.Profile.Rig.Config = NormalizedConfig;
        s.Profile.Rig.PowerOnAtStart = PowerOnAtStart;
        s.Profile.Rig.PowerOffAtClose = PowerOffAtClose;
        // A blank list over a saved device that is not plugged in keeps that device (see the constructor).
        (s.Profile.Audio.InputId, s.Profile.Audio.InputName) = Input is { } i ? (i.Id, i.Name) : _missingInput ?? (null, null);
        (s.Profile.Audio.OutputId, s.Profile.Audio.OutputName) = Output is { } o ? (o.Id, o.Name) : _missingOutput ?? (null, null);
    }

    // Hamlib settings with the spaces around commas removed, or null for none or an invalid entry.
    private string? NormalizedConfig =>
        string.IsNullOrWhiteSpace(HamlibConfig) || !IsHamlibConfig(HamlibConfig)
            ? null
            : string.Join(',', HamlibConfig.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    private void DescribeTestRadio()
    {
        var radio = _host.Session.Snapshot.Services[Engine.ServiceNames.Radio];
        TestRadio = radio.Health == Core.Services.ServiceHealth.Down
            ? Loc.F("No radio is open, so the test cannot key it: {0}", radio.Message)
            : AudioOnly ? Loc.T("Audio only: the radio keys on the tone by VOX.")
            : IsNetwork ? Loc.F("The tone keys the radio through {0} at {1} ({2}).", ServerName, NetworkAddress.Trim(), PttChoice?.Label ?? Ptt)
            : UsesPttLine && !string.IsNullOrEmpty(PttPort) ? Loc.F("The tone keys the radio with the {0} line on {1}; CAT is on {2}.", Ptt.ToUpperInvariant(), PttPort, Port)
            : Loc.F("The tone keys the radio on {0} ({1}).", Port, PttChoice?.Label ?? Ptt);
    }

    /// <summary>Tests the logbook key.</summary>
    [RelayCommand]
    private async Task TestKeyAsync()
    {
        if (string.IsNullOrWhiteSpace(LogbookKey))
        {
            Message = Loc.T("Enter the logbook API key from your QRZ logbook settings.");
            return;
        }
        var (ok, msg) = await _host.Qrz.TestKeyAsync(LogbookKey.Trim(), CancellationToken.None);
        Message = ok ? Loc.T("Key works. ") + msg : msg;
    }

    /// <summary>Tests the QRZ username and password used for callsign lookups.</summary>
    [RelayCommand]
    private async Task TestLookupAsync()
    {
        if (string.IsNullOrWhiteSpace(QrzUser) || string.IsNullOrEmpty(QrzPassword))
        {
            Message = Loc.T("Enter your QRZ username and password first.");
            return;
        }
        var (_, msg) = await _host.Qrz.TestLookupAsync(QrzUser.Trim(), QrzPassword, CancellationToken.None);
        Message = msg;
    }

    /// <summary>Opens the QRZ Logbook, where the API key is shown.</summary>
    [RelayCommand]
    private static void OpenQrz() => Services.Browser.Open(Services.Browser.QrzLogbook);

    /// <summary>Validates the current step.</summary>
    public bool Validate(out string why)
    {
        why = string.Empty;
        switch (Step)
        {
            case 0:
                if (!Ft8Client.Core.Messages.Callsign.IsValid(Callsign.Trim().ToUpperInvariant()))
                {
                    why = Loc.T("Enter a valid callsign.");
                    return false;
                }
                if (!Ft8Client.Core.Messages.Grid.IsGrid4Or6(Grid.Trim()))
                {
                    why = Loc.T("Enter your grid as 4 or 6 characters, for example DN40.");
                    return false;
                }
                return true;
            case 1 when !AudioOnly && IsNetwork && !IsNetworkAddress(NetworkAddress):
                why = AddressProblem;
                return false;
            case 1 when !AudioOnly && !IsHamlibConfig(HamlibConfig):
                why = ConfigProblem;
                return false;
            // The radio and audio steps can be left for later (Station setup in the menu): an unchecked or missing radio
            // only means the radio indicator says so and transmit is refused until it is set up.
            default:
                return true;
        }
    }

    private async Task FinishAsync()
    {
        var call = Callsign.Trim().ToUpperInvariant();
        _host.Settings.Update(s =>
        {
            s.Profile.Callsign = call;
            s.Profile.Grid = Grid.Trim().ToUpperInvariant();
            s.Appearance.Units = UnitsKm ? "km" : "miles";
            SaveDevices(s);
            s.PskReporter.UploadSpots = UploadSpots;
            s.Qrz.LookupEnabled = !string.IsNullOrWhiteSpace(QrzUser) && !string.IsNullOrEmpty(QrzPassword);
            s.SetupComplete = true;
        });
        var id = _host.Settings.Current.Profile.Id;
        SetOrDelete(SecretNames.QrzLogbookKey(id), LogbookKey.Trim());
        SetOrDelete(SecretNames.QrzUsername, QrzUser.Trim());
        SetOrDelete(SecretNames.QrzPassword, QrzPassword);
        _host.RebuildLogIndex();
        await _host.ReopenDevicesAsync();
        // The rest of setup is saved; stay on this page with the reason so the key can be cleared or skipped.
        if (_secretProblem is { } why)
        {
            _secretProblem = null;
            Message = SecretStoreProblem.Describe(why);
            return;
        }
        if (!string.IsNullOrWhiteSpace(LogbookKey))
        {
            Message = Loc.T("First sync with QRZ…");
            _host.Qrz.SyncProgress += n => MainViewModel.Dispatch(() => SyncProgress = Loc.F("{0} contacts fetched", n));
            Message = await _host.Qrz.SyncNowAsync(CancellationToken.None);
        }
        _finished = true;
        Track("setup_finished", new Dictionary<string, object>
        {
            ["radio"] = RadioKind,
            ["tone_confirmed"] = ToneConfirmed ? "yes" : "no",
            ["qrz_logbook"] = string.IsNullOrWhiteSpace(LogbookKey) ? "off" : "on",
            ["qrz_lookup"] = string.IsNullOrWhiteSpace(QrzUser) ? "off" : "on",
        });
        StopMonitor();
        Close?.Invoke();
    }

    /// <summary>Stops the input meter; called when the window closes by any route.</summary>
    public void Closed()
    {
        StopMonitor();
        if (!_finished) Track("setup_closed", "step", StepNames[Math.Clamp(Step, 0, StepNames.Count - 1)]);
    }

    /// <summary>
    /// Plays one second of silence to the chosen output and checks the device consumed it. Silence, so it cannot trip
    /// the radio's VOX or put anything on the air; whether audio reaches the radio is shown by the transmit test's ALC.
    /// </summary>
    [RelayCommand]
    private async Task CheckOutputAsync()
    {
        if (Output is null)
        {
            OutputResult = Loc.T("Choose an output first.");
            return;
        }
        if (_host.AudioBackend is NullAudioBackend)
        {
            OutputResult = Loc.T("There is no audio hardware in simulation.");
            return;
        }
        OutputResult = Loc.T("Checking…");
        try
        {
            using var output = _host.AudioBackend.OpenOutput(Output.Id, 48_000);
            string? fault = null;
            output.Faulted += (_, why) => fault = why;
            output.Play(new float[output.SampleRate]);
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
            while (output.IsPlaying && fault is null && DateTime.UtcNow < deadline) await Task.Delay(50);
            OutputResult = fault is not null ? Loc.F("✗ The output stopped: {0}", fault)
                : output.IsPlaying ? Loc.T("✗ The output device opened but did not play. Another program may be using it exclusively.")
                : Loc.T("✓ The output device opens and plays. The transmit test checks that the audio reaches the radio.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            OutputResult = Loc.F("✗ The output device could not be opened: {0}", ex.Message);
        }
    }

    private void StartMonitor()
    {
        StopMonitor();
        InputPassed = false;
        LevelDb = -120;
        if (Input is null)
        {
            LevelText = string.Empty;
            return;
        }
        LevelText = Loc.T("Listening…");
        try
        {
            _monitor = InputLevelMonitor.Start(_host.AudioBackend, Input.Id, _host.Clock, r => MainViewModel.Dispatch(() => ShowLevel(r)));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            LevelText = Loc.F("The input device could not be opened: {0}", ex.Message);
        }
    }

    private void StopMonitor()
    {
        var m = _monitor;
        _monitor = null;
        m?.Dispose();
    }

    private void ShowLevel(InputLevelReading r)
    {
        if (_monitor is null) return; // a late update after the meter stopped
        LevelDb = r.RmsDbfs;
        InputPassed = r.Passed;
        LevelText = r.State switch
        {
            InputLevelState.Waiting => Loc.T("Listening…"),
            InputLevelState.NoAudio => Loc.T("No audio is arriving from this device. It may be unplugged, or another program may be using it exclusively.")
                                       + (r.StoppedReason is null ? string.Empty : $" ({r.StoppedReason})"),
            InputLevelState.Silence => Loc.T("The device sends only silence. Check that this is the radio's USB audio device and that the radio's USB audio output is turned up."),
            InputLevelState.TooQuiet => Loc.F("Too quiet ({0:0} dBFS). Turn up the radio's USB audio output level or the computer's recording level.", r.RmsDbfs),
            InputLevelState.TooLoud => Loc.F("Too loud ({0:0} dBFS). Turn down the radio's USB audio output level or the computer's recording level.", r.RmsDbfs),
            InputLevelState.Clipping => Loc.T("Clipping: the audio is being cut off. Turn down the radio's USB audio output level or the computer's recording level."),
            _ => Loc.F("Good level ({0:0} dBFS).", r.RmsDbfs) + (r.Passed ? Loc.T(" The input passes.") : Loc.T(" Hold it there for 5 seconds.")),
        };
    }

    private string? _secretProblem;

    private void SetOrDelete(string name, string value)
    {
        try
        {
            if (string.IsNullOrEmpty(value)) _host.Secrets.Delete(name);
            else _host.Secrets.Set(name, value);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _secretProblem ??= ex.Message;
        }
    }

    private async Task MeasureClockAsync()
    {
        ClockResult = Loc.T("Measuring…");
        var r = await new Integrations.Time.SntpClient().MeasureAsync(CancellationToken.None);
        ClockResult = r is null
            ? Loc.T("No time server answered (offline is fine; the decodes will estimate the offset).")
            : Math.Abs(r.Offset.TotalSeconds) < 0.5
                ? Loc.F("Your clock is {0:0.00} s off. That is fine.", Math.Abs(r.Offset.TotalSeconds))
                : _host.Settings.Current.Operating.CorrectClock && r.Offset.Duration() <= Core.Time.ClockCorrection.MaxCorrection
                    ? Loc.F("Your clock is {0:0.00} s off. Costas corrects for it from internet time, so you can carry on. Syncing it in {1} is still better.", Math.Abs(r.Offset.TotalSeconds), ClockSettingsName)
                    : Loc.F("Your clock is {0:0.00} s off. Sync it in {1} ({2}).", Math.Abs(r.Offset.TotalSeconds), ClockSettingsName, ClockSettingsHow);
    }

    // Where the operator syncs the computer's clock: the Windows page, or on Linux the network time switch.
    private static string ClockSettingsName => OperatingSystem.IsWindows() ? Loc.T("Windows time settings") : Loc.T("your desktop's date and time settings");

    private static string ClockSettingsHow => OperatingSystem.IsWindows()
        ? Loc.T("Settings › Time & language › Date & time › Sync now")
        : Loc.T("turn on network time, or run timedatectl set-ntp true");

    private async Task LoadModelsAsync(int? current)
    {
        var rigctl = HamlibModels.Find("rigctl", _host.Settings.Current.Paths.HamlibDir);
        if (rigctl is null)
        {
            MainViewModel.Dispatch(() => ModelListProblem = HamlibMissing);
            return;
        }
        IReadOnlyList<HamlibModel> loaded;
        try
        {
            var models = await HamlibModels.LoadAsync(rigctl, CancellationToken.None);
            // Radios only the newer bundled Hamlib drives (the FTX-1) join the list; a newer Hamlib that fails to list
            // costs only those radios.
            if (HamlibModels.FindNewerRigctl(_host.Settings.Current.Paths.HamlibDir) is { } newer)
            {
                try
                {
                    models = HamlibModels.WithNewerModels(models, await HamlibModels.LoadAsync(newer, CancellationToken.None));
                }
                catch (Exception ex) when (ex is RigException or System.ComponentModel.Win32Exception or IOException)
                {
                    Serilog.Log.Warning(ex, "The newer Hamlib's radio list could not be read from {Rigctl}", newer);
                }
            }
            loaded = HamlibModels.ForPicker(models, _host.Settings.Current.Developer.Enabled);
        }
        catch (Exception ex) when (ex is RigException or System.ComponentModel.Win32Exception or IOException)
        {
            MainViewModel.Dispatch(() => ModelListProblem = Loc.F("The radio list could not be read from Hamlib ({0}): {1}", rigctl, ex.Message));
            return;
        }
        if (_modelsForTests) return;
        _allModels = loaded;
        if (_allModels.All(m => HamlibModel.IsDxLabCommander(m.Number)))
        {
            MainViewModel.Dispatch(() => ModelListProblem = Loc.F("Hamlib ({0}) listed no radios. Reinstall Costas, or set the Hamlib folder in Settings › Advanced.", rigctl));
            return;
        }
        MainViewModel.Dispatch(() =>
        {
            if (_modelsForTests) return;
            Manufacturers.Clear();
            foreach (var maker in _allModels.Select(m => m.Manufacturer).Distinct(StringComparer.Ordinal)) Manufacturers.Add(maker);
            var chosen = _allModels.FirstOrDefault(m => m.Number == current);
            Manufacturer = chosen?.Manufacturer;
            Model = chosen;
        });
    }
}
