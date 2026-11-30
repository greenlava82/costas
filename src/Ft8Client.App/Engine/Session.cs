// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Audio.Timing;
using Ft8Client.Core;
using Ft8Client.Core.Bands;
using Ft8Client.Core.Contacts;
using Ft8Client.Core.Contests;
using Ft8Client.Core.Decoding;
using Ft8Client.Core.Geo;
using Ft8Client.Core.Keyboard;
using Ft8Client.Core.Logbook;
using Ft8Client.Core.Messages;
using Ft8Client.Core.Pileups;
using Ft8Client.Core.Neighbours;
using Ft8Client.Core.Ranking;
using Ft8Client.Core.Services;
using Ft8Client.Core.Stations;
using Ft8Client.Core.Time;
using Ft8Client.Data.Log;
using Ft8Client.Core.Transmit;

namespace Ft8Client.App.Engine;

/// <summary>
/// The orchestrator: slot clock events in, decodes through the tracker, contact engine and ranker, transmissions
/// out through the transmitter, immutable snapshots to the UI. Headless; the UI only renders snapshots and sends
/// commands. State changes happen under one lock; decoding and I/O happen outside it.
/// </summary>
public sealed partial class Session : Ft8Client.App.Remote.IRemoteTarget
{
    private const int MaxRaw = 1500;
    private const int QuickSpanHz = 100;
    private readonly object _gate = new();
    private readonly IDecoder _decoder;
    private readonly ISlotSource _source;
    private readonly Transmitter _tx;
    private readonly IClock _clock;
    private readonly CountryFile _countries;
    private readonly FrequencyTable _frequencies;
    private readonly ISessionLog? _log;
    private readonly ContactEngine _engine;
    private readonly List<RawDecodeLine> _raw = [];
    private readonly List<(DateTime Slot, int Decodes)> _slotCounts = [];
    private readonly List<SlotActivity> _activity = [];
    private readonly List<(DateTime Slot, SlotParity Parity, List<int> Offsets)> _recentOffsets = [];
    private readonly Dictionary<string, ServiceStatus> _services = new(StringComparer.Ordinal);
    private string? _receiveLevelWarning;
    // The "why is it quiet" line's facts, under _gate: empty received slots, the radio's reported mode (null for a radio
    // that reports none), the settled receive level, and whether a radio is set up (or simulation is on).
    private readonly QuietWatch _quiet;
    private string? _rigMode;
    private InputLevelState? _inputLevel;
    private double? _inputLevelDbfs;
    private bool _radioSetUp;
    private readonly Dictionary<string, CallsignCacheEntry> _lookups = new(StringComparer.Ordinal);
    // Each contact with the callsign it was made under: after a switch to another station profile (another operator)
    // Worked tonight shows only that station's, and switching back shows the first one's again.
    private readonly List<(string Station, TonightContact Contact)> _tonight = [];
    private readonly List<string> _callWhenFree = []; // Watching rows marked "call when free", oldest first
    private const int MaxNeighbourReports = 50000;
    private IReadOnlyDictionary<string, BandOpening> _openings = new Dictionary<string, BandOpening>(StringComparer.Ordinal);
    private DateTime _openingsUtc;
    private BandActivityFeed _bandFeed;
    private bool _openingsDirty;
    private readonly List<BandSample> _samples = [];
    private IReadOnlyDictionary<string, BandOpening> _sampledOpenings = new Dictionary<string, BandOpening>(StringComparer.Ordinal);
    private bool _samplesDirty;
    private IReadOnlyList<BandAdvice> _advice = [];
    private DateTime _adviceUtc;
    private DateTime? _bandFollowedSince; // since when the current band's nearby reports have been followed without a break
    private StationTracker _tracker;
    private PileupTracker _pileups;
    private readonly List<NeighbourReport> _neighbours = [];
    private SessionConfig _config;
    private LogIndex _logIndex = LogIndex.Empty;
    private HearsMe _hearsMe;
    private readonly HashSet<string> _reportSources = new(StringComparer.Ordinal);
    private LotwUsers? _lotwUsers;
    private Core.Pota.PotaParks? _parks;
    private readonly ReceptionHistory _receptionHistory = new();
    private EntityMatch? _myEntity;
    private long _dialHz;
    private int? _passbandHz;
    private int _txOffset = 1500;
    private DateTime? _rigTuningUntil;
    private bool _txOffsetClear = true;
    private DateTime? _lastDecodedSlot;
    private DateTime? _earlyDecodedSlot;
    private TimeSpan _lastDecodeTime;
    private double? _medianDt;
    private double? _sntpOffset;
    private string? _fault;
    private TxMeterResult? _txMeters;
    private TxMeterReading? _txMetersLive;
    private Task _decodeTask = Task.CompletedTask;
    private Task _earlyTask = Task.CompletedTask;
    private (DateTime Slot, HashSet<string> Texts) _rawShown = (DateTime.MinValue, new HashSet<string>(StringComparer.Ordinal));
    private DateTime? _recordingSlot;
    private DateTime? _quickSlot;
    private readonly Dictionary<DateTime, HashSet<string>> _fedToEngine = [];
    private DateTime? _finishedShownAt;
    private LoggedContact? _lastLogged;
    private DateTime _lastContactUtc = DateTime.MinValue;
    private SessionSnapshot _snapshot = new();
    private string? _logFault; // a contact that could not be written to the log
    private int? _watchdogCap;

    /// <summary>Creates a session.</summary>
    public Session(SessionConfig config, IDecoder decoder, ISlotSource source, Transmitter tx, IClock clock, CountryFile countries,
                   FrequencyTable frequencies, ISessionLog? log = null)
    {
        _config = config;
        _decoder = decoder;
        _source = source;
        _tx = tx;
        _clock = clock;
        _quiet = new QuietWatch(clock.UtcNow);
        _countries = countries;
        _frequencies = frequencies;
        _log = log;
        _tracker = new StationTracker(config.MyCall, config.MyGrid, countries, config.Mode);
        _pileups = new PileupTracker(config.Mode);
        _hearsMe = new HearsMe(config.Band, available: false, ModeInfo.Name(config.Mode));
        _myEntity = countries.Lookup(config.MyCall);
        _dialHz = frequencies.Find(config.Band, config.Mode)?.DialHz ?? 14_074_000;
        _txOffset = config.FixedTxOffsetHz ?? 1500;
        _engine = new ContactEngine(config.MyCall, config.MyGrid, config.Contact, clock.UtcNow);
        _engine.Logged += OnLogged;
        _engine.IsFox = call => _tracker.Find(call)?.RunsFox == true; // read under _gate, as every engine call is
        _engine.IsSuperFox = call => _tracker.Find(call)?.RunsSuperFox == true;
        // A station I was calling as an ordinary CQ turned out to be a Fox: my calls move up to where it listens. Under _gate.
        _engine.HoundStarted += _ => { if (_engine.View is { } v) HoundCallOffset(v.MyParity); };
        _tx.Started += OnTxStarted;
        _tx.Ended += (_, _) =>
        {
            bool oneShotDone;
            lock (_gate)
            {
                _txMetersLive = null;
                oneShotDone = _beaconOn && BeaconOneShot && _beaconTxPlanned;
            }
            // The beacon is one-shot: its transmission is over, so it stops (and puts the radio's power back) with nothing on the air.
            if (oneShotDone) StopBeacon(null);
            Publish();
        };
        _tx.Fault += OnTxFault;
        _kbd = new KeyboardContactEngine(config.MyCall);
        _kbd.Logged += OnKeyboardLogged;
        _keys = new KeyboardTransmitter(tx, clock);
        _keys.OverEnded += OnKeyboardOverEnded;
        _keys.Changed += Publish;
        foreach (var name in new[] { ServiceNames.Radio, ServiceNames.Audio, ServiceNames.Decoder, ServiceNames.Qrz, ServiceNames.Psk, ServiceNames.Rbn })
            _services[name] = ServiceStatus.Off("Not started");
        lock (_gate) ReloadContestLog();
        Publish();
    }

    /// <summary>Raised after every change, on the thread that made it. Subscribers marshal to the UI thread.</summary>
    public event Action<SessionSnapshot>? Changed;

    /// <summary>Raised after each decoded slot with its decodes (for interop and the journal).</summary>
    public event Action<DateTime, Mode, IReadOnlyList<Decode>>? SlotDecoded;

    /// <summary>
    /// Raised with the stations a keyboard mode named from their text (for PSK Reporter spots). Keyboard text never raises
    /// <see cref="SlotDecoded"/>: programs listening on WSJT-X UDP understand only FT8 and FT4 decodes.
    /// </summary>
    public event Action<Mode, IReadOnlyList<TextHeard>>? KeyboardHeard;

    /// <summary>Raised after each decoded slot with its audio and decode count (for WAV saving).</summary>
    public event Action<SlotAudio, int>? SlotAudioDecoded;

    /// <summary>Raised when a transmission starts (for the journal and interop).</summary>
    public event Action<PreparedTx, DateTime>? Transmitting;

    /// <summary>Raised when the band or mode changes (for interop Clear).</summary>
    public event Action? BandChanged;

    /// <summary>The latest snapshot.</summary>
    public SessionSnapshot Snapshot
    {
        get { lock (_gate) return _snapshot; }
    }

    /// <summary>Completes when the decode in flight (if any) has been applied.</summary>
    public Task DecodeIdle
    {
        get { lock (_gate) return Task.WhenAll(_decodeTask, _earlyTask, _beaconTask); }
    }

    /// <summary>Decoder runs started so far (full, quick and early), so tests can wait for each to reach the decoder.</summary>
    internal int DecodesStarted { get; private set; }

    /// <summary>Decoder runs whose result has been applied (or dropped), so tests can wait for each to finish.</summary>
    internal int DecodesApplied => Volatile.Read(ref _decodesApplied);

    /// <summary>
    /// Runs work that the slot thread must not wait for: the log write, the journal and the screen rebuild that follow
    /// the start of a transmission or a slot. The app gives it a background queue that keeps the order; by default the
    /// work runs at once on the caller, which is what tests with a manual clock rely on.
    /// </summary>
    public Action<Action> Defer { get; set; } = work => work();

    private int _decodesApplied;

    /// <summary>The configuration.</summary>
    public SessionConfig Config
    {
        get { lock (_gate) return _config; }
    }

