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
using Ft8Client.App.Engine;
using Ft8Client.Core;
using Ft8Client.Core.Bands;
using Ft8Client.Core.Ranking;
using Ft8Client.Core.Services;
using Ft8Client.Core.Transmit;
using Ft8Client.Core.Wspr;
using Ft8Client.Data.Settings;

using Ft8Client.App.Localization;

namespace Ft8Client.App.ViewModels;

/// <summary>What the WSPR screen asks of the session and the settings.</summary>
public interface IWsprCommands
{
    /// <summary>Starts the beacon; returns null once started, else why not.</summary>
    Task<string?> StartBeaconAsync();

    /// <summary>Stops the beacon (a transmission on the air finishes).</summary>
    void StopBeacon();

    /// <summary>"I'm here": operator input for the presence rule.</summary>
    void ImHere();

    /// <summary>The active profile's WSPR settings.</summary>
    WsprOptions Options { get; }

    /// <summary>Changes and saves the active profile's WSPR settings.</summary>
    void UpdateOptions(Action<WsprOptions> change);

    /// <summary>Changes band and mode after the operator agreed to stop the beacon.</summary>
    void LeaveWspr(string band, Mode mode);
}

/// <summary>One heard signal as the WSPR list shows it.</summary>
/// <param name="Time">Slot time, UTC, "14:02".</param>
/// <param name="Band">The band it was heard on, from the dial it was recorded at ("40 m"), or blank outside the band plan.</param>
/// <param name="Call">Callsign (<c>&lt;...&gt;</c> for a hash that did not resolve).</param>
/// <param name="Grid">Locator, or blank.</param>
/// <param name="Snr">SNR in dB.</param>
/// <param name="Drift">Drift in Hz per minute.</param>
/// <param name="Distance">Distance from my locator in the operator's unit, or blank.</param>
/// <param name="Power">The power the sender reported, "37 dBm".</param>
/// <param name="Frequency">Audio frequency above the dial in hertz.</param>
public sealed record WsprSpotRowViewModel(string Time, string Band, string Call, string Grid, string Snr, string Drift, string Distance, string Power, string Frequency);

/// <summary>
/// The WSPR screen (docs/10-wspr.md section 8), shown in place of Operate in WSPR mode: Start or Stop beacon, the countdown to
/// the next slot and whether it transmits, how long the operator has before the beacon stops, the power line and its warning,
/// the beacon's settings, WSPRnet's state and the signals heard.
/// </summary>
public sealed partial class WsprViewModel : ObservableObject
{
    private readonly IWsprCommands _commands;
    private readonly Func<DateTime> _now;
    private WsprView? _view;
    private bool _loading;
    private (int Count, DateTime? First, string? Call, DistanceUnit Units) _rowsKey;
    private (string Band, Mode Mode)? _leaveTo;

    /// <summary>Creates the view model.</summary>
    public WsprViewModel(IWsprCommands commands, Func<DateTime> now)
    {
        _commands = commands;
        _now = now;
    }

    /// <summary>The legal powers for the picker, as "500 mW (27 dBm)".</summary>
    public IReadOnlyList<WsprPowerChoice> PowerChoices => WsprPowerChoice.All;

    /// <summary>The signals heard, newest first.</summary>
    public ObservableCollection<WsprSpotRowViewModel> Spots { get; } = [];

    /// <summary>The screen is showing (WSPR mode, on the Operate tab).</summary>
    [ObservableProperty]
    public partial bool Visible { get; set; }

    /// <summary>Distance units for the list.</summary>
    public DistanceUnit Units { get; set; } = DistanceUnit.Miles;

    /// <summary>The beacon is running.</summary>
    [ObservableProperty]
    public partial bool BeaconOn { get; set; }

    /// <summary>"Start beacon" or "Stop beacon".</summary>
    [ObservableProperty]
    public partial string StartStopText { get; set; } = Loc.T("Start beacon");

    /// <summary>The radio is transmitting now.</summary>
    [ObservableProperty]
    public partial bool OnAir { get; set; }

    /// <summary>"Transmitting W7LIT DN40 37", "Beacon off. Receiving.", "Next slot transmits", and so on.</summary>
    [ObservableProperty]
    public partial string Status { get; set; } = Loc.T("Beacon off. Receiving.");

    /// <summary>"Next slot 14:06 UTC in 1:23".</summary>
    [ObservableProperty]
    public partial string Countdown { get; set; } = string.Empty;

