// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core;
using Ft8Client.Core.Bands;
using Ft8Client.Core.Contacts;
using Ft8Client.Core.Services;
using Ft8Client.Core.Transmit;
using Ft8Client.Core.Time;
using Ft8Client.Core.Wspr;
using Ft8Client.Data.Settings;

using Ft8Client.App.Localization;

namespace Ft8Client.App.Engine;

/// <summary>Sets the radio's power for the WSPR beacon and puts it back (docs/10-wspr.md section 6.3).</summary>
public interface IBeaconPower
{
    /// <summary>
    /// Remembers the radio's power and sets <paramref name="percent"/> of its maximum. Refuses (the beacon does not start)
    /// when that is under the radio's lowest setting, or when a radio that reports its power does not confirm the setting.
    /// A radio that does not report its power gets a note instead. Never blocks the slot thread.
    /// </summary>
    Task<BeaconPowerResult> ApplyAsync(int percent);

    /// <summary>
    /// As <see cref="ApplyAsync"/>, for exactly <paramref name="watts"/> (the automatic power's plan): refused outside the
    /// radio's range or when the radio does not confirm it.
    /// </summary>
    Task<BeaconPowerResult> ApplyWattsAsync(int watts);

    /// <summary>Puts the power back as it was before <see cref="ApplyAsync"/>, once nothing is being transmitted.</summary>
    Task RestoreAsync();
}

// The WSPR beacon (docs/10-wspr.md section 6): started only by the operator, on only while the operator keeps giving input,
// planned before every slot, with every guard the other modes have.
public sealed partial class Session
{
    private bool _beaconOn;
    private readonly WsprPresence _presence = new();
    private WsprBeaconScheduler _beaconScheduler = new(new WsprTxSchedule(Random.Shared));
    private WsprMessageCycle? _cycle;
    private DateTime? _beaconPlannedSlot;
    private DateTime? _receiveOnlySlot; // set by band hopping (W6): this slot only receives
    private WsprSlotDecision? _nextDecision;
    private DateTime? _nextDecisionSlot;
    private string? _lastBeaconMessage;
    private string? _beaconPowerNote;
    private bool _beaconTransmitRefused;
    private bool _beaconPowerPending; // the radio's power is being set; no slot is planned until it is confirmed
    private bool _transmitFirst; // set by Start beacon; the first slot that can transmit does
    private bool _beaconTxPlanned; // a transmission is installed; the beacon ends when it does
    private bool _lastTxWasBeacon; // the transmission on the air, or the last one, was a beacon (not a Tune tone or FT8)
    private (double AttenuationDb, double? RadioWatts)? _beaconTxSettings; // what the last beacon transmission was sent with
    private BeaconMeasurement? _beaconMeasured; // its median power, cleared on a band change
    private WsprPowerPlan? _beaconPlan; // the automatic power's radio watts and attenuation, fixed when the beacon starts

    /// <summary>
    /// True (the default): the beacon ends after the transmission it was started for (owner decision 2026-11-26). The continuous
    /// engine (duty cycle, hopping) stays behind this switch; nothing in the app turns it off, only tests.
    /// </summary>
    public bool BeaconOneShot { get; set; } = true;
    private bool _hopping;
    private DateTime _hopMovedUtc;
    private Task _beaconTask = Task.CompletedTask;

    /// <summary>The beacon's settings for the active profile, read when it starts and before each slot.</summary>
    public Func<WsprOptions> WsprSettings { get; set; } = () => new WsprOptions();

    /// <summary>Changes band and tunes the radio for a hop (the app's band switch). Null: the beacon does not hop.</summary>
    public Func<string, Mode, Task>? HopBand { get; set; }

    /// <summary>Sets and restores the radio's power around a beacon run. Null when there is no radio power control.</summary>
    public IBeaconPower? BeaconPower { get; set; }