    /// <summary>The country file.</summary>
    public CountryFile Countries => _countries;

    /// <summary>The log index in use.</summary>
    public LogIndex LogIndex
    {
        get { lock (_gate) return _logIndex; }
    }

    // ---------------------------------------------------------------- slot clock

    /// <summary>Slot clock events, on the slot thread. Never waits on I/O.</summary>
    public void OnSlotEvent(SlotEvent e)
    {
        // WSPR has its own path: its slots are 2 minutes, decoded by wsprd, with no contact engine.
        if (ModeInfo.IsWspr(Config.Mode))
        {
            OnWsprSlotEvent(e);
            return;
        }
        // The clock changes mode at a slot boundary: the last WSPR slot after a switch to another mode is not for it.
        if (e.Mode == Mode.Wspr && !ModeInfo.IsKeyboard(Config.Mode)) return;
        // In a keyboard mode nothing is cut into slots: text arrives through ApplyText as it is read.
        if (ModeInfo.IsKeyboard(Config.Mode))
        {
            _tx.OnSlotEvent(e);
            return;
        }
        switch (e.Mark)
        {
            case SlotMark.Start:
                OnSlotStart(e);
                break;
            case SlotMark.EarlyDecode:
                OnEarlyDecode(e);
                break;
            case SlotMark.CaptureCutoff:
                OnCutoff(e);
                break;
        }
        _tx.OnSlotEvent(e);
    }

    private void OnSlotStart(SlotEvent e)
    {
        lock (_gate)
        {
            if (_finishedShownAt is { } f && e.SlotStartUtc > f)
            {
                _engine.ClearFinished();
                _finishedShownAt = null;
            }
            else if (_finishedShownAt is null && _engine.View is { Outcome: not ContactOutcome.InProgress })
            {
                _finishedShownAt = e.SlotStartUtc; // an ended contact stays in the top slot for one slot
            }
        }
        PlanFor(e.SlotStartUtc, e.Mode, late: false);
        var transmitting = _tx.Pending is { } p && p.Plan.SlotStartUtc == e.SlotStartUtc;
        lock (_gate) _recordingSlot = transmitting ? null : e.SlotStartUtc;
        if (transmitting) _source.CancelSlot();
        else _source.BeginSlot(e.SlotStartUtc, e.Mode);
        Defer(Publish);
    }

    /// <summary>
    /// The early pass, as WSJT-X runs it: with a decoder that keeps jt9 running, the first 11.8 s of an FT8 slot are
    /// decoded while the slot is still running. Its decodes go to the contact engine, the raw decodes and the station
    /// list at once; missed slots and the slot's counts wait for the full decode, which lists every decode of the slot.
    /// </summary>
    private void OnEarlyDecode(SlotEvent e)
    {
        if (_decoder is not IEarlyDecoder early || !early.HasEarlyPass(e.Mode)) return;
        lock (_gate)
        {
            if (_recordingSlot != e.SlotStartUtc) return;
        }
        var audio = _source.Peek(e.SlotStartUtc, e.Mode);
        if (audio is null) return;
        var ctx = FullContext();
        lock (_gate)
        {
            DecodesStarted++;
            _earlyTask = Task.Run(() => EarlyDecodeAsync(early, audio, ctx));
        }
    }

    private async Task EarlyDecodeAsync(IEarlyDecoder early, SlotAudio audio, DecodeContext ctx)
    {
        try
        {
            await ApplyEarlyDecodeAsync(early, audio, ctx).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Increment(ref _decodesApplied);
        }
    }

