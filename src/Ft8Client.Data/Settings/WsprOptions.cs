// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Data.Settings;

/// <summary>
/// WSPR settings for one station profile (docs/10-wspr.md). Nothing here ever stores the beacon as running: it starts
/// only from Start beacon and is off after every start (section 6.1).
/// </summary>
public sealed class WsprOptions
{
    /// <summary>Upload the signals I hear to WSPRnet. Off until the operator turns it on.</summary>
    public bool UploadEnabled { get; set; }

    /// <summary>
    /// Share of 2-minute slots the beacon transmits in, 1 to 100 (WSJT-X default 20). Used only by the continuous engine,
    /// which the app does not turn on: the beacon is one-shot, so this is not shown on the WSPR screen or the phone.
    /// </summary>
    public int TxPercent { get; set; } = 20;

    /// <summary>
    /// The power in dBm sent in the beacon message. The operator picks it from the legal list; Costas never changes it.
    /// Unless <see cref="ManualPower"/> is on, it is also the power Costas sets the radio and attenuation for.
    /// </summary>
    public int ReportedDbm { get; set; } = DefaultReportedDbm;

    /// <summary>
    /// The power a new profile starts with: 27 dBm, 500 mW (owner decision 2026-11-30), a usual WSPR power that every radio
    /// whose lowest setting is 5 W reaches with 10 dB of attenuation.
    /// </summary>
    public const int DefaultReportedDbm = 27;

    /// <summary>
    /// False (the default): Costas sets the radio's power and the attenuation from <see cref="ReportedDbm"/> (owner decision
    /// 2026-11-30). True: the operator sets <see cref="PowerPercent"/> and <see cref="AttenuationDb"/> (Advanced).
    /// </summary>
    public bool ManualPower { get; set; }

    /// <summary>Audio attenuation in dB applied on top of the RF power setting, 0 to -30. Used only with <see cref="ManualPower"/>.</summary>
    public int AttenuationDb { get; set; }

    /// <summary>Percent of the radio's maximum power set while the beacon runs, 1 to 100. Used only with <see cref="ManualPower"/>.</summary>
    public int PowerPercent { get; set; } = 5;

    /// <summary>Audio frequency of the centre of the beacon's four tones in hertz (WSJT-X's Tx frequency), inside the 1400 to 1600 Hz window.</summary>
    public int OffsetHz { get; set; } = 1500;

    /// <summary>Prefer a type 1 message (4-character grid) even when the profile grid has 6 characters, as WSJT-X's option does.</summary>
    public bool PreferType1 { get; set; }

    /// <summary>Bands the beacon hops between, such as <c>20m</c>; empty means it stays on the current band.</summary>
    public List<string> HopBands { get; set; } = [];

    /// <summary>How many 2-minute slots the beacon stays on a band before hopping to the next in <see cref="HopBands"/> (the first slot after a hop only receives).</summary>
    public int HopDwellSlots { get; set; } = 5;

    /// <summary>
    /// Hop on WSJT-X's coordinated schedule (the 2-minute slot within each 20 minutes picks the band from the 10
    /// coordinated bands) so hopping stations meet; off hops through <see cref="HopBands"/> in order.
    /// </summary>
    public bool HopCoordinated { get; set; }
}