    /// <summary>The radio's power setting in watts if it reports it, for the estimate shown beside the reported dBm.</summary>
    public Func<double?> RadioWatts { get; set; } = () => null;

    /// <summary>The radio's lowest power setting as a Radio power percent and its watts, or null when the radio does not report its power.</summary>
    public Func<(int Percent, int Watts)?> PowerFloor { get; set; } = () => null;

    /// <summary>The radio's power range (most and least watts), or null when it does not report its power. The automatic power is planned on it.</summary>
    public Func<(int MaxWatts, int MinWatts)?> RadioPowerRange { get; set; } = () => null;

    /// <summary>Replaces the random numbers the Tx slot table draws, so a test (or a seeded run) is repeatable.</summary>
    public void SetWsprRandom(Random random)
    {
        lock (_gate) _beaconScheduler = new WsprBeaconScheduler(new WsprTxSchedule(random));
    }

    /// <summary>True while the beacon is running.</summary>
    public bool BeaconOn
    {
        get { lock (_gate) return _beaconOn; }
    }

    /// <summary>
    /// Starts the beacon (an operator action: Start beacon at the desk or on the phone). Returns null once started, or why it
    /// did not: not in WSPR mode, my callsign, locator or power cannot be sent exactly as they are, or the audio offset is
    /// outside the WSPR window. It starts nothing else: the first transmission is planned before its slot, through every guard.
    /// </summary>
    public async Task<string?> StartBeaconAsync()
    {
        var options = WsprSettings();
        string call, grid;
        lock (_gate)
        {
            if (!ModeInfo.IsWspr(_config.Mode)) return Refuse(WsprRefusal);
            if (_beaconOn) return null;
            (call, grid) = (_config.MyCall, _config.MyGrid);
        }
        if (Check(options, call, grid) is { } why) return Refuse(why);
        if (HopCheck(options) is { } hopWhy) return Refuse(hopWhy);
        // The automatic power: the radio watts and attenuation for the power the message reports, or why there are none.
        WsprPowerPlan? plan = null;
        if (!options.ManualPower)
        {
            plan = PlanPower(options, out var planWhy);
            if (plan is null) return Refuse(Loc.F("Beacon not started: {0}", planWhy));
            if (BeaconPower is null)
                return Refuse(Loc.F("Beacon not started: Costas cannot set this radio's power for {0}. Set it yourself under Advanced.", WsprPowerPlan.Label(options.ReportedDbm)));
        }
        var cycle = new WsprMessageCycle(call, grid, options.ReportedDbm, options.PreferType1);
        var now = _clock.UtcNow;
        lock (_gate)
        {
            if (_beaconOn) return null;
            _beaconOn = true;
            _cycle = cycle;
            _presence.Start(now);
            _beaconPlannedSlot = null;
            _beaconTransmitRefused = false;
            _transmitFirst = true;
            _beaconTxPlanned = false;
            _lastBeaconMessage = null;
            _beaconPowerNote = null;
            _fault = null;
            _beaconPowerPending = BeaconPower is not null;
            _beaconPlan = plan;
        }
        var power = BeaconPower;
        if (power is not null)
        {
            var set = plan is null
                ? await power.ApplyAsync(options.PowerPercent).ConfigureAwait(false)
                : await power.ApplyWattsAsync(plan.RadioWatts).ConfigureAwait(false);
            // Owner decision 2026-11-30: a power setting the radio did not confirm sends nothing. Seen on air: 4 W was
            // asked of an FT-710 (lowest 5 W), it read back nothing, and the beacon went out at the 50 W it was left at.
            // The automatic power also needs the radio to report it: its attenuation is planned on that setting.
            var refused = set.Refusal
                ?? (plan is not null && set.Note is not null
                    ? Loc.F("Beacon not started: the radio did not confirm {0} W for {1}. Set it yourself under Advanced.", plan.RadioWatts, WsprPowerPlan.Label(plan.TargetDbm))
                    : null);
            if (refused is not null)
            {
                StopBeacon(refused);
                return refused;
            }
            lock (_gate)
            {
                _beaconPowerNote = set.Note;
                _beaconPowerPending = false;
            }
        }
        // The next slot is planned now if there is time to render it; otherwise at the cut-off of the slot running. Read the
        // clock again: setting the power can take seconds.
        var at = _clock.UtcNow;
        var next = SlotMath.SlotStart(at, Mode.Wspr) + WsprTiming.SlotLength;
        if (next - at > TimeSpan.FromSeconds(2)) PlanBeaconSlot(next);
        Publish();
        return null;
    }