    /// <summary>"Stops in 4:12 unless you press a key or tap I'm here", or blank when the beacon is off.</summary>
    [ObservableProperty]
    public partial string Presence { get; set; } = string.Empty;

    /// <summary>The slot as a fraction of its 2 minutes, for the progress bar.</summary>
    [ObservableProperty]
    public partial double SlotProgress { get; set; }

    /// <summary>Why the beacon did not start, or the radio-power note; blank when there is nothing to say.</summary>
    [ObservableProperty]
    public partial string Notice { get; set; } = string.Empty;

    /// <summary>"Reports 37 dBm (5 W). Radio set for about 37.0 dBm."</summary>
    [ObservableProperty]
    public partial string PowerLine { get; set; } = string.Empty;

    /// <summary>The 3 dB warning and the overdrive warning, or blank. Advice only: the reported power is never changed.</summary>
    [ObservableProperty]
    public partial string PowerWarning { get; set; } = string.Empty;

    /// <summary>The legal dBm value nearest the last measurement, when it differs from the message's; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMeasuredReport), nameof(MeasuredReportText))]
    public partial int? MeasuredReportDbm { get; set; }

    /// <summary>The "Report the measured power" button shows: there is a measurement to use and the beacon is off.</summary>
    public bool HasMeasuredReport => MeasuredReportDbm is not null && !BeaconOn;

    /// <summary>"Report 37 dBm (measured)".</summary>
    public string MeasuredReportText => MeasuredReportDbm is { } v ? Loc.F("Report {0} dBm (measured)", v) : string.Empty;

    /// <summary>
    /// Sets the reported power to the legal value nearest what the meter measured. Only on the operator's click: Costas
    /// never changes the message by itself (rule 4).
    /// </summary>
    [RelayCommand]
    private void UseMeasuredPower()
    {
        if (BeaconOn || MeasuredReportDbm is not { } v) return;
        ReportedDbm = v;
    }

    /// <summary>One line on what the decoder is doing.</summary>
    [ObservableProperty]
    public partial string DecoderState { get; set; } = string.Empty;

    /// <summary>The WSPRnet upload state.</summary>
    [ObservableProperty]
    public partial string UploadStatus { get; set; } = Loc.T("WSPRnet off");

    /// <summary>A question waiting for an answer: stop the beacon and change band or mode?</summary>
    [ObservableProperty]
    public partial string LeaveQuestion { get; set; } = string.Empty;

    /// <summary>The power the message reports, in dBm.</summary>
    [ObservableProperty]
    public partial int ReportedDbm { get; set; } = WsprOptions.DefaultReportedDbm;

    /// <summary>The picker's entry for <see cref="ReportedDbm"/>.</summary>
    [ObservableProperty]
    public partial WsprPowerChoice? SelectedPower { get; set; } = WsprPowerChoice.All.First(c => c.Dbm == WsprOptions.DefaultReportedDbm);

    /// <summary>
    /// False (the default): Costas sets the radio power and attenuation for <see cref="ReportedDbm"/>. True: the operator sets
    /// them under Advanced.
    /// </summary>
    [ObservableProperty]
    public partial bool ManualPower { get; set; }

    /// <summary>"Power", or "Reported power" when the operator sets the radio power and attenuation.</summary>
    public string PowerLabel => ManualPower ? Loc.T("Reported power") : Loc.T("Power");

    /// <summary>Audio attenuation in dB (0 to -30).</summary>
    [ObservableProperty]
    public partial decimal AttenuationDb { get; set; }

    /// <summary>Radio power while the beacon runs, percent of its maximum.</summary>
    [ObservableProperty]
    public partial decimal PowerPercent { get; set; } = 5;

    /// <summary>The least Radio power percent that reaches the radio's lowest setting; 1 when the radio does not say.</summary>
    [ObservableProperty]
    public partial decimal MinPowerPercent { get; set; } = 1;

    /// <summary>"Lowest on this radio: 5% (5 W). Go lower with attenuation.", or empty when the radio does not report its power.</summary>
    [ObservableProperty]
    public partial string PowerFloorText { get; set; } = string.Empty;

    /// <summary>Audio offset in hertz (1400 to 1600): the centre of the four tones.</summary>
    [ObservableProperty]
    public partial decimal OffsetHz { get; set; } = 1500;

    /// <summary>Keep to type 1 messages with a 6-character locator.</summary>
    [ObservableProperty]
    public partial bool PreferType1 { get; set; }

    /// <summary>Report the signals heard to WSPRnet.</summary>
    [ObservableProperty]
    public partial bool UploadEnabled { get; set; }