    private async Task ApplyEarlyDecodeAsync(IEarlyDecoder early, SlotAudio audio, DecodeContext ctx)
    {
        DecodeResult result;
        try
        {
            result = await early.DecodeEarlyAsync(audio, ctx, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return; // the full decode still runs
        }
        if (!result.Succeeded || result.Decodes.Count == 0) return;
        lock (_gate)
        {
            if (audio.Mode != _config.Mode || HeardBeforeMove(audio.SlotStartUtc)) return;
            var heard = result.Decodes.Select(HeardMessage.From).ToList();
            AddRaw(audio.SlotStartUtc, heard);
            FeedEngine(audio.SlotStartUtc, audio.Mode, heard, _clock.UtcNow);
            // The stations heard go into Next in line now, about 2 s before the full decode lands (owner request
            // 2026-11-13). Display only: the engine has them already. Skipped if the full decode got there first.
            if (_lastDecodedSlot is not { } done || done < audio.SlotStartUtc)
            {
                _tracker.ApplyEarly(audio.SlotStartUtc, Unblocked(heard));
                _earlyDecodedSlot = audio.SlotStartUtc;
            }
        }
        Publish();
    }

    private void OnCutoff(SlotEvent e)
    {
        lock (_gate)
        {
            if (_recordingSlot != e.SlotStartUtc) return;
            _recordingSlot = null;
        }
        var audio = _source.Cutoff(e.SlotStartUtc, e.Mode);
        if (audio is null) return;
        lock (_gate)
        {
            DecodesStarted++;
            var full = Task.Run(() => FullDecodeAsync(audio));
            if (QuickContext(e.SlotStartUtc) is { } quick)
            {
                DecodesStarted++;
                _quickSlot = e.SlotStartUtc;
                _decodeTask = Task.WhenAll(full, Task.Run(() => QuickDecodeAsync(audio, quick)));
            }
            else if (SuperFoxWatchContext(e) is { } watch)
            {
                DecodesStarted++;
                _decodeTask = Task.WhenAll(full, Task.Run(() => SuperFoxWatchAsync(audio, watch)));
            }
            else
            {
                _decodeTask = full;
            }
        }
    }

    /// <summary>
    /// A quick extra decode whose results reach the contact engine long before the full depth-3 decode finishes (which
    /// takes 3 s or more on a busy band), so my next message is chosen on time. In a contact: only the other station's
    /// frequency, full depth and a-priori. Calling CQ: the whole band at depth 1. Otherwise none.
    /// </summary>
    private DecodeContext? QuickContext(DateTime slotStartUtc)
    {
        var myGrid = Grid.Grid4(_config.MyGrid) ?? string.Empty;
        if (_engine.InContact && _engine.DxOffsetHz is { } dx)
        {
            // A Fox answers on any of its streams, all below 1000 Hz: search the whole Fox range, not just around it.
            if (_engine.InHoundContact)
            {
                return new DecodeContext(_config.MyCall, myGrid, _engine.DxCall, _engine.DxGrid, LowHz: 100,
                    HighHz: Math.Max(TxOffsetPicker.HoundLowHz, dx + QuickSpanHz), Depth: 3, QsoProgress: _engine.QsoProgress, RxOffsetHz: dx)
                {
                    Hound = true,
                    // A SuperFox sends one wide signal in the Fox's slots, which jt9 only decodes when asked to.
                    SuperFox = _engine.DxCall is { } fox && _tracker.Find(fox)?.RunsSuperFox == true && IsFoxSlot(slotStartUtc, _config.Mode) && KeepsRunning(_config.Mode),
                };
            }
            return new DecodeContext(_config.MyCall, myGrid, _engine.DxCall, _engine.DxGrid, LowHz: Math.Max(100, dx - QuickSpanHz),
                HighHz: dx + QuickSpanHz, Depth: 3, QsoProgress: _engine.QsoProgress, RxOffsetHz: dx);
        }
        if (_engine.CallingCq) return new DecodeContext(_config.MyCall, myGrid, null, null, Depth: 1, RxOffsetHz: _txOffset);
        return null;
    }

    // A Fox, SuperFox or not, transmits in the even slots: seconds 0 and 30.
    private static bool IsFoxSlot(DateTime slotStartUtc, Mode mode) => mode == Mode.Ft8 && SlotMath.Parity(slotStartUtc, mode) == SlotParity.Even;

    // SuperFox is decoded only by a jt9 that stays running, the one that also gives the early pass.
    private bool KeepsRunning(Mode mode) => _decoder is IEarlyDecoder early && early.HasEarlyPass(mode);

    /// <summary>
    /// The SuperFox watch: with nothing else for the quick decoder to do, each Fox (even) FT8 slot is also decoded for
    /// a SuperFox signal, which the ordinary decode cannot read. That is how a SuperFox DXpedition gets into the
    /// station list, where Call works it the Hound way. Under <c>_gate</c>.
    /// </summary>
    private DecodeContext? SuperFoxWatchContext(SlotEvent e)
    {
        if (!IsFoxSlot(e.SlotStartUtc, e.Mode) || !KeepsRunning(e.Mode)) return null;
        return new DecodeContext(_config.MyCall, Grid.Grid4(_config.MyGrid) ?? string.Empty, _engine.DxCall, _engine.DxGrid, LowHz: 100,
            HighHz: 3000, Depth: 3, QsoProgress: _engine.QsoProgress, RxOffsetHz: _txOffset) { Hound = true, SuperFox = true, Quick = true };
    }

    private async Task SuperFoxWatchAsync(SlotAudio audio, DecodeContext ctx)
    {
        try
        {
            DecodeResult result;
            try
            {
                result = await _decoder.DecodeAsync(audio, ctx, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return; // the watch is an extra: the full decode still runs
            }
            if (!result.Succeeded || result.Decodes.Count == 0) return;
            lock (_gate)
            {
                if (audio.Mode != _config.Mode || HeardBeforeMove(audio.SlotStartUtc)) return;
                ApplySuperFox(audio.SlotStartUtc, audio.Mode, result);
            }
            PlanFor(SlotMath.SlotStart(_clock.UtcNow, audio.Mode), audio.Mode, late: true);
            Publish();
        }
        finally
        {
            Interlocked.Increment(ref _decodesApplied);
        }
    }

    // Under _gate: what a SuperFox pass decoded goes to the station list (marked SuperFox), Raw decodes and the engine.
    private void ApplySuperFox(DateTime slot, Mode mode, DecodeResult result)
    {
        var heard = result.Decodes.Select(HeardMessage.From).ToList();
        if (heard.Count == 0) return;
        _tracker.ApplySuperFox(slot, Unblocked(heard));
        AddRaw(slot, heard);
        FeedEngine(slot, mode, heard, _clock.UtcNow);
        foreach (var h in heard)
        {
            if (SuperFoxSignature.Parse(h.Decode.Text) is { Checkable: true } sig) CheckSignature(sig, slot);
        }
    }

    /// <summary>
    /// Checks a SuperFox signature online (WSJT-X's service), or null to leave signatures unchecked. Set by the host;
    /// returns <see cref="FoxCheck.None"/> when the check is off or the service does not answer.
    /// </summary>
    public Func<SuperFoxSignature, DateTime, Task<FoxCheck>>? VerifyFox { get; set; }

    /// <summary>A Fox whose signature checked out (or failed) is checked again after this long; each slot's code differs.</summary>
    public static readonly TimeSpan FoxRecheck = TimeSpan.FromMinutes(10);

    // Under _gate: when each Fox's signature was last sent for checking, so one check is in flight at a time per Fox.
    private readonly Dictionary<string, DateTime> _foxChecked = new(StringComparer.Ordinal);

    // Under _gate. Display only: the result changes the Fox's tag and tooltip, never who is called or what is sent.
    private void CheckSignature(SuperFoxSignature sig, DateTime slot)
    {
        if (VerifyFox is not { } verify) return;
        var known = _tracker.Find(sig.FoxCall)?.FoxCheck ?? FoxCheck.None;
        if (_foxChecked.TryGetValue(sig.FoxCall, out var last) && (known == FoxCheck.None ? slot - last < TimeSpan.FromMinutes(1) : slot - last < FoxRecheck)) return;
        _foxChecked[sig.FoxCall] = slot;
        _ = Task.Run(async () =>
        {
            FoxCheck check;
            try
            {
                check = await verify(sig, slot).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return;
            }
            if (check == FoxCheck.None) return;
            lock (_gate) _tracker.SetFoxCheck(sig.FoxCall, check);
            Publish();
        });
    }

    private async Task QuickDecodeAsync(SlotAudio audio, DecodeContext ctx)
    {
        try
        {
            await ApplyQuickDecodeAsync(audio, ctx).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Increment(ref _decodesApplied);
        }
    }

    private async Task ApplyQuickDecodeAsync(SlotAudio audio, DecodeContext ctx)
    {
        DecodeResult result;
        try
        {
            result = await _decoder.DecodeAsync(audio, ctx with { Quick = true }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = new DecodeResult([], TimeSpan.Zero, DecodeStatus.Failed, ex.Message);
        }
        lock (_gate)
        {
            if (_quickSlot == audio.SlotStartUtc) _quickSlot = null;
            if (audio.Mode != _config.Mode || HeardBeforeMove(audio.SlotStartUtc)) return;
            if (ctx.SuperFox) ApplySuperFox(audio.SlotStartUtc, audio.Mode, result);
            else FeedEngine(audio.SlotStartUtc, audio.Mode, result.Decodes.Select(HeardMessage.From).ToList(), _clock.UtcNow);
        }
        PlanFor(SlotMath.SlotStart(_clock.UtcNow, audio.Mode), audio.Mode, late: true);
        Publish();
    }

    /// <summary>
    /// Passes a slot's decodes to the contact engine, each message once: the quick and the full decode of a slot both
    /// find the other station's message, and a second copy would read as the other station repeating itself.
    /// </summary>
    private void FeedEngine(DateTime slot, Mode mode, List<HeardMessage> heard, DateTime now)
    {
        // Decodes belonging to an earlier slot never trigger a transmission.
        if (slot + ModeInfo.SlotLength(mode) < SlotMath.SlotStart(now, mode)) return;
        if (!_fedToEngine.TryGetValue(slot, out var fed)) _fedToEngine[slot] = fed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var old in _fedToEngine.Keys.Where(k => k < slot - TimeSpan.FromMinutes(1)).ToList()) _fedToEngine.Remove(old);
        var fresh = Unblocked(heard).Where(h => h.Decode.LowConfidence || !fed.Contains(h.Decode.Text)).ToList();
        foreach (var h in fresh.Where(h => !h.Decode.LowConfidence)) fed.Add(h.Decode.Text);
        _engine.OnDecodes(slot, mode, fresh, now);
    }

    /// <summary>
    /// Under _gate. The slot as the station list and the contact engine see it: without messages sent by a call on the
    /// block list for this band and mode, so a blocked call is never listed, answered or auto-called. Raw decodes, the
    /// journal and other programs still get every decode. The station being worked is kept, so blocking it does not cut
    /// a contact off halfway.
    /// </summary>
    private List<HeardMessage> Unblocked(List<HeardMessage> heard)
    {
        var block = _config.Blocked;
        if (block.IsEmpty) return heard;
        var dx = _engine.DxCall;
        return heard.Where(h => h.Message.SenderCall is not { } sender || Callsign.EqualsCall(sender, dx)
            || !block.IsBlocked(sender, _config.Band, _config.Mode)).ToList();
    }

    // Under _gate: drops stations and waiting callers that are now blocked, so a call blocked from its row goes at once.
    private void DropBlocked()
    {
        var block = _config.Blocked;
        if (block.IsEmpty) return;
        var dx = _engine.DxCall;
        bool Blocked(string call) => !Callsign.EqualsCall(call, dx) && block.IsBlocked(call, _config.Band, _config.Mode);
        _tracker.RemoveWhere(Blocked);
        _engine.RemoveWaiting(Blocked);
        _callWhenFree.RemoveAll(Blocked);
    }

    private DecodeContext FullContext()
    {
        lock (_gate)
        {
            return new DecodeContext(_config.MyCall, Grid.Grid4(_config.MyGrid) ?? string.Empty, _engine.DxCall, _engine.DxGrid,
                QsoProgress: _engine.QsoProgress, RxOffsetHz: _engine.DxOffsetHz ?? _txOffset)
            {
                Hound = _engine.InHoundContact, // jt9 decodes as a Hound (WSJT-X special operation 7) while I work a Fox
            };
        }
    }

    private async Task FullDecodeAsync(SlotAudio audio)
    {
        try
        {
            await DecodeAsync(audio, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Increment(ref _decodesApplied);
        }
    }

    /// <summary>Decodes one slot and applies it. Public so tests and simulation can drive slots directly.</summary>
    public async Task DecodeAsync(SlotAudio audio, CancellationToken ct)
    {
        var ctx = FullContext();
        DecodeResult result;
        try
        {
            result = await _decoder.DecodeAsync(audio, ctx, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = new DecodeResult([], TimeSpan.Zero, DecodeStatus.Failed, ex.Message);
        }
        if (result.Status != DecodeStatus.Cancelled)
            Listeners.Raise(FullDecodeFinished, audio.Mode, result.Decodes.Count, result.Succeeded ? result.Elapsed : (TimeSpan?)null, nameof(FullDecodeFinished));
        if (ApplyDecodes(audio.SlotStartUtc, audio.Mode, result)) Listeners.Raise(SlotAudioDecoded, audio, result.Decodes.Count, nameof(SlotAudioDecoded));
    }

    /// <summary>A dial move of more than this re-tunes the receiver: a slot recorded across it is not used (evaluation B7).</summary>
    public const long RetuneHz = 3_000;

    // When the receiver last moved to another band, or by more than RetuneHz. Under _gate. A slot that started before
    // it holds audio from the old frequency (all or part of it), so its decodes are not filed under the new band,
    // given to the contact engine, or uploaded to PSK Reporter at the new frequency.
    private DateTime _rxMovedUtc = DateTime.MinValue;

    // Under _gate.
    private bool HeardBeforeMove(DateTime slot) => slot < _rxMovedUtc;

    // Returns false when the slot was not used (another mode, or recorded across a band change).
    private bool ApplyDecodes(DateTime slot, Mode mode, DecodeResult result)
    {
        lock (_gate)
        {
            if (_quickSlot == slot) _quickSlot = null;
            _services[ServiceNames.Decoder] = result.Succeeded
                ? new ServiceStatus(ServiceHealth.Ok, $"{result.Decodes.Count} decodes in {result.Elapsed.TotalSeconds:0.0} s", _clock.UtcNow)
                : new ServiceStatus(ServiceHealth.Degraded, result.Message, _clock.UtcNow);
            if (mode != _config.Mode || HeardBeforeMove(slot)) return false;
            var now = _clock.UtcNow;
            var heard = result.Decodes.Select(HeardMessage.From).ToList();
            AddRaw(slot, heard);
            _quiet.Slot(slot, result.Decodes.Count);

            _tracker.KeepFor = _config.Ranking.KeepCqCallers;
            var shown = Unblocked(heard);
            _tracker.ApplySlot(slot, shown);
            _pileups.ApplySlot(slot, shown);
            FeedEngine(slot, mode, heard, now);
            CallWhenFreeNow(now);
            AutoCallNow(now);

            _slotCounts.Add((slot, result.Decodes.Count));
            _slotCounts.RemoveAll(x => now - x.Slot > TimeSpan.FromHours(1));
            var modeKey = LogModeKey.Of(_config.Mode);
            var needed = _tracker.Stations.Where(st => st.LastHeardUtc == slot)
                .Count(st => _logIndex.Need(st.Call, st.EntityKey, st.Grid, _config.Band, modeKey, _config.Ranking.TierOrder, _config.Ranking.ConfirmedOnly,
                    _config.Ranking.CallWorkedSince(now)).Tag != NeedTag.Worked);
            _activity.Add(new SlotActivity(slot, result.Decodes.Count, needed));
            _activity.RemoveAll(x => now - x.SlotStartUtc > TimeSpan.FromHours(1));
            _lastDecodedSlot = slot;
            _lastDecodeTime = result.Elapsed;
            _medianDt = ClockEstimate.MedianDt(result.Decodes.Select(d => d.Dt)) ?? _medianDt;

            var parity = SlotMath.Parity(slot, mode);
            _recentOffsets.Add((slot, parity, result.Decodes.Select(d => d.OffsetHz).ToList()));
            if (_recentOffsets.Count > 8) _recentOffsets.RemoveAt(0);
            UpdateTxOffset(mode);

            _hearsMe.Prune(now);
        }
        Listeners.Raise(SlotDecoded, slot, mode, result.Decodes, nameof(SlotDecoded));
        // Decodes that arrive after the next slot has begun may still change (or start) its transmission
        // while its audio has not started, up to the late-start limit.
        PlanFor(SlotMath.SlotStart(_clock.UtcNow, mode), mode, late: true);
        Publish();
        return true;
    }

    /// <summary>
    /// Applies what <see cref="KeyboardSession"/> read since its last call: text from stations it has named, and finished
    /// lines for Raw decodes. Keyboard stations are aged at the same time. <paramref name="unnamed"/> are the offsets of
    /// signals with text but no callsign yet. <paramref name="partials"/> are the lines still arriving on each channel,
    /// and <paramref name="reading"/> the signal the operator clicked, both shown as they are read. Ignored unless the
    /// session is in that mode.
    /// </summary>
    public void ApplyText(Mode mode, IReadOnlyList<TextHeard> heard, IReadOnlyList<KeyboardLine> lines, DateTime utc, IReadOnlyList<int>? unnamed = null,
        IReadOnlyList<PartialLine>? partials = null, KeyboardReading? reading = null)
    {
        lock (_gate)
        {
            if (mode != _config.Mode) return;
            if (unnamed is not null) _unnamedSignals = unnamed;
            _partials = partials ?? [];
            _reading = reading;
            foreach (var h in heard.Where(h => !_config.Blocked.IsBlocked(h.Call, _config.Band, _config.Mode))) _tracker.ApplyText(h);
            _tracker.AgeText(utc);
            KeyboardActivity(utc);
            foreach (var l in lines)
            {
                ApplyKeyboardLine(l);
                var decode = new Decode(l.Utc, l.Snr, 0, l.OffsetHz, l.Text, LowConfidence: false);
                _raw.Add(new RawDecodeLine(decode, MessageParser.Parse(l.Text), l.Sender is null ? null : _countries.Lookup(l.Sender)?.Entity.Name,
                    l.To is not null && Callsign.EqualsCall(l.To, _config.MyCall), Mode: mode,
                    TextCq: OverReader.Read(l.Text.ToUpperInvariant() + " ").Cq));
            }
            TrimRaw();
        }
        Publish();
        if (heard.Count > 0) Listeners.Raise(KeyboardHeard, mode, heard, nameof(KeyboardHeard));
    }

    // Raw decode lines, each message of a slot once: the early pass shows its decodes before the full decode lists them again.
    private void AddRaw(DateTime slot, List<HeardMessage> heard)
    {
        if (_rawShown.Slot != slot) _rawShown = (slot, new HashSet<string>(StringComparer.Ordinal));
        foreach (var h in heard)
        {
            if (!_rawShown.Texts.Add(h.Decode.Text)) continue;
            var sender = h.Message.SenderCall;
            _raw.Add(new RawDecodeLine(h.Decode, h.Message, sender is null ? null : _countries.Lookup(sender)?.Entity.Name,
                h.Message.IsAddressedTo(_config.MyCall), Mode: _config.Mode));
        }
        TrimRaw();
    }

    // Keeps the newest MaxRaw lines of the current mode. Other modes' lines stay, so their history is there on switching back.
    private void TrimRaw()
    {
        var mode = _config.Mode;
        var excess = _raw.Count(r => r.Mode == mode) - MaxRaw;
        if (excess > 0) _raw.RemoveAll(r => r.Mode == mode && excess-- > 0);
    }

    private void UpdateTxOffset(Mode mode)
    {
        if (_engine.InHoundContact) return; // the offset chosen when calling the Fox holds for the contact
        if (_config.FixedTxOffsetHz is { } fixedHz)
        {
            _txOffset = fixedHz;
            _txOffsetClear = true;
            return;
        }
        if (_engine.InContact) return; // never change during a contact
        var myParity = _engine.CallingCq ? _engine.CqParity : _config.CqParity;
        var slots = _recentOffsets.Where(x => x.Parity == myParity).Reverse().Take(4).Select(x => (IReadOnlyList<int>)x.Offsets).ToList();
        var c = TxOffsetPicker.Choose(slots, mode, _txOffset);
        _txOffset = c.OffsetHz;
        _txOffsetClear = c.Clear;
    }

    // ---------------------------------------------------------------- transmit planning

    private void PlanFor(DateTime slot, Mode mode, bool late, bool command = false, bool afterHalt = false)
    {
        TxPlan? plan;
        TxGuardInput guard;
        int offset;
        PreparedTx? pending;
        bool held;
        TxHold? hold = null;
        var stopTune = false;
        long haltEpoch;
        var txStart = slot + TimeSpan.FromMilliseconds(ModeInfo.TxStartMilliseconds(mode));
        var pttDue = txStart - _config.PttLead;
        lock (_gate)
        {
            // Read with the decision: a Halt after it, before the transmission is installed, refuses it.
            haltEpoch = _tx.HaltEpoch;
            var now = _clock.UtcNow;
            // An operator command (calling a station, CQ) may still start in the current slot well after its Tx start,
            // leaving out the part already past; anything automatic only within the late-start limit.
            if (late && now > txStart + (command ? _config.CommandStartLimitFor(mode) : _config.LateStartLimit)) return;
            // Already on the air with this slot's message. A message cut off to switch stations does not count: the
            // transmitter was halted, so nothing of it is still going out.
            if (_tx.AudioStarted(slot) && !(afterHalt && _tx.CurrentMessage is null)) return;
            pending = _tx.Pending is { } p && p.Plan.SlotStartUtc == slot ? p : null;
            held = pending is not null && _tx.Held;
            plan = _engine.PlanTransmission(slot, mode, now);
            if (plan is null)
            {
                if (_engine.StopReason is { } why) _fault = why;
                if (pending is not null) _tx.CancelPending();
                return;
            }
            stopTune = _tx.CurrentMessage == TuneMessage;
            if (pending is not null && pending.Plan.Message == plan.Message && pending.OffsetHz == (plan.TxOffsetHz ?? _txOffset))
            {
                // The decodes did not change the message: send it now instead of waiting out the hold.
                if (held && _tx.Release() && now > pttDue) _tx.BeginLate(pending, _config.PttLead);
                return;
            }
            // The quick decode of the previous slot (the other station's) has not finished and may change this message:
            // hold the transmission until it is applied, up to the late-start limit (audio by Tx start + limit). The
            // full decode is not waited for: it takes longer than the limit on a busy band.
            if (!late && _quickSlot == slot - ModeInfo.SlotLength(mode) && (_engine.InContact || _engine.CallingCq))
                hold = new TxHold(txStart + _config.LateStartLimit - _config.PttLead, _config.PttLead);
            offset = plan.TxOffsetHz ?? _txOffset;
            guard = new TxGuardInput(_config.Band, _dialHz, ClockEstimate.Offset(_sntpOffset, _medianDt), _config.ClockBlockSeconds,
                _services[ServiceNames.Radio].Health == ServiceHealth.Down ? _services[ServiceNames.Radio].Message : null, true);
        }
        // A Tune tone still on the air gives way to the message the operator just asked for.
        if (stopTune) _ = _tx.HaltForNextAsync(ref haltEpoch);

        var prepared = _tx.Prepare(plan, mode, offset, guard, out var refusal, hold, haltEpoch);
        if (prepared is null && refusal is null) return; // halted since the decision above: the Halt says why
        if (prepared is null)
        {
            lock (_gate)
            {
                _fault = refusal;
                StopAutoCall(null); // the refusal says why; nothing more is called on its own
                _engine.Abandon(_clock.UtcNow);
            }
            Publish();
            return;
        }
        lock (_gate)
        {
            _fault = null;
            // Nothing is recorded or decoded in a slot we transmit in.
            if (_recordingSlot == slot)
            {
                _recordingSlot = null;
                _source.CancelSlot();
            }
        }
        // Its marks have passed: nothing was keyed for it yet (no earlier message, or the earlier one was held).
        if ((pending is null || held) && _clock.UtcNow > pttDue)
        {
            // Up to the late-start limit the whole message goes out, shifted later; beyond it (a command only) it keeps
            // its place in the slot and the part already past is left out.
            var align = command && _clock.UtcNow + _config.PttLead > txStart + _config.LateStartLimit ? txStart : (DateTime?)null;
            _tx.BeginLate(prepared, _config.PttLead, align);
        }
    }

    private void OnTxStarted(PreparedTx tx, DateTime startedUtc)
    {
        lock (_gate)
        {
            _engine.OnTransmitted(tx.Plan, startedUtc);
            NoteTxStarted(tx.Mode);
            _quiet.Transmitted(tx.Plan.SlotStartUtc);
            _raw.Add(new RawDecodeLine(new Decode(tx.Plan.SlotStartUtc, 0, 0, tx.OffsetHz, tx.Plan.Message, false), MessageParser.Parse(tx.Plan.Message),
                null, false, Transmitted: true, Mode: tx.Mode));
            if (_engine.View is { Outcome: not ContactOutcome.InProgress }) _finishedShownAt = tx.Plan.SlotStartUtc;
        }
        // On the slot thread, which also releases PTT: the journal, the other listeners and the screen wait their turn.
        Defer(() =>
        {
            Listeners.Raise(Transmitting, tx, startedUtc, nameof(Transmitting));
            Publish();
        });
    }

    private void OnTxFault(string message)
    {
        // A radio or audio fault has already released PTT; the beacon does not start again by itself.
        StopBeacon($"Beacon stopped: {message}");
        lock (_gate)
        {
            _fault = message;
            StopAutoCall(null);
            // A contact with both reports exchanged is kept, as the first Esc keeps it: nothing more is sent, but the
            // other station's RR73 or 73 still logs it, and Ctrl+R carries on once the radio is back. Earlier than
            // that there is nothing worth keeping.
            if (_engine.View is { Outcome: ContactOutcome.InProgress, ReportSent: not null, ReportReceived: not null } kept)
            {
                _engine.Hold(_clock.UtcNow);
                _fault = $"{message} The contact with {kept.DxCall} is kept: its RR73 still logs it, and Ctrl+R sends again.";
            }
            else
            {
                _engine.Abandon(_clock.UtcNow);
            }
        }
        Publish();
    }

    private void OnLogged(ContactLogEntry entry)
    {
        long freq;
        lock (_gate) freq = _dialHz + _txOffset;
        Record(entry, freq, null, null);
    }

    // Writes a logged contact, with QRZ data and the need it met. Keyboard modes give the name and QTH read from the
    // conversation; FT8 takes them from QRZ.
    private void Record(ContactLogEntry entry, long frequencyHz, string? name, string? qth)
    {
        LogContext ctx;
        string place;
        lock (_gate)
        {
            var s = _tracker.Find(entry.Call);
            var lk = _lookups.GetValueOrDefault(Callsign.Normalize(entry.Call));
            // A caller can skip the grid exchange. Persist the same known grid that we index.
            entry = entry with { Grid = entry.Grid ?? s?.Grid ?? lk?.Grid };
            var entity = s?.Entity ?? _countries.Lookup(entry.Call);
            // The same rule as the station list: a station that counts as new again (Settings) is logged as a new call.
            var need = _logIndex.Need(entry.Call, entity?.Entity.Key, entry.Grid, _config.Band, LogModeKey.Of(_config.Mode),
                _config.Ranking.TierOrder, _config.Ranking.ConfirmedOnly, _config.Ranking.CallWorkedSince(entry.TimeOnUtc));
            ctx = new LogContext(_config.Band, _config.Mode, frequencyHz, _config.MyCall, _config.MyGrid, _config.PowerWatts, need,
                entity?.Entity.Key, entity?.Entity.Name, name ?? lk?.Name, lk?.State, entity?.Continent, qth ?? lk?.City,
                entry.ExchangeSent is null ? null : ContestNow);
            AddContestQso(entry, frequencyHz);
            if (entry.TimeOffUtc - _lastContactUtc > TimeSpan.FromHours(2)) _tonight.Clear();
            _lastContactUtc = entry.TimeOffUtc;
            _tonight.Add((_config.MyCall, new TonightContact(entry.Call, _config.Band, entry.TimeOffUtc, need.Tag, LogModeKey.Of(_config.Mode))));
            _logIndex.Add(new LogContact(entry.Call, _config.Band, LogModeKey.Of(_config.Mode), entry.Grid, entity?.Entity.Key, lk?.State,
                false, entry.TimeOnUtc));
            if (ModeInfo.IsSlotted(_config.Mode)) _finishedShownAt ??= SlotMath.SlotStart(_clock.UtcNow, _config.Mode);
            place = StationText.Place(entity, lk?.State);
        }
        // The database write (and the uploads it queues) can be slow or blocked, and this can be the slot thread at the
        // start of my RR73: it runs deferred, in order, and the Logged notice follows it.
        var logged = _clock.UtcNow;
        Defer(() =>
        {
            QsoRecord? row = null;
            string? failed = null;
            try
            {
                row = _log?.Write(entry, ctx);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A contact that did not reach the log must never pass unnoticed.
                failed = $"The contact with {entry.Call} could not be written to the log ({ex.Message}). Write it down, then check the disk and restart Costas.";
                Serilog.Log.Error(ex, "Log write failed");
            }
            lock (_gate)
            {
                // Kept until a later contact is written: the next transmission must not wipe it off the bottom bar.
                _logFault = failed;
                _lastLogged = new LoggedContact((_lastLogged?.Id ?? 0) + 1, entry.Call, ctx.Need.Tag, place, ctx.Band,
                    ctx.Mode, entry.ReportSent, entry.ReportReceived, logged, row?.Id, row?.TxPwr);
            }
            Publish();
        });
    }

    // ---------------------------------------------------------------- commands

    /// <summary>Operator input (key or click), for the Tx watchdog.</summary>
    public void Activity()
    {
        lock (_gate)
        {
            _engine.OperatorActivity(_clock.UtcNow);
            NotePresenceLocked();
        }
    }

    /// <summary>
    /// Calls a station. A contact in progress is replaced without being ended first; operator clicks use
    /// <see cref="CallStationAsync"/>, which ends it properly.
    /// </summary>
    public bool CallStation(string call) => CallStation(call, afterHalt: false);

    /// <summary>
    /// Calls a station from an operator click (PR #150, owner sign-off 2026-11-14). In FT8 and FT4, a contact in progress with
    /// another station is ended first: one already logged ends as logged, otherwise it is abandoned as the Abandon button
    /// does (nothing logged), and a message to it already on the air is cut off. The call then goes out in this slot if
    /// it is my slot for the new station and the click start limit has not passed, else in my next slot of that parity.
    /// False, with the contact left alone, when the station is not in the station list. PSK and RTTY are unchanged.
    /// </summary>
    public async Task<bool> CallStationAsync(string call)
    {
        if (RefuseWspr()) return false;
        if (ModeInfo.IsKeyboard(Config.Mode)) return CallStation(call);
        bool switching;
        lock (_gate)
        {
            if (!CanCall(call)) return false;
            switching = _engine.InContact && !Callsign.EqualsCall(_engine.DxCall!, call);
            if (switching)
            {
                var now = _clock.UtcNow;
                if (_engine.View is { Logged: true }) _engine.LogNow(now);
                else _engine.Abandon(now);
            }
        }
        if (!switching) return CallStation(call);
        await _tx.HaltAsync().ConfigureAwait(false);
        return CallStation(call, afterHalt: true);
    }

    // A station that can be called now: one waiting for me, or one in the station list heard in a known slot.
    private bool CanCall(string call) =>
        _engine.Waiting.Any(w => Callsign.EqualsCall(w.Call, call)) || _tracker.Find(call)?.Parity is not null;

    // afterHalt: my transmission in this slot was just cut off for this call, so the slot may be used again.
    private bool CallStation(string call, bool afterHalt)
    {
        if (RefuseWspr()) return false;
        if (ModeInfo.IsKeyboard(Config.Mode)) return CallKeyboardStation(call);
        lock (_gate)
        {
            var now = _clock.UtcNow;
            var refused = ContestRefusal();
            if (refused is not null) _fault = refused;
            else if (_engine.Waiting.Any(w => Callsign.EqualsCall(w.Call, call)))
            {
                _engine.AnswerCaller(call, now);
            }
            else
            {
                var s = _tracker.Find(call);
                if (s?.Parity is not { } parity) return false;
                _callWhenFree.RemoveAll(c => Callsign.EqualsCall(c, s.Call));
                // A station heard working someone else (reports or grids exchanged, not signing off) will not hear me:
                // the contact ends at once and says so rather than calling into its contact.
                var busyWith = s is { State: StationState.InContact, Partner: { } p } && !Callsign.EqualsCall(p, _config.MyCall) ? p : null;
                // A Fox (Fox/Hound DXpedition) is worked as a Hound: my calls at 1000 Hz or above, where it listens.
                if (s.RunsFox) HoundCallOffset(SlotMath.Opposite(parity));
                _engine.CallStation(s.Call, s.Grid, s.LastSnr, parity, s.OffsetHz, now, busyWith, fox: s.RunsFox);
            }
            if (refused is null) _fault = null;
        }
        AfterCommand(afterHalt);
        return true;
    }

    /// <summary>
    /// Marks or unmarks a Watching station to be called once its current contact is over ("call when free", owner
    /// request 2026-10-26). Marking is an operator action; the call itself goes out in my next slot after the station
    /// is heard signing off or calling CQ, and only while I am not in a contact.
    /// </summary>
    public void SetCallWhenFree(string call, bool on)
    {
        lock (_gate)
        {
            var now = _clock.UtcNow;
            _engine.OperatorActivity(now);
            call = Callsign.Normalize(call);
            _callWhenFree.RemoveAll(c => Callsign.EqualsCall(c, call));
            if (on && _tracker.Find(call) is not null) _callWhenFree.Add(call);
            CallWhenFreeNow(now); // a station already signing off is called at once
        }
        AfterCommand();
    }

    // Under _gate. Starts a contact with the first marked station whose contact is over, unless I am in one. Marks
    // lapse with the station (no longer heard) and with the Tx watchdog, so nothing starts after the operator left.
    private void CallWhenFreeNow(DateTime now)
    {
        _callWhenFree.RemoveAll(c => _tracker.Find(c) is null);
        if (_callWhenFree.Count == 0 || _engine.InContact) return;
        if (_engine.WatchdogExpired(now))
        {
            _callWhenFree.Clear();
            return;
        }
        var input = RankInputAt(_tracker.Stations.ToList(), now);
        var s = CallWhenFree.Next(_callWhenFree, _tracker.Find, st => Ranker.NotCallableReason(st, input));
        if (s?.Parity is not { } parity) return;
        _callWhenFree.Remove(s.Call);
        if (s.RunsFox) HoundCallOffset(SlotMath.Opposite(parity));
        _engine.CallStation(s.Call, s.Grid, s.LastSnr, parity, s.OffsetHz, now, fox: s.RunsFox, byOperator: false);
        _fault = null;
    }

    private RankInput RankInputAt(List<Station> stations, DateTime now, ContestScore? score = null) =>
        new(stations, _logIndex, _hearsMe.Available ? _hearsMe : null, _config.Ranking, _myEntity, _config.Band, LogModeKey.Of(_config.Mode), now,
            _countries, Lotw: _lotwUsers, Parks: _parks, Contest: ContestRankingAt(score ?? ScoreNow()));

    // Moves my offset to 1000 Hz or above for calling a Fox: the fixed offset if it is that high, else a clear spot there.
    // Under _gate. The offset then holds until the Hound contact ends.
    private void HoundCallOffset(SlotParity myParity)
    {
        if (_config.FixedTxOffsetHz is { } f && f >= TxOffsetPicker.HoundLowHz)
        {
            _txOffset = f;
            return;
        }
        var slots = _recentOffsets.Where(x => x.Parity == myParity).Reverse().Take(4).Select(x => (IReadOnlyList<int>)x.Offsets).ToList();
        var c = TxOffsetPicker.Choose(slots, _config.Mode, _txOffset, TxOffsetPicker.HoundLowHz);
        _txOffset = c.OffsetHz;
        _txOffsetClear = c.Clear;
    }

    /// <summary>Starts or stops calling CQ.</summary>
    public void ToggleCq()
    {
        if (RefuseWspr()) return;
        if (ModeInfo.IsKeyboard(Config.Mode))
        {
            ToggleKeyboardCq();
            return;
        }
        lock (_gate)
        {
            if (_engine.CallingCq) _engine.StopCq(_clock.UtcNow);
            else if (ContestRefusal() is { } why)
            {
                _fault = why;
            }
            else
            {
                StopAutoCall(null); // calling CQ and calling down the list do not mix
                _engine.CallCq(_config.CqParity, _clock.UtcNow);
                if (_engine.View is null) _finishedShownAt = null;
                _fault = null;
            }
        }
        AfterCommand();
    }

    /// <summary>Stops calling CQ; does nothing when CQ is not on, so a tap that arrives late never starts it.</summary>
    public void StopCq()
    {
        if (ModeInfo.IsWspr(Config.Mode)) return;
        if (ModeInfo.IsKeyboard(Config.Mode))
        {
            StopKeyboardCq();
            return;
        }
        lock (_gate)
        {
            if (!_engine.CallingCq) return;
            _engine.StopCq(_clock.UtcNow);
        }
        AfterCommand();
    }

    /// <summary>Answers a waiting caller now.</summary>
    public void AnswerCaller(string call)
    {
        if (RefuseKeyboardTransmit()) return;
        lock (_gate)
        {
            if (ContestRefusal() is { } why) _fault = why;
            else _engine.AnswerCaller(call, _clock.UtcNow);
        }
        AfterCommand();
    }

    /// <summary>Answers a waiting caller when the current contact ends.</summary>
    public void AnswerAfterThisContact(string call)
    {
        if (RefuseWspr()) return;
        lock (_gate) _engine.AnswerAfterThisContact(call, _clock.UtcNow);
        Publish();
    }

    /// <summary>Takes a caller off Calling you without answering it; nothing is sent.</summary>
    public void DismissCaller(string call)
    {
        lock (_gate) _engine.DismissCaller(call, _clock.UtcNow);
        Publish();
    }

    /// <summary>Resend the current step.</summary>
    public void Resend()
    {
        if (RefuseKeyboardTransmit()) return;
        lock (_gate) _engine.Resend(_clock.UtcNow);
        AfterCommand();
    }

    /// <summary>Log the contact now.</summary>
    public void LogNow()
    {
        lock (_gate)
        {
            if (ModeInfo.IsSlotted(_config.Mode)) _engine.LogNow(_clock.UtcNow);
            else if (ModeInfo.IsKeyboard(_config.Mode)) _kbd.LogNow(_clock.UtcNow);
        }
        Publish();
    }

    /// <summary>Jump to one of my upcoming steps.</summary>
    public void JumpTo(int step)
    {
        if (RefuseKeyboardTransmit()) return;
        lock (_gate) _engine.JumpTo(step, _clock.UtcNow);
        _tx.CancelPending();
        AfterCommand();
    }

    /// <summary>Abandon the contact: stop transmitting, log nothing.</summary>
    public async Task AbandonAsync()
    {
        lock (_gate)
        {
            _engine.Abandon(_clock.UtcNow);
            _kbd.Abandon();
            _blockedMacro = null;
            StopAutoCall(null);
        }
        _keys.Clear();
        await _tx.HaltAsync().ConfigureAwait(false);
        _keys.EndIfNotOnAir();
        Publish();
    }

    /// <summary>Halt Tx: drop PTT now and stop sequencing.</summary>
    public Task HaltAsync() => HaltAsync(null);

    /// <summary>Drop PTT now and send nothing more, but keep the contact so the DX's sign-off is still logged.</summary>
    public async Task HoldAsync()
    {
        lock (_gate)
        {
            _engine.Hold(_clock.UtcNow);
            StopAutoCall(null); // the first Esc stops the run too; the held contact can still log
            _rigTuningUntil = null;
        }
        await _tx.HaltAsync().ConfigureAwait(false);
        Publish();
    }

    /// <summary>Halt Tx with a reason for the bottom bar (for a stop the operator did not ask for).</summary>
    public async Task HaltAsync(string? reason)
    {
        StopBeacon("Beacon stopped: Halt Tx.");
        lock (_gate)
        {
            _engine.Halt(_clock.UtcNow);
            _kbd.StopCq();
            _callWhenFree.Clear(); // Halt Tx means nothing new starts on its own
            StopAutoCall(null);
            _rigTuningUntil = null;
            if (reason is not null) _fault = reason;
        }
        _keys.Clear();
        await _tx.HaltAsync().ConfigureAwait(false);
        _keys.EndIfNotOnAir();
        Publish();
    }

    /// <summary>
    /// Caps the Tx watchdog (minutes) while a remote device has control, or removes the cap with null. The operator's
    /// setting is kept and applies again once the cap is removed.
    /// </summary>
    public void SetWatchdogCap(int? minutes)
    {
        lock (_gate)
        {
            if (_watchdogCap == minutes) return;
            _watchdogCap = minutes;
            _engine.Configure(_config.MyCall, _config.MyGrid, CappedContact());
        }
    }

    /// <summary>Message text of a Tune tone while it is on the air.</summary>
    public const string TuneMessage = "Tune";

    /// <summary>
    /// Tune, from an operator's click (owner request 2026-10-12): starts the radio's own antenna tuner when it has one
    /// and accepts the command, otherwise a steady tone at the Tx offset for up to <paramref name="seconds"/>, with PTT
    /// on now. Refused while CQ, a contact or another transmission is under way, and by the same radio, audio and band
    /// guards as any transmission. Returns null once the tuner or tone is going, otherwise why not.
    /// </summary>
    public async Task<string?> TuneAsync(double seconds)
    {
        TxGuardInput guard;
        int offset;
        lock (_gate)
        {
            if (_engine.CallingCq || _engine.InContact || _kbd.InContact || _keys.Active || _tx.Transmitting
                || _rigTuningUntil > _clock.UtcNow || _beaconOn)
                return "Tune is only available while nothing else is being sent.";
            offset = _txOffset;
            _lastTxWasBeacon = false; // a Tune tone (full drive, no attenuation) is no measure of the beacon's power
            // PSK and RTTY have no slots, so the clock check does not apply to them (docs/09-keyboard-modes.md section 9).
            guard = new TxGuardInput(_config.Band, _dialHz, KeyboardMode ? null : ClockEstimate.Offset(_sntpOffset, _medianDt), _config.ClockBlockSeconds,
                _services[ServiceNames.Radio].Health == ServiceHealth.Down ? _services[ServiceNames.Radio].Message : null, true);
        }
        if (await _tx.StartRigTunerAsync(offset, guard).ConfigureAwait(false))
        {
            lock (_gate)
            {
                _rigTuningUntil = _clock.UtcNow + TimeSpan.FromSeconds(seconds);
                _fault = null;
            }
            Publish();
            return null;
        }
        var why = await _tx.TuneAsync(offset, seconds, guard).ConfigureAwait(false);
        lock (_gate) _fault = why is null ? null : "No tune tone was sent. " + why;
        Publish();
        return why;
    }

    /// <summary>True when something is (or is about to be) transmitted: CQ running, a contact in progress, or on the air.</summary>
    public bool WantsTransmit
    {
        get
        {
            lock (_gate) return _engine.CallingCq || _engine.InContact || _tx.Transmitting;
        }
    }

    private ContactSettings CappedContact() => _watchdogCap is { } cap && cap < _config.Contact.WatchdogMinutes
        ? _config.Contact with { WatchdogMinutes = cap }
        : _config.Contact;

    /// <summary>Sets a fixed transmit offset, or automatic with null.</summary>
    public void SetTxOffset(int? hz)
    {
        lock (_gate)
        {
            _config = _config with { FixedTxOffsetHz = hz };
            if (hz is { } v && (!_engine.InHoundContact || v >= TxOffsetPicker.HoundLowHz)) _txOffset = v;
            else UpdateTxOffset(_config.Mode);
        }
        Publish();
    }

    /// <summary>
    /// Changes band (and dial frequency): clears the station list, which belongs to the old band. The dial is
    /// <paramref name="dialHz"/> when the radio is already there (it was tuned by hand), else the band's FT8/FT4 frequency.
    /// </summary>
    public void SetBand(string band, Mode mode, long? dialHz = null)
    {
        bool hopping;
        lock (_gate)
        {
            var oldMode = _config.Mode;
            hopping = _hopping;
            _config = _config with { Band = band, Mode = mode };
            _dialHz = dialHz ?? _frequencies.Find(band, mode)?.DialHz ?? _dialHz;
            _rxMovedUtc = _hopping ? _hopMovedUtc : _clock.UtcNow; // a hop between slots keeps the slot just recorded
            _quiet.Reset(_rxMovedUtc);
            _tracker = new StationTracker(_config.MyCall, _config.MyGrid, _countries, mode);
            _callWhenFree.Clear();
            StopAutoCall(null);
            _pileups = new PileupTracker(mode);
            // The slot being recorded, and any decode still running, hold old-band audio: they are not applied
            // (_rxMovedUtc, set above).
            _recordingSlot = null;
            foreach (var (call, e) in _lookups) _tracker.SetLookup(call, e.Grid, e.State, e.City);
            _engine.Abandon(_clock.UtcNow);
            _engine.StopCq(_clock.UtcNow);
            _kbd.Abandon();
            _conversation.Clear();
            _blockedMacro = null;
            // A refusal or fault from the old band or mode no longer applies.
            _fault = null;
            _hearsMe = new HearsMe(band, _hearsMe.Available, ModeInfo.Name(mode));
            // The new band's closing line needs 30 minutes followed from now; the advice is rebuilt at the next publish.
            _bandFollowedSince = BandOpenings.IsFollowed(_bandFeed, string.Empty, string.Empty) ? _clock.UtcNow : null;
            _adviceUtc = default;
            // Reports of nearby stations cover every band (for the band menu); only a mode change makes them irrelevant.
            if (mode != oldMode)
            {
                _neighbours.Clear();
                _samples.Clear();
                _samplesDirty = true;
                _openingsUtc = default;
                _adviceUtc = default;
            }
            _recentOffsets.Clear();
            _slotCounts.Clear();
            _activity.Clear();
            _kbdActivityFrom = default;
            _unnamedSignals = [];
            _partials = [];
            _reading = null;
            _txMeters = null; // SWR belongs to the antenna on the old band
            _beaconMeasured = null; // and the output power to the old band too
            _rigTuningUntil = null;
            _txMetersLive = null;
        }
        // Nothing on the air follows the radio to another band or mode: an FT8 message, a Tune tone or a PSK or RTTY
        // over is stopped, and anything prepared for the old band is dropped.
        // A band or mode change by hand ends the beacon (the screen asks first); hopping (W6) does not come through here.
        if (!hopping) StopBeacon("Beacon stopped: the band or mode changed.");
        _keys.Clear();
        _tx.CancelPending();
        if (_keys.Active || _tx.Transmitting) _ = _tx.HaltAsync();
        _keys.EndIfNotOnAir();
        Listeners.Raise(BandChanged, nameof(BandChanged));
        Publish();
    }

    /// <summary>Records the receive filter width the radio reported with its mode, for the waterfall.</summary>
    public void SetPassband(int? hz)
    {
        lock (_gate)
        {
            if (_passbandHz == hz) return;
            _passbandHz = hz;
        }
        Publish();
    }

    /// <summary>Records the dial frequency read from the radio.</summary>
    public void SetDial(long hz)
    {
        string? outside = null;
        var moved = false;
        lock (_gate)
        {
            // The dial moved while something is on the air: check it still fits inside the band.
            if (hz != _dialHz) outside = _tx.OnAirOutsideBand(_config.Band, hz);
            // A hop between slots tunes the radio itself: the dial arriving at the new band is not a move to stop for.
            if (Math.Abs(hz - _dialHz) > RetuneHz && !_hopping)
            {
                moved = true;
                _rxMovedUtc = _clock.UtcNow;
                _quiet.Reset(_rxMovedUtc);
            }
            _dialHz = hz;
        }
        if (outside is not null) _ = HaltAsync($"Transmission stopped: the dial moved. {outside}");
        // The beacon was checked at the old dial: a dial moved by more than a retune is the operator's to start again.
        if (moved) StopBeacon("Beacon stopped: the dial moved.");
        Publish();
    }

    /// <summary>Applies new settings (call, grid, ranking, contact).</summary>
    public void Reconfigure(SessionConfig config)
    {
        lock (_gate)
        {
            var stationChanged = config.MyCall != _config.MyCall || config.MyGrid != _config.MyGrid;
            // Band and mode change only through SetBand, which clears the old band's stations. The saved band is
            // written just before SetBand runs: taken from here, it published the new band with the old band's list.
            _config = config with { Band = _config.Band, Mode = _config.Mode };
            _engine.Configure(config.MyCall, config.MyGrid, CappedContact());
            ReloadContestLog();
            _kbd.Configure(config.MyCall);
            DropBlocked();
            if (stationChanged)
            {
                _receptionHistory.Clear();
                _neighbours.Clear();
                _samples.Clear();
                _samplesDirty = true;
                _openingsUtc = default;
                _adviceUtc = default;
                _tracker.SetMyStation(config.MyCall, config.MyGrid);
                _myEntity = _countries.Lookup(config.MyCall);
            }
        }
        Publish();
    }

    /// <summary>Sets who uploads to LoTW (for ranking when only confirmed contacts count).</summary>
    public void SetLotwUsers(LotwUsers users)
    {
        lock (_gate) _lotwUsers = users;
        Publish();
    }

    /// <summary>Sets the POTA spots and worked parks (an activator at a new park ranks higher).</summary>
    public void SetParks(Core.Pota.PotaParks parks)
    {
        lock (_gate) _parks = parks;
        Publish();
    }

    /// <summary>Swaps in a rebuilt log index (after sync or import).</summary>
    public void SetLogIndex(LogIndex index)
    {
        lock (_gate) _logIndex = index;
        Publish();
    }

    /// <summary>Sets the receive-audio warning for the status line (null clears it).</summary>
    public void SetReceiveLevelWarning(string? text)
    {
        lock (_gate)
        {
            if (_receiveLevelWarning == text) return;
            _receiveLevelWarning = text;
        }
        Publish();
    }

    /// <summary>
    /// Records the mode the radio reports, as Hamlib names it, or null for a radio that reports none (audio only with
    /// VOX). Read by the "why is it quiet" line only.
    /// </summary>
    public void SetRigMode(string? mode)
    {
        lock (_gate)
        {
            if (string.Equals(_rigMode, mode, StringComparison.Ordinal)) return;
            _rigMode = mode;
        }
        Publish();
    }

    /// <summary>
    /// Records the settled receive level (<see cref="InputLevelTrend"/>), or null when it is not measured. Publishes only
    /// when the state changes; the level in dBFS is picked up by the next snapshot.
    /// </summary>
    public void SetInputLevel(InputLevelState? state, double? rmsDbfs)
    {
        lock (_gate)
        {
            _inputLevelDbfs = rmsDbfs;
            if (_inputLevel == state) return;
            _inputLevel = state;
        }
        Publish();
    }

    /// <summary>
    /// Whether a radio (or audio only with VOX) is set up, or simulation is on. Without one the "why is it quiet" line is
    /// never shown: nothing real is being received (rule 2).
    /// </summary>
    public void SetRadioSetUp(bool setUp)
    {
        lock (_gate)
        {
            if (_radioSetUp == setUp) return;
            _radioSetUp = setUp;
        }
        Publish();
    }

    /// <summary>Sets a service status.</summary>
    public void SetService(string name, ServiceStatus status)
    {
        bool changed;
        lock (_gate)
        {
            changed = !_services.TryGetValue(name, out var was) || was.Health != status.Health;
            _services[name] = status;
        }
        Publish();
        if (changed) Listeners.Raise(ServiceHealthChanged, name, status.Health, nameof(ServiceHealthChanged));
    }

    /// <summary>Raised after <see cref="SetService"/> changes a service's health (for the usage statistics).</summary>
    public event Action<string, ServiceHealth>? ServiceHealthChanged;

    /// <summary>
    /// Raised after each full FT8/FT4 decode with the mode, the number of decodes and how long it took, or a null time
    /// when it failed (for the usage statistics).
    /// </summary>
    public event Action<Mode, int, TimeSpan?>? FullDecodeFinished;

    /// <summary>
    /// Clears the fault line when it is about <paramref name="cause"/> (a device that has come back). Any other fault stays.
    /// </summary>
    public void ClearFault(string cause)
    {
        lock (_gate)
        {
            if (_fault is null || !_fault.Contains(cause, StringComparison.Ordinal)) return;
            _fault = null;
        }
        Publish();
    }

    /// <summary>Records the transmit meters from the latest transmission, which replace the live reading.</summary>
    public void SetTxMeters(TxMeterResult result)
    {
        lock (_gate)
        {
            _txMeters = result;
            _txMetersLive = null;
            NoteTxMeasured(result);
        }
        Publish();
    }

    /// <summary>Records one live reading of the transmit meters, while a transmission or tone is on the air.</summary>
    public void SetTxMetersLive(TxMeterReading reading)
    {
        lock (_gate) _txMetersLive = reading;
        Publish();
    }

    /// <summary>
    /// Records the SNTP clock offset of the clock in use. <paramref name="stepped"/> says the clock was just corrected, so
    /// the median DT of earlier decodes no longer applies.
    /// </summary>
    public void SetClockOffset(double? seconds, bool stepped = false)
    {
        lock (_gate)
        {
            _sntpOffset = seconds;
            if (stepped) _medianDt = null;
        }
        Publish();
    }

    /// <summary>
    /// Whether a source of reports of my signal (<see cref="ServiceNames.Psk"/> or <see cref="ServiceNames.Rbn"/>) is
    /// working. Reports count as available while either one is.
    /// </summary>
    public void SetReportsAvailable(bool available, string source = ServiceNames.Psk)
    {
        lock (_gate)
        {
            if (available) _reportSources.Add(source);
            else _reportSources.Remove(source);
            _hearsMe.Available = _reportSources.Count > 0;
        }
        Publish();
    }

    /// <summary>Adds a reception report of my signal.</summary>
    public void AddReport(ReceptionReport r)
    {
        lock (_gate)
        {
            _hearsMe.Add(r);
            _receptionHistory.Add(r, _clock.UtcNow);
        }
        Publish();
    }

    /// <summary>Sets which bands the reports of stations near me are being followed on.</summary>
    public void SetBandActivityFeed(BandActivityFeed feed)
    {
        lock (_gate)
        {
            if (_bandFeed == feed) return;
            // The band I am on is followed all the time on every band, or alone after a fall-back.
            var wasFollowed = BandOpenings.IsFollowed(_bandFeed, string.Empty, string.Empty);
            var followed = BandOpenings.IsFollowed(feed, string.Empty, string.Empty);
            if (!followed) _bandFollowedSince = null;
            else if (!wasFollowed) _bandFollowedSince = _clock.UtcNow;
            _bandFeed = feed;
            _adviceUtc = default;
        }
        Publish();
    }

    /// <summary>
    /// Adds a report of another station, kept only when it is near me in this mode (on any band: the band menu shows
    /// them all). Shown at the next publish (they can arrive several a second, so they do not publish on their own).
    /// </summary>
    public void AddNeighbourReport(NeighbourReport r)
    {
        lock (_gate)
        {
            if (r.Mode != ModeInfo.Name(_config.Mode) || Callsign.EqualsCall(r.SenderCall, _config.MyCall)) return;
            if (Grid.ToLatLon(_config.MyGrid) is not { } me || !NeighbourComparison.IsNeighbour(me, r.SenderGrid)) return;
            _neighbours.Add(r);
            _openingsDirty = true;
            var since = _clock.UtcNow - NeighbourComparison.Window;
            if (_neighbours.Count > MaxNeighbourReports || _neighbours[0].TimeUtc < since) _neighbours.RemoveAll(x => x.TimeUtc < since);
            if (_neighbours.Count > MaxNeighbourReports) _neighbours.RemoveRange(0, _neighbours.Count - MaxNeighbourReports);
        }
    }

    /// <summary>
    /// Adds what arrived while one band was sampled, for the band menu's estimate on bands too busy to follow all the time.
    /// Samples of another mode are dropped; samples older than the band menu's window are pruned.
    /// </summary>
    public void AddBandSample(BandSample sample)
    {
        lock (_gate)
        {
            if (sample.Mode != ModeInfo.Name(_config.Mode)) return;
            _samples.Add(sample);
            var since = _clock.UtcNow - BandOpenings.Window;
            _samples.RemoveAll(x => x.EndUtc < since);
            _samplesDirty = true;
        }
        Publish();
    }

    // The band menu's estimates for sampled bands; rebuilt when a sample arrives, or once a slot so old samples age out.
    // Under _gate.
    private IReadOnlyDictionary<string, BandOpening> SampledOpenings(DateTime now)
    {
        if (!_samplesDirty && now - _openingsUtc < (ModeInfo.IsSlotted(_config.Mode) ? ModeInfo.SlotLength(_config.Mode) : TimeSpan.FromSeconds(15)))
            return _sampledOpenings;
        _samplesDirty = false;
        _sampledOpenings = BandOpenings.BuildSampled(_samples, _config.MyCall, _config.MyGrid, ModeInfo.Name(_config.Mode), _countries, _logIndex, now);
        return _sampledOpenings;
    }

    // The band advice line (docs/04-domain-logic.md, section 14a), from the band menu's numbers, my own reports and the last
    // 30 minutes of nearby reports. Rebuilt at most once a slot, or at once after a band, mode, grid or feed change. Under _gate.
    private IReadOnlyList<BandAdvice> Advice(IReadOnlyDictionary<string, BandOpening> followed, IReadOnlyDictionary<string, BandOpening> sampled,
                                             DateTime now)
    {
        if (now - _adviceUtc < (ModeInfo.IsSlotted(_config.Mode) ? ModeInfo.SlotLength(_config.Mode) : TimeSpan.FromSeconds(15))) return _advice;
        _adviceUtc = now;
        var shown = BandOpenings.Shown(followed, sampled, _bandFeed, _config.Band);
        _advice = BandAdvisor.Advise(new BandAdviceInput(shown, _neighbours, _hearsMe.Reports, _config.Band, ModeInfo.Name(_config.Mode), _config.MyCall,
            _config.MyGrid, _myEntity?.Continent, _bandFollowedSince, now), _countries);
        return _advice;
    }

    // The band menu's activity. It looks up the country of every receiver, so while reports stream in it is rebuilt at
    // most once a slot (sooner when it is empty). Under _gate.
    private IReadOnlyDictionary<string, BandOpening> Openings(DateTime now)
    {
        var stale = now - _openingsUtc >= (ModeInfo.IsSlotted(_config.Mode) ? ModeInfo.SlotLength(_config.Mode) : TimeSpan.FromSeconds(15));
        if (!stale && !(_openingsDirty && _openings.Count == 0)) return _openings;
        _openingsUtc = now;
        _openingsDirty = false;
        _openings = BandOpenings.Build(_neighbours, _config.MyCall, _config.MyGrid, ModeInfo.Name(_config.Mode), _countries, _logIndex, now);
        return _openings;
    }

    /// <summary>Adds QRZ lookup results (fresh or from the cache) and publishes once.</summary>
    public void SetLookups(IEnumerable<CallsignCacheEntry> entries)
    {
        lock (_gate)
        {
            foreach (var e in entries)
            {
                var call = Callsign.Normalize(e.Call);
                _lookups[call] = e;
                _tracker.SetLookup(call, e.Grid, e.State, e.City);
            }
        }
        Publish();
    }

    /// <summary>QRZ name for a call, if looked up.</summary>
    public string? NameOf(string call) => LookupOf(call)?.Name;

    /// <summary>QRZ data for a call, if looked up.</summary>
    public CallsignCacheEntry? LookupOf(string call)
    {
        lock (_gate) return _lookups.GetValueOrDefault(Callsign.Normalize(call));
    }

    /// <summary>True when QRZ data for the call is already held (so the cache need not be read again).</summary>
    public bool HasLookup(string call)
    {
        lock (_gate) return _lookups.ContainsKey(Callsign.Normalize(call));
    }

    // Commands with no meaning in a keyboard mode, where the operator sends with the macro keys, say so and do nothing.
    private bool RefuseKeyboardTransmit()
    {
        lock (_gate)
        {
            if (ModeInfo.IsWspr(_config.Mode)) _fault = WsprRefusal;
            else if (ModeInfo.IsSlotted(_config.Mode)) return false;
            else
                _fault = $"In {ModeInfo.Name(_config.Mode)}, send with the macro keys (F1 to F5) or type and press Enter.";
        }
        Publish();
        return true;
    }

    // afterHalt: the transmission in this slot was cut off for this command, which may then use the slot itself.
    private void AfterCommand(bool afterHalt = false)
    {
        // A command may start a transmission in the current slot if its start is still within the late limit.
        var mode = Config.Mode;
        if (!ModeInfo.IsSlotted(mode))
        {
            Publish();
            return;
        }
        PlanFor(SlotMath.SlotStart(_clock.UtcNow, mode), mode, late: true, command: true, afterHalt);
        Publish();
    }

    // ---------------------------------------------------------------- snapshots

    // Under _gate. The dial only counts as read from the radio when the radio reports its mode too: a VOX setup has no
    // CAT, and its "dial" is only what Costas was told.
    private QuietFacts QuietFactsNow() => new()
    {
        Mode = _config.Mode,
        Band = _config.Band,
        RadioSetUp = _radioSetUp,
        EmptySlots = _quiet.EmptySlots,
        Audio = _inputLevel,
        AudioDbfs = _inputLevelDbfs,
        Radio = _services.TryGetValue(ServiceNames.Radio, out var radio) ? radio.Health : ServiceHealth.Off,
        DialHz = _rigMode is null ? null : _dialHz,
        UsualDialHz = _frequencies.Find(_config.Band, _config.Mode)?.DialHz,
        RigMode = _rigMode,
        PassbandHz = _rigMode is null ? null : _passbandHz,
        Decoder = _services.GetValueOrDefault(ServiceNames.Decoder),
        ClockOffsetSeconds = ClockEstimate.Offset(_sntpOffset, _medianDt),
        ClockLimitSeconds = _config.ClockBlockSeconds,
    };

    /// <summary>Recomputes and publishes the snapshot.</summary>
    public void Publish()
    {
        SessionSnapshot snap;
        lock (_gate)
        {
            var now = _clock.UtcNow;
            var keyboard = ModeInfo.IsKeyboard(_config.Mode);
            var stations = _tracker.Stations.ToList();
            var contestScore = ScoreNow();
            var rank = Ranker.Rank(RankInputAt(stations, now, contestScore));
            var openings = Openings(now);
            var sampledOpenings = SampledOpenings(now);
            var tonight = _tonight.Where(t => string.Equals(t.Station, _config.MyCall, StringComparison.Ordinal)).Select(t => t.Contact).ToList();
            var summary = BandSummaryCalculator.Compute(stations, _logIndex, _config.Band, LogModeKey.Of(_config.Mode), now, _slotCounts, tonight,
                _config.Ranking);
            snap = new SessionSnapshot
            {
                Contest = ContestSnapshotAt(contestScore, now),
                MyCall = _config.MyCall,
                MyGrid = _config.MyGrid,
                Band = _config.Band,
                Mode = _config.Mode,
                DialHz = _dialHz,
                PassbandHz = _passbandHz,
                Rank = rank,
                Stations = stations,
                Summary = summary,
                RawDecodes = _raw.Where(r => r.Mode == _config.Mode).ToList(),
                LastDecodedSlot = _lastDecodedSlot,
                EarlyDecodedSlot = _earlyDecodedSlot,
                LastDecodeTime = _lastDecodeTime,
                MedianDt = _medianDt,
                LogIsEmpty = _logIndex.IsEmpty,
                Tonight = tonight,
                Reports = _hearsMe.Reports.OrderByDescending(r => r.TimeUtc).ToList(),
                ReceptionHistory = _receptionHistory.Buckets(_config.Band, ModeInfo.Name(_config.Mode), now),
                Neighbours = NeighbourComparison.Compare(_hearsMe.Reports, _neighbours, _config.MyCall, _config.MyGrid, _config.Band,
                    ModeInfo.Name(_config.Mode), _countries, now),
                SampledBandOpenings = sampledOpenings,
                BandOpenings = openings,
                BandAdvice = Advice(openings, sampledOpenings, now),
                BandActivityFeed = _bandFeed,
                Services = new Dictionary<string, ServiceStatus>(_services),
                Contact = keyboard ? KeyboardContactView() : _engine.View,
                Transmitting = _tx.Transmitting,
                LastTxSlotUtc = _tx.LastStartedSlot,
                TransmittingMessage = _tx.CurrentMessage,
                CallingCq = keyboard ? KeyboardCqOnAir() : _engine.CallingCq,
                CqListening = keyboard && KeyboardCqListening(now),
                UnansweredCqs = keyboard ? 0 : _engine.UnansweredCqs,
                RigTuningUntilUtc = _rigTuningUntil is { } until && until > now ? until : null,
                TxOffsetHz = keyboard && _kbd.InContact ? _kbd.PartnerOffsetHz : _txOffset,
                TxOffsetClear = _txOffsetClear,
                TxOffsetAuto = _config.FixedTxOffsetHz is null,
                LastLogged = _lastLogged,
                Fault = _logFault ?? _fault ?? _engine.StopReason,
                ClockOffsetSeconds = ClockEstimate.Offset(_sntpOffset, _medianDt),
                ReceiveLevelWarning = _receiveLevelWarning,
                Quiet = WhyQuiet.Explain(QuietFactsNow()),
                Waiting = _engine.Waiting.ToList(),
                CallWhenFree = _callWhenFree.ToList(),
                AutoCall = _autoCall,
                TxMeters = _txMeters,
                TxMetersLive = _txMetersLive,
                Activity = _activity.ToList(),
                Pileups = _pileups.All(now),
                KeyboardTx = keyboard ? _keys.View : KeyboardTxView.Idle,
                Conversation = keyboard ? _conversation.ToList() : [],
                NextMacro = keyboard && !KeyboardCqOnAir() ? _kbd.NextMacro : null,
                Macros = _config.Macros,
                MacroPreviews = keyboard ? MacroPreviews() : new Dictionary<int, string>(),
                RadioNote = keyboard ? _radioNote : null,
                BlockedMacro = BlockedMacro(),
                Received = keyboard && _kbd.Partner is not null ? _kbd.Received : null,
                UnnamedSignals = keyboard ? _unnamedSignals : [],
                Reading = keyboard ? ShownReading() : null,
                LiveLine = keyboard ? LiveLine(now) : null,
                Wspr = WsprViewAt(now),
            };
            _snapshot = snap;
        }
        Listeners.Raise(Changed, snap, nameof(Changed));
    }
}