    // Why the beacon cannot start with these settings, or null: every message it would send is checked, so a refusal is
    // heard now and not on the air (CLAUDE.md rule 4), and the offset is never moved for the operator.
    private static string? Check(WsprOptions o, string call, string grid)
    {
        if (call.Length == 0 || grid.Length == 0) return Loc.T("Beacon not started: set your callsign and locator in Settings.");
        if (o.TxPercent is < 1 or > 100) return Loc.F("Beacon not started: Tx percent is {0}; use 1 to 100.", o.TxPercent);
        if (o.ManualPower && (o.AttenuationDb > 0 || o.AttenuationDb < WsprPower.MinAttenuationDb))
            return Loc.F("Beacon not started: attenuation is {0} dB; use 0 to {1}.", o.AttenuationDb, WsprPower.MinAttenuationDb);
        if (o.ManualPower && o.PowerPercent is < 1 or > 100) return Loc.F("Beacon not started: power is {0} %; use 1 to 100.", o.PowerPercent);
        if (!WsprPower.IsLegal(o.ReportedDbm)) return Loc.F("Beacon not started: {0} dBm cannot be sent. WSPR power is 0 to 60 dBm ending in 0, 3 or 7.", o.ReportedDbm);
        if (o.OffsetHz < WsprTiming.WindowLowHz || o.OffsetHz > WsprTiming.WindowHighHz)
            return Loc.F("Beacon not started: the audio offset {0} Hz is outside the WSPR window, {1} to {2} Hz.", o.OffsetHz, WsprTiming.WindowLowHz, WsprTiming.WindowHighHz);
        foreach (var m in new WsprMessageCycle(call, grid, o.ReportedDbm, o.PreferType1).Messages)
        {
            var r = WsprEncoder.Encode(m);
            if (!r.Ok) return Loc.F("Beacon not started: \"{0}\" cannot be sent. {1}", m.Text, r.Refusal);
        }
        return null;
    }

    // Why the hop list cannot be used, or null: a band with no WSPR frequency in the table, or a dwell outside 1 to 100 slots. Nothing is
    // dropped silently (CLAUDE.md rule 4).
    private string? HopCheck(WsprOptions o)
    {
        if (o.HopBands.Count == 0 || BeaconOneShot) return null;
        if (o.HopDwellSlots is < 1 or > 100) return Loc.F("Beacon not started: stay on a band for 1 to 100 slots, not {0}.", o.HopDwellSlots);
        var missing = o.HopBands.Select(b => b.Trim().Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant())
            .Where(b => b.Length > 0 && _frequencies.Find(b, Mode.Wspr) is null).Distinct().ToList();
        return missing.Count == 0 ? null : Loc.F("Beacon not started: the frequency table has no WSPR frequency for {0}.", string.Join(", ", missing));
    }

    private string Refuse(string why)
    {
        lock (_gate) _fault = why;
        Publish();
        return why;
    }

