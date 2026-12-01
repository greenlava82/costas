// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Data.Settings;

/// <summary>Operating choices.</summary>
public sealed class OperatingSettings
{
    /// <summary>Current band.</summary>
    public string Band { get; set; } = "20m";

    /// <summary>FT8, FT4, PSK31, PSK63 or RTTY.</summary>
    public string Mode { get; set; } = "FT8";

    /// <summary>Parity for calling CQ: <c>even</c> or <c>odd</c>.</summary>
    public string CqParity { get; set; } = "even";

    /// <summary>Repeats without a reply before giving up.</summary>
    public int RetryLimit { get; set; } = 4;

    /// <summary>Minutes without operator input before transmitting stops.</summary>
    public int WatchdogMinutes { get; set; } = 6;

    /// <summary><c>RR73</c> or <c>RRR</c>.</summary>
    public string Signoff { get; set; } = "RR73";

    /// <summary>CQ modifier such as <c>DX</c> or <c>POTA</c>; empty for a plain CQ.</summary>
    public string CqModifier { get; set; } = string.Empty;

    /// <summary>Send my grid when I answer a CQ.</summary>
    public bool GridInReply { get; set; } = true;

    /// <summary>The contest being run (a <c>ContestId</c> name such as <c>RttyRoundup</c>); empty for ordinary operating.</summary>
    public string Contest { get; set; } = string.Empty;

    /// <summary>
    /// When the contest log in use started: its contacts are the ones made in that contest since then. Picking a
    /// contest again within four days carries on the same log.
    /// </summary>
    public DateTime? ContestSinceUtc { get; set; }

    /// <summary>The contest <see cref="ContestSinceUtc"/> belongs to.</summary>
    public string ContestSinceFor { get; set; } = string.Empty;

    /// <summary>Last message when I answered a CQ: <c>73</c> or <c>RR73</c>.</summary>
    public string AnswerSignoff { get; set; } = "73";

    /// <summary>Free text of up to 13 characters sent once after that last message; empty for none.</summary>
    public string FreeTextAfter { get; set; } = string.Empty;

    /// <summary>Log automatically when the contact completes.</summary>
    public bool AutoLog { get; set; } = true;

    /// <summary>
    /// Add the power and SWR the radio reported during the contact's last transmission to the end of its log comment
    /// (<c>Pwr: 50W SWR: 1.2</c>). On by default (owner's choice, 2026-11-30).
    /// </summary>
    public bool MetersInComment { get; set; } = true;

    /// <summary>Play a short chime on the computer's speakers when a new station calls me. Off by default.</summary>
    public bool ChimeOnCaller { get; set; }

    /// <summary>After each logged contact, answer the station that has waited longest to call me. Off by default.</summary>
    public bool AnswerAllInTurn { get; set; }

    /// <summary>Keep calling a station that is working someone else, as WSJT-X does, instead of stopping. Off by default.</summary>
    public bool KeepCallingWhenBusy { get; set; }

    /// <summary><c>auto</c>, or a fixed offset in hertz.</summary>
    public string TxOffset { get; set; } = "auto";

    /// <summary>Latest a transmission may start after the slot boundary, in ms.</summary>
    public int LateStartLimitMs { get; set; } = 1000;

    /// <summary>
    /// Latest a transmission the operator has just asked for (calling a station, CQ) may start after the slot's Tx start,
    /// in ms, leaving out the part already past. 0 to 5000; past it the message waits for the next slot.
    /// </summary>
    public int CommandStartLimitMs { get; set; } = 3000;

    /// <summary>
    /// In FT8 and FT4, double-clicking another station in Next in line or Repeats during a contact abandons the contact
    /// and calls that station (PR #150, owner sign-off 2026-11-14). Off by default: during a contact a double-click does nothing.
    /// </summary>
    public bool DoubleClickSwitches { get; set; }

    /// <summary>PTT lead before audio, in ms.</summary>
    public int PttLeadMs { get; set; } = 200;

    /// <summary>Dial frequencies in hertz the operator saved from the frequency menu (DXpedition and other off-standard spots).</summary>
    public List<long> SavedFrequencies { get; set; } = [];

    /// <summary>RTTY speed in baud: 45.45 (the amateur standard), 50 or 75.</summary>
    public double RttyBaud { get; set; } = 45.45;

    /// <summary>RTTY shift in hertz: 170 (the amateur standard), 200, 425 or 850.</summary>
    public int RttyShiftHz { get; set; } = 170;

    /// <summary>Read RTTY with mark and space swapped, for stations sending upside down.</summary>
    public bool RttyReverse { get; set; }

    /// <summary>
    /// Let PSK and RTTY channels follow a drifting signal (the AFC switch beside the macro keys). Off holds each channel on
    /// the frequency it started on.
    /// </summary>
    public bool KeyboardAfc { get; set; } = true;

    /// <summary>Return to letters after a space when reading RTTY, as most stations expect.</summary>
    public bool RttyUnshiftOnSpace { get; set; } = true;

    /// <summary>
    /// RTTY transmit power as a percentage of the power set on the radio (docs/09-keyboard-modes.md section 3). RTTY is
    /// a full-duty mode, so it is capped at half by default; 100 leaves the power alone.
    /// </summary>
    public int RttyPowerPercent { get; set; } = 50;

    /// <summary>The RTTY power cap on the radio now, kept until the operator's power is put back; null when none.</summary>
    public RttyPowerCapOptions? RttyPowerCap { get; set; }

    /// <summary>The PSK and RTTY macros, F1 up. Empty means the defaults. With <see cref="SeparateRttyMacros"/>, PSK only.</summary>
    public List<MacroOptions> Macros { get; set; } = [];

    /// <summary>RTTY has its own macros (<see cref="RttyMacros"/>) instead of sharing <see cref="Macros"/> with PSK. Off by default.</summary>
    public bool SeparateRttyMacros { get; set; }

    /// <summary>The RTTY macros, F1 up, used with <see cref="SeparateRttyMacros"/>. Empty means the same as <see cref="Macros"/>.</summary>
    public List<MacroOptions> RttyMacros { get; set; } = [];

    /// <summary>Correct Costas's own clock from internet time when the PC clock is off (the PC clock is never changed).</summary>
    public bool CorrectClock { get; set; } = true;

    /// <summary>
    /// Before licence classes (2026-11-18): refuse to transmit outside the US Extra data segments. Kept only to choose the
    /// class of a profile that has none yet (<see cref="StationProfile.LicenceClass"/>); Settings no longer shows it.
    /// Off for a new install (owner decision 2026-11-18: the licence check is off until the operator picks a class).
    /// Settings files from earlier builds store it, so their value (on unless turned off) is kept.
    /// </summary>
    public bool UsDataSegmentsOnly { get; set; }

    /// <summary>Clock offset above which transmit is blocked, in seconds.</summary>
    public double ClockBlockSeconds { get; set; } = 2.0;
}