    /// <summary>Bands to hop between, as typed: "20m, 40m, 30m". Empty: stay on this band.</summary>
    [ObservableProperty]
    public partial string HopBandsText { get; set; } = string.Empty;

    /// <summary>Slots to stay on a band before hopping (the first one only receives).</summary>
    [ObservableProperty]
    public partial decimal HopDwellSlots { get; set; } = 5;

    /// <summary>Follow WSJT-X's coordinated schedule for the bands in the list.</summary>
    [ObservableProperty]
    public partial bool HopCoordinated { get; set; }

    /// <summary>The settings can be edited (not while the beacon runs).</summary>
    public bool CanEditSettings => !BeaconOn;

    partial void OnBeaconOnChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEditSettings));
        OnPropertyChanged(nameof(HasMeasuredReport));
    }

    partial void OnReportedDbmChanged(int value)
    {
        if (SelectedPower?.Dbm != value) SelectedPower = WsprPowerChoice.All.FirstOrDefault(c => c.Dbm == value);
        Save(o => o.ReportedDbm = value);
    }

    partial void OnSelectedPowerChanged(WsprPowerChoice? value)
    {
        if (value is not null && value.Dbm != ReportedDbm) ReportedDbm = value.Dbm;
    }

    partial void OnManualPowerChanged(bool value)
    {
        OnPropertyChanged(nameof(PowerLabel));
        Save(o => o.ManualPower = value);
    }

    partial void OnAttenuationDbChanged(decimal value) => Save(o => o.AttenuationDb = (int)Math.Clamp(value, WsprPower.MinAttenuationDb, 0));

    partial void OnPowerPercentChanged(decimal value) => Save(o => o.PowerPercent = (int)Math.Clamp(value, 1, 100));

    partial void OnOffsetHzChanged(decimal value) => Save(o => o.OffsetHz = (int)value);

    partial void OnPreferType1Changed(bool value) => Save(o => o.PreferType1 = value);

    partial void OnUploadEnabledChanged(bool value) => Save(o => o.UploadEnabled = value);

    partial void OnHopBandsTextChanged(string value) => Save(o => o.HopBands = [.. value.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]);

    partial void OnHopDwellSlotsChanged(decimal value) => Save(o => o.HopDwellSlots = (int)Math.Clamp(value, 1, 100));

    partial void OnHopCoordinatedChanged(bool value) => Save(o => o.HopCoordinated = value);

    private void Save(Action<WsprOptions> change)
    {
        if (!_loading) _commands.UpdateOptions(change);
    }

    /// <summary>Starts or stops the beacon: an operator action, never anything else.</summary>
    [RelayCommand]
    private async Task StartStopAsync()
    {
        if (BeaconOn)
        {
            _commands.StopBeacon();
            return;
        }
        Notice = string.Empty;
        var why = await _commands.StartBeaconAsync().ConfigureAwait(true);
        if (why is not null) Notice = why;
    }

    /// <summary>"I'm here": tells the beacon the operator is present.</summary>
    [RelayCommand]
    private void ImHere() => _commands.ImHere();

    /// <summary>Asks whether to stop the beacon and move to <paramref name="band"/> and <paramref name="mode"/>.</summary>
    public void AskLeave(string band, Mode mode)
    {
        _leaveTo = (band, mode);
        LeaveQuestion = ModeInfo.IsWspr(mode) ? Loc.F("Stop the beacon and change band to {0}?", band) : Loc.F("Stop the beacon and switch to {0}?", ModeInfo.Name(mode));
    }

    /// <summary>Yes: stop the beacon and make the change.</summary>
    [RelayCommand]
    private void ConfirmLeave()
    {
        if (_leaveTo is not { } to) return;
        _leaveTo = null;
        LeaveQuestion = string.Empty;
        _commands.LeaveWspr(to.Band, to.Mode);
    }

    /// <summary>No: keep the beacon and stay.</summary>
    [RelayCommand]
    private void KeepBeacon()
    {
        _leaveTo = null;
        LeaveQuestion = string.Empty;
    }

    /// <summary>Applies a snapshot. UI thread.</summary>
    public void Apply(SessionSnapshot s)
    {
        _view = s.Wspr;
        if (s.Wspr is not { } view)
        {
            BeaconOn = false;
            return;
        }
        var b = view.Beacon;
        BeaconOn = b.On;
        StartStopText = b.On ? Loc.T("Stop beacon") : Loc.T("Start beacon");
        OnAir = s.Transmitting;
        DecoderState = view.DecoderState;
        PowerWarning = WarningText(b) ?? string.Empty;
        if (b.PowerNote is { } note && b.On) Notice = note;
        PowerLine = PowerText(b);
        MeasuredReportDbm = b.MeasuredReportDbm;
        MinPowerPercent = b.PowerFloor?.Percent ?? 1;
        PowerFloorText = b.PowerFloor is { } floor
            ? Loc.F("Lowest on this radio: {0}% ({1} W). Go lower with attenuation.", floor.Percent, floor.Watts)
            : string.Empty;
        UploadStatus = s.Services.TryGetValue(ServiceNames.Wsprnet, out var st) ? st.Message : Loc.T("WSPRnet off");
        LoadOptions();
        FillSpots(view);
        Tick(_now(), s);
    }

    /// <summary>The status line: what is on the air, or what the next slot does.</summary>
    public static string StatusText(WsprBeaconView b, bool onAir) =>
        onAir ? Loc.F("Transmitting {0}", b.LastMessage)
        : !b.On ? Loc.T("Beacon off. Receiving.")
        : b.NextSlotTransmits switch
        {
            true => Loc.T("Next slot transmits."),
            false => string.IsNullOrEmpty(b.NextSlotNote) ? Loc.T("Next slot receives.") : Loc.F("Next slot receives ({0}{1}).", char.ToLowerInvariant(b.NextSlotNote[0]), b.NextSlotNote[1..]),
            null => Loc.T("Beacon on. Planning the next slot."),
        };

    /// <summary>
    /// The power line. With a meter reading above the meter's floor, the measurement leads and the estimate follows as
    /// what the settings should give: "Measured about 38.5 dBm (7 W). Reports 37 dBm (5 W). Radio 10 W − 16 dB should give
    /// ≈ 250 mW (24.0 dBm)." Without one, the estimate leads: "Radio 5 W − 20 dB ≈ 50 mW (17.0 dBm). Reports 17 dBm (50 mW).",
    /// with a note when the meter cannot read this low.
    /// </summary>
    public static string PowerText(WsprBeaconView b)
    {
        var reports = Loc.F("Reports {0} dBm ({1}).", b.ReportedDbm, TxMeterText.PreciseWattsText(WsprPower.Watts(b.ReportedDbm)));
        if (b.MeterDbm is { } m)
        {
            var watts = TxMeterText.PreciseWattsText(WsprPower.Watts(m));
            var text = b.MeterFromLastTx
                ? Loc.F("Last transmission measured about {0:0.0} dBm ({1}). {2}", m, watts, reports)
                : Loc.F("Measured about {0:0.0} dBm ({1}). {2}", m, watts, reports);
            if (EstimateText(b, measured: true) is { } est) text += $" {est}";
            return text;
        }
        string line;
        if (b.AutoPower)
        {
            // The automatic power: what Costas sets for the power chosen. No plan: the warning says why.
            if (b.RadioWatts is not { } rw) return string.Empty;
            var radio = TxMeterText.PreciseWattsText(rw);
            var target = WsprPowerPlan.Label(b.ReportedDbm);
            line = b.AttenuationDb == 0
                ? Loc.F("Sets the radio to {0} for {1}.", radio, target)
                : Loc.F("Sets the radio to {0} and takes {1:0.##} dB off the audio for {2}.", radio, -b.AttenuationDb, target);
        }
        else
        {
            line = EstimateText(b, measured: false) is { } lead ? $"{lead} {reports}" : reports;
        }
        if (b.MeterBelowFloor)
            line += Loc.F(" Meter can't read below {0:0} W; using the radio setting and attenuation.", TxMeterCheck.MeterFloorWatts);
        // Attenuation is a dB off the output only if the audio does not overdrive the radio at 0 dB; with the radio at the
        // meter's floor the meter cannot show overdrive either, so the operator is reminded.
        if (b.AttenuationDb < 0 && (b.AutoPower || (b.MeterBelowFloor && b.RadioWatts <= TxMeterCheck.MeterFloorWatts)))
            line += Loc.T(" That assumes Transmit level was set at 0 dB attenuation with ALC barely moving.");
        return line;
    }

    /// <summary>The power warning and the overdrive warning together, or null when there is neither.</summary>
    public static string? WarningText(WsprBeaconView b) =>
        (b.PowerWarning, b.OverdriveWarning) switch
        {
            (null, null) => null,
            ({ } p, null) => p,
            (null, { } o) => o,
            ({ } p, { } o) => $"{p} {o}",
        };

    // "Radio 10 W − 16 dB ≈ 250 mW (24.0 dBm)." or, after a measurement, "Radio 10 W − 16 dB should give ≈ 250 mW (24.0 dBm)."
    // Each wording is a whole sentence so a translation can put the verb where its language wants it.
    private static string? EstimateText(WsprBeaconView b, bool measured)
    {
        if (b.RadioWatts is { } rw && b.EstimateWatts is { } ew && b.EstimateDbm is { } ed)
        {
            var radio = TxMeterText.PreciseWattsText(rw);
            var estimate = TxMeterText.PreciseWattsText(ew);
            var att = -b.AttenuationDb;
            return (b.AttenuationDb == 0, measured) switch
            {
                (true, false) => Loc.F("Radio {0} ({1:0.0} dBm).", radio, ed),
                (true, true) => Loc.F("Radio {0} should give ({1:0.0} dBm).", radio, ed),
                (false, false) => Loc.F("Radio {0} − {1:0.##} dB ≈ {2} ({3:0.0} dBm).", radio, att, estimate, ed),
                (false, true) => Loc.F("Radio {0} − {1:0.##} dB should give ≈ {2} ({3:0.0} dBm).", radio, att, estimate, ed),
            };
        }
        return b.EstimateDbm is { } e ? Loc.F("Radio and attenuation give about {0:0.0} dBm.", e) : null;
    }

    // The settings boxes show the saved values; they are not written back while loading.
    private void LoadOptions()
    {
        var o = _commands.Options;
        _loading = true;
        try
        {
            if (ReportedDbm != o.ReportedDbm) ReportedDbm = o.ReportedDbm;
            if (ManualPower != o.ManualPower) ManualPower = o.ManualPower;
            if (AttenuationDb != o.AttenuationDb) AttenuationDb = o.AttenuationDb;
            if (PowerPercent != o.PowerPercent) PowerPercent = o.PowerPercent;
            if (OffsetHz != o.OffsetHz) OffsetHz = o.OffsetHz;
            if (PreferType1 != o.PreferType1) PreferType1 = o.PreferType1;
            if (UploadEnabled != o.UploadEnabled) UploadEnabled = o.UploadEnabled;
            var bands = string.Join(", ", o.HopBands);
            if (HopBandsText != bands) HopBandsText = bands;
            if (HopDwellSlots != o.HopDwellSlots) HopDwellSlots = o.HopDwellSlots;
            if (HopCoordinated != o.HopCoordinated) HopCoordinated = o.HopCoordinated;
        }
        finally
        {
            _loading = false;
        }
    }

    private void FillSpots(WsprView view)
    {
        var key = (view.Recent.Count, view.Recent.Count > 0 ? view.Recent[0].Spot.SlotStartUtc : (DateTime?)null,
            view.Recent.Count > 0 ? view.Recent[0].Spot.Callsign : null, Units);
        if (key == _rowsKey) return;
        _rowsKey = key;
        Spots.Clear();
        foreach (var h in view.Recent)
        {
            var s = h.Spot;
            Spots.Add(new WsprSpotRowViewModel(
                s.SlotStartUtc.ToString("HH:mm", CultureInfo.InvariantCulture),
                BandPlan.BandOf(s.DialHz) is { } band ? BandPlan.Display(band) : string.Empty,
                s.Callsign,
                s.Grid ?? string.Empty,
                s.Snr.ToString(CultureInfo.InvariantCulture),
                s.DriftHz.ToString(CultureInfo.InvariantCulture),
                h.DistanceKm is { } km ? StationText.Distance(km, Units) : string.Empty,
                $"{s.PowerDbm} dBm",
                s.AudioHz.ToString(CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>Once a second: the countdown, the progress bar, the presence time and the status line.</summary>
    public void Tick(DateTime now, SessionSnapshot? s = null)
    {
        if (_view is not { } view) return;
        var b = view.Beacon;
        var left = view.NextSlotUtc - now;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        SlotProgress = Math.Clamp(1 - left / WsprTiming.SlotLength, 0, 1);
        Countdown = Loc.F("Next slot {0:HH:mm} UTC in {1}:{2:00}", view.NextSlotUtc, (int)left.TotalMinutes, left.Seconds);
        Presence = b is { On: true, PresenceEndsUtc: { } end }
            ? Loc.F("Stops in {0} unless you press a key or tap I'm here.", Format(end - now))
            : string.Empty;
        Status = StatusText(b, OnAir);
    }

    private static string Format(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }
}