    /// <summary>
    /// Stops the beacon: nothing more is planned or sent, and the radio's power goes back. A transmission already on the air
    /// finishes (Halt Tx cuts it). <paramref name="reason"/> goes in the bottom bar; null for the operator's own Stop.
    /// </summary>
    public void StopBeacon(string? reason)
    {
        lock (_gate)
        {
            if (!_beaconOn) return;
            _beaconOn = false;
            _cycle = null;
            _beaconPowerPending = false;
            _presence.Clear();
            _beaconPlannedSlot = null;
            _nextDecision = null;
            _nextDecisionSlot = null;
            _receiveOnlySlot = null;
            if (reason is not null) _fault = reason;
        }
        // A transmission planned for the slot that has not started is dropped; one on the air is left to finish.
        _tx.CancelPending();
        var power = BeaconPower;
        if (power is not null) _ = power.RestoreAsync();
        Publish();
    }

    /// <summary>The phone's "I'm here": operator input for the beacon, nothing else.</summary>
    public void NoteWsprPresence()
    {
        lock (_gate)
        {
            if (_beaconOn) _presence.NoteOperatorInput(_clock.UtcNow);
        }
    }

    // Operator input counts for the beacon too (Activity above feeds the Tx watchdog the same way). Under _gate.
    private void NotePresenceLocked()
    {
        if (_beaconOn) _presence.NoteOperatorInput(_clock.UtcNow);
    }

    // The presence time: the Tx watchdog minutes, with a remote device's cap, never under one slot. Under _gate.
    private int PresenceMinutes => CappedContact().WatchdogMinutes;

    // Owner decision 2026-11-26: the beacon is one-shot (it ends after one transmission), so there is no operator-presence timeout;
    // a timeout that ran out between Start and the end of the transmission only cut the transmission off.
    // Under _gate: true when the beacon is on and the operator has been away too long.
    private bool PresenceExpiredLocked(DateTime now) => false;

    // At the start of a slot: the operator left since the slot was planned, so a pending transmission is dropped before PTT.
    private void CheckPresenceAtStart()
    {
        string? text = null;
        lock (_gate)
        {
            if (PresenceExpiredLocked(_clock.UtcNow)) text = WsprPresence.StoppedText(PresenceMinutes);
        }
        if (text is null) return;
        _tx.CancelPending();
        StopBeacon(text);
    }

    // Plans the slot that starts at slotStartUtc, on its own task so a long render or a band change never holds up the slot clock.
    private void PlanBeaconSlot(DateTime slotStartUtc)
    {
        lock (_gate)
        {
            if (!_beaconOn || _beaconPowerPending || _beaconPlannedSlot == slotStartUtc) return;
            _beaconPlannedSlot = slotStartUtc;
            DecodesStarted++;
            _beaconTask = Task.WhenAll(_beaconTask, Task.Run(() => PlanBeaconAsync(slotStartUtc)));
        }
    }

    private async Task PlanBeaconAsync(DateTime slotStartUtc)
    {
        try
        {
            string? stop = null;
            string? hopTo = null;
            lock (_gate)
            {
                if (!_beaconOn) return;
                if (PresenceExpiredLocked(_clock.UtcNow)) stop = WsprPresence.StoppedText(PresenceMinutes);
                else hopTo = HopTargetLocked(slotStartUtc, WsprSettings());
            }
            if (stop is not null)
            {
                StopBeacon(stop);
                return;
            }
            // A band change between slots: nothing is on the air now (the last transmission ended 2 s ago), and the slot that
            // follows receives only, so the antenna tuner can settle before anything is sent (owner decision 2026-11-26).
            if (hopTo is not null && !await HopAsync(hopTo, slotStartUtc).ConfigureAwait(false)) return;

            WsprMessage? message = null;
            WsprOptions options;
            TxGuardInput guard;
            lock (_gate)
            {
                if (!_beaconOn) return;
                options = WsprSettings();
                var facts = new WsprSlotFacts(true, false, _receiveOnlySlot == slotStartUtc, _beaconTransmitRefused, options.TxPercent, _transmitFirst);
                var decision = _beaconScheduler.Decide(slotStartUtc, facts);
                // Hopping to a band the guards do not allow is not a fault: the beacon receives there and says so, and carries on.
                if (decision.Transmit && HoppingLocked(options)
                    && !_frequencies.TransmitAllowed(_config.Band, Mode.Wspr, _dialHz, WsprTiming.WindowLowHz, WsprTiming.WindowHighHz - WsprTiming.WindowLowHz, out var why))
                    decision = WsprSlotDecision.Rx(Loc.F("Receive only on {0}: {1}", BandPlan.Display(_config.Band), why));
                _nextDecision = decision;
                _nextDecisionSlot = slotStartUtc;
                // Started by the operator: the first slot that can transmit does. A receive-only slot (after a hop, or a band the guards refuse) leaves it for the next.
                if (decision.Transmit) _transmitFirst = false;
                if (decision.Transmit) message = _cycle?.Next();
                guard = new TxGuardInput(_config.Band, _dialHz, ClockEstimate.Offset(_sntpOffset, null), _config.ClockBlockSeconds,
                    _services[ServiceNames.Radio].Health == ServiceHealth.Down ? _services[ServiceNames.Radio].Message : null, true);
            }
            if (message is not null) PrepareBeaconTx(slotStartUtc, message, options, guard);
            Publish();
        }
        finally
        {
            Interlocked.Increment(ref _decodesApplied);
        }
    }

    // Under _gate: the operator's hop bands that have a WSPR frequency, in order.
    private IReadOnlyList<string> HopBandsLocked(WsprOptions o) => WsprHopSchedule.Clean(o.HopBands, b => _frequencies.Find(b, Mode.Wspr) is not null);

    // Under _gate: the beacon hops (two or more usable bands). A one-shot beacon never hops: it sends once on the band the
    // operator chose, and a hop list saved for the continuous engine must not move the radio or hold the one transmission back.
    private bool HoppingLocked(WsprOptions o) => HopBand is not null && !BeaconOneShot && HopBandsLocked(o).Count >= 2;

    // Under _gate: the band the slot belongs on when it is not this one, else null.
    private string? HopTargetLocked(DateTime slotStartUtc, WsprOptions o)
    {
        if (HopBand is null || BeaconOneShot) return null;
        var want = WsprHopSchedule.BandFor(slotStartUtc, HopBandsLocked(o), o.HopCoordinated, o.HopDwellSlots);
        return want is not null && !string.Equals(want, _config.Band, StringComparison.OrdinalIgnoreCase) ? want : null;
    }

    // Changes band for the slot starting at nextSlotUtc. The slot just recorded (if its audio is already with the decoder) keeps its
    // place: the retune is not "a dial move" for it. A hop is not operator input, and no guard is skipped: the next transmission is
    // checked on the new band like any other. False when the band did not change; the beacon is then stopped.
    private async Task<bool> HopAsync(string band, DateTime nextSlotUtc)
    {
        var hop = HopBand;
        if (hop is null) return true;
        lock (_gate)
        {
            _hopping = true;
            _hopMovedUtc = _recordingSlot is null ? nextSlotUtc - WsprTiming.SlotLength : _clock.UtcNow;
            _receiveOnlySlot = nextSlotUtc;
        }
        try
        {
            await hop(band, Mode.Wspr).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StopBeacon(Loc.F("Beacon stopped: could not change band to {0}: {1}", BandPlan.Display(band), ex.Message));
            return false;
        }
        finally
        {
            lock (_gate) _hopping = false;
        }
        bool arrived;
        lock (_gate) arrived = string.Equals(_config.Band, band, StringComparison.OrdinalIgnoreCase) && ModeInfo.IsWspr(_config.Mode);
        if (arrived) return true;
        StopBeacon(Loc.F("Beacon stopped: the radio did not change band to {0}.", BandPlan.Display(band)));
        return false;
    }

    // Encodes, checks and installs one transmission. A guard that says no receives the slot instead, shows why and stops the
    // beacon: it never tries again by itself.
    private void PrepareBeaconTx(DateTime slotStartUtc, WsprMessage message, WsprOptions options, TxGuardInput guard)
    {
        var enc = WsprEncoder.Encode(message);
        if (!enc.Ok)
        {
            lock (_gate) _beaconTransmitRefused = true;
            StopBeacon(Loc.F("Beacon stopped: \"{0}\" cannot be sent. {1}", message.Text, enc.Refusal));
            return;
        }
        // The operator's attenuation, or the automatic power's, fixed when the beacon started. No plan, no transmission.
        double? attenuation;
        lock (_gate) attenuation = options.ManualPower ? options.AttenuationDb : _beaconPlan?.AttenuationDb;
        if (attenuation is not { } attenuationDb)
        {
            lock (_gate) _beaconTransmitRefused = true;
            StopBeacon(Loc.T("Beacon stopped: its power was not set."));
            return;
        }
        var plan = new TxPlan(slotStartUtc, message.Text, null, null);
        var prepared = _tx.PrepareWspr(plan, options.OffsetHz, guard,
            (rate, peak) => WsprWaveform.Render(enc.Symbols, options.OffsetHz, rate, attenuationDb, peak), out var refusal);
        if (prepared is null)
        {
            lock (_gate) _beaconTransmitRefused = true;
            StopBeacon(refusal is null ? Loc.T("Beacon stopped: transmitting was halted.") : Loc.F("Beacon stopped. {0}", refusal));
            return;
        }
        lock (_gate)
        {
            _lastBeaconMessage = message.Text;
            _beaconTxPlanned = true;
        }
    }

    // The beacon's part of the WSPR screen, under _gate.
    private WsprBeaconView BeaconViewAt(DateTime now)
    {
        var options = WsprSettings();
        var nextSlot = SlotMath.SlotStart(now, Mode.Wspr) + WsprTiming.SlotLength;
        bool? nextTx = _nextDecisionSlot == nextSlot ? _nextDecision?.Transmit : null;
        var (attenuationDb, watts, planWhy) = BeaconPowerLocked(options);
        double? estimate = watts is { } w ? WsprPower.EstimateDbm(w, attenuationDb) : null;
        // What the meter measured: live while a beacon transmission is on the air, otherwise the last beacon transmission's
        // median, but only while the power and attenuation are still the ones it was sent with. A Tune tone is not counted.
        double? measuredWatts = null;
        var fromLastTx = false;
        if (_lastTxWasBeacon && _txMetersLive?.Watts is { } live) measuredWatts = live;
        else if (_beaconMeasured is { } bm && bm.AttenuationDb == attenuationDb && bm.RadioWatts == watts)
        {
            measuredWatts = bm.Watts;
            fromLastTx = true;
        }
        // A reading at or below the meter's floor says only "at most 5 W": it is no measure of a low-power beacon, so it is
        // neither shown as dBm nor compared with the reported power. Nor is any reading while the radio is set at or under
        // the floor: the radio cannot put out more than its setting, so a 6 W reading at a 5 W setting is the meter's
        // error at the bottom of its scale, not a measurement (seen on air: 5 W − 18 dB read 6 W, − 20 dB read 5 W).
        var meterCanRead = watts is not { } set || set > TxMeterCheck.MeterFloorWatts;
        var meterBelowFloor = measuredWatts is { } lw && (lw <= TxMeterCheck.MeterFloorWatts || !meterCanRead);
        var meter = measuredWatts is { } mw && mw > TxMeterCheck.MeterFloorWatts && meterCanRead ? WsprPower.EstimateDbm(mw, 0) : (double?)null;
        // A measurement beats the estimate: the estimate assumes 0 dB attenuation gives just the set power, which an
        // overdriven radio does not.
        string? warning = null;
        if (meter is { } m && Math.Abs(m - options.ReportedDbm) > 3)
            warning = Loc.F("The radio's meter reads about {0} dBm, but the message says {1} dBm.", WsprPower.Display(m), options.ReportedDbm);
        else if (meter is null && estimate is { } e && Math.Abs(e - options.ReportedDbm) > 3)
            warning = Loc.F("The radio is set for about {0} dBm, but the message says {1} dBm.", WsprPower.Display(e), options.ReportedDbm);
        // The automatic power with no plan: the radio cannot reach the power chosen, or does not report its own.
        if (planWhy is not null) warning = char.ToUpperInvariant(planWhy[0]) + planWhy[1..];
        // Output well above what the attenuation should leave means the radio's ALC was soaking up surplus drive.
        string? overdrive = null;
        if (attenuationDb < 0 && meter is { } om && estimate is { } oe && om - oe > OverdriveMarginDb)
            overdrive = Loc.F("The attenuation isn't lowering the output as it should ({0} dBm measured, {1} dBm expected): the transmit audio is overdriving the radio. Lower Transmit level until ALC barely moves at 0 dB; then each dB of attenuation takes a dB off the output.",
                WsprPower.Display(om), WsprPower.Display(oe));
        int? suggested = options.ManualPower && meter is { } sm && WsprPower.NearestLegal(sm) is var legal && legal != options.ReportedDbm ? legal : null;
        return new WsprBeaconView(_beaconOn, nextTx, _nextDecisionSlot == nextSlot ? _nextDecision?.Reason ?? string.Empty : string.Empty,
            null,
            _beaconPowerNote, _lastBeaconMessage, options.TxPercent, options.ReportedDbm, attenuationDb,
            estimate is null ? null : WsprPower.Display(estimate.Value), meter is null ? null : WsprPower.Display(meter.Value), warning,
            watts, meterBelowFloor, fromLastTx, overdrive, suggested, PowerFloor(), !options.ManualPower);
    }

    /// <summary>How far the measured output may sit above the estimate before it counts as overdrive, in dB.</summary>
    public const double OverdriveMarginDb = 3;

    // The automatic power's plan on the radio's power range now, or null with why (lower case, to follow "Beacon not started: ").
    private WsprPowerPlan? PlanPower(WsprOptions o, out string? why)
    {
        if (RadioPowerRange() is not { } r)
        {
            why = Loc.F("the radio does not report its power, so Costas cannot set it for {0}. Set it yourself under Advanced.", WsprPowerPlan.Label(o.ReportedDbm));
            return null;
        }
        var plan = WsprPowerPlan.For(o.ReportedDbm, r.MaxWatts, r.MinWatts, out why);
        if (why is not null) why = char.ToLowerInvariant(why[0]) + why[1..];
        return plan;
    }

    // Under _gate. The attenuation and radio watts the beacon uses: the operator's with the manual power; otherwise the plan
    // fixed when the beacon started, or while it is off the plan the radio's range gives now (with why there is none).
    private (double AttenuationDb, double? RadioWatts, string? PlanWhy) BeaconPowerLocked(WsprOptions o)
    {
        if (o.ManualPower) return (o.AttenuationDb, RadioWatts(), null);
        string? why = null;
        var plan = _beaconOn && _beaconPlan is { } started ? started : PlanPower(o, out why);
        return plan is null ? (0, null, why) : (plan.AttenuationDb, plan.RadioWatts, null);
    }

    // Under _gate. Called when any transmission starts: a beacon transmission's meters count for the power line, and the
    // settings it was rendered with are kept beside them.
    private void NoteTxStarted(Mode mode)
    {
        _lastTxWasBeacon = mode == Mode.Wspr;
        if (!_lastTxWasBeacon) return;
        var (att, radio, _) = BeaconPowerLocked(WsprSettings());
        _beaconTxSettings = (att, radio);
    }

    // Under _gate. The median power of the transmission that just ended, kept when it was a beacon.
    private void NoteTxMeasured(TxMeterResult result)
    {
        if (_lastTxWasBeacon && result.Watts is { } w && _beaconTxSettings is { } s)
            _beaconMeasured = new BeaconMeasurement(w, s.AttenuationDb, s.RadioWatts);
    }

    private sealed record BeaconMeasurement(double Watts, double AttenuationDb, double? RadioWatts);
}

/// <summary>The beacon's part of the WSPR screen (docs/10-wspr.md section 8).</summary>
/// <param name="On">The beacon is running.</param>
/// <param name="NextSlotTransmits">Whether the next slot transmits, or null when it has not been decided yet.</param>
/// <param name="NextSlotNote">Why the next slot receives, when it does.</param>
/// <param name="PresenceEndsUtc">When the beacon stops if the operator gives no more input, or null when it is off.</param>
/// <param name="PowerNote">What setting the radio's power said ("Set the power on the radio; Costas cannot"), or null.</param>
/// <param name="LastMessage">The message sent last, or null.</param>
/// <param name="TxPercent">The Tx percentage.</param>
/// <param name="ReportedDbm">The power the message reports.</param>
/// <param name="AttenuationDb">The audio attenuation.</param>
/// <param name="EstimateDbm">What the radio's power and the attenuation should give, or null when the radio does not report its power.</param>
/// <param name="MeterDbm">What the radio's output meter reads, or null (also when the reading is at or below the meter's floor).</param>
/// <param name="PowerWarning">A warning when the estimate or the meter differs from the reported power by more than 3 dB, or null. Advice only.</param>
/// <param name="RadioWatts">The radio's power setting in watts, or null when the radio does not report it.</param>
/// <param name="MeterBelowFloor">True when the radio's meter reads at or below <see cref="TxMeterCheck.MeterFloorWatts"/>, which it cannot measure under.</param>
/// <param name="MeterFromLastTx">True when <paramref name="MeterDbm"/> is the last beacon transmission's reading, not a live one.</param>
/// <param name="OverdriveWarning">
/// Set when the measured output is well above what the attenuation should leave: the transmit audio is overdriving the
/// radio, so the estimate is wrong. Advice only.
/// </param>
/// <param name="MeasuredReportDbm">
/// The legal dBm value nearest the measurement, offered for the operator to pick, or null when there is no measurement or
/// the message already says it. Never applied by itself (rule 4).
/// </param>
/// <param name="PowerFloor">
/// The radio's lowest power setting as the least Radio power percent that reaches it, with its watts (5 % and 5 W on a
/// 100 W FT-710), or null when the radio does not report its power.
/// </param>
/// <param name="AutoPower">
/// True when Costas sets the radio power and attenuation from the reported power (the default); then
/// <paramref name="RadioWatts"/> and <paramref name="AttenuationDb"/> are its plan, and a measurement is never offered as
/// the reported power.
/// </param>
public sealed record WsprBeaconView(bool On, bool? NextSlotTransmits, string NextSlotNote, DateTime? PresenceEndsUtc, string? PowerNote,
    string? LastMessage, int TxPercent, int ReportedDbm, double AttenuationDb, double? EstimateDbm, double? MeterDbm, string? PowerWarning,
    double? RadioWatts = null, bool MeterBelowFloor = false, bool MeterFromLastTx = false, string? OverdriveWarning = null,
    int? MeasuredReportDbm = null, (int Percent, int Watts)? PowerFloor = null, bool AutoPower = false)
{
    /// <summary>What the radio's power and the attenuation should give, in watts, or null when the radio does not report its power.</summary>
    public double? EstimateWatts => RadioWatts is { } w ? WsprPower.EstimateWatts(w, AttenuationDb) : null;

    /// <summary>A beacon that is off, with the settings shown.</summary>
    public static WsprBeaconView Off { get; } = new(false, null, string.Empty, null, null, null, 20, WsprOptions.DefaultReportedDbm, 0, null, null, null);
}
