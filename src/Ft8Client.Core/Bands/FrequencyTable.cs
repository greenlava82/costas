// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core.Localization;

namespace Ft8Client.Core.Bands;

/// <summary>The operator-editable list of dial frequencies and transmit limits.</summary>
public sealed class FrequencyTable(IReadOnlyList<FrequencyEntry> entries)
{
    /// <summary>
    /// Also keep transmissions inside this US licence class's data segments (<see cref="UsDataSegments"/>), not only the
    /// band limits in the table. <see cref="UsLicenceClass.NotUs"/> (the default) checks the band limits only.
    /// </summary>
    public UsLicenceClass Licence { get; set; } = UsLicenceClass.NotUs;

    /// <summary>All entries.</summary>
    public IReadOnlyList<FrequencyEntry> Entries { get; } = entries;

    /// <summary>Bands with an entry for a mode, in table order.</summary>
    public IReadOnlyList<string> Bands(Mode mode) => Entries.Where(e => e.Mode == mode).Select(e => e.Band).Distinct().ToList();

    /// <summary>The entry for a band and mode, or null.</summary>
    public FrequencyEntry? Find(string band, Mode mode) =>
        Entries.FirstOrDefault(e => e.Mode == mode && string.Equals(e.Band, band, StringComparison.OrdinalIgnoreCase));

    /// <summary>The entry whose dial frequency is nearest, within 10 kHz, for a mode.</summary>
    public FrequencyEntry? FindByDial(long dialHz, Mode mode) =>
        Entries.Where(e => e.Mode == mode && Math.Abs(e.DialHz - dialHz) <= 10_000).MinBy(e => Math.Abs(e.DialHz - dialHz));

    /// <summary>
    /// The band-edge guard: true when the whole transmitted signal (dial + offset to dial + offset + bandwidth)
    /// lies inside the allowed range for the band and inside one of <see cref="Licence"/>'s US data segments.
    /// </summary>
    public bool TransmitAllowed(string band, Mode mode, long dialHz, int offsetHz, out string reason) =>
        TransmitAllowed(band, mode, dialHz, offsetHz, null, out reason);

    /// <summary>
    /// The band-edge guard for a signal <paramref name="widthHz"/> wide (null for the mode's usual width, an RTTY
    /// signal with a wider shift than the standard is wider). PSK and RTTY are refused on a band with no row for that
    /// mode: their limits are not borrowed from another mode's row.
    /// </summary>
    public bool TransmitAllowed(string band, Mode mode, long dialHz, int offsetHz, int? widthHz, out string reason)
    {
        var e = Find(band, mode);
        if (e is null && !ModeInfo.IsSlotted(mode) && Entries.Any(x => string.Equals(x.Band, band, StringComparison.OrdinalIgnoreCase)))
        {
            reason = Loc.F("Not sent: the frequency table has no {0} row for {1}, so Costas does not know its {2} limits there.", ModeInfo.Name(mode), BandPlan.Display(band), ModeInfo.Name(mode));
            return false;
        }
        e ??= Entries.FirstOrDefault(x => string.Equals(x.Band, band, StringComparison.OrdinalIgnoreCase));
        if (e is null)
        {
            reason = Loc.F("No transmit limits are set for {0}.", band);
            return false;
        }
        // FT8 and FT4 tones sit above the offset; a PSK carrier or an RTTY signal's centre is the offset.
        var width = widthHz ?? ModeInfo.OccupiedBandwidthHz(mode);
        var low = dialHz + offsetHz - (ModeInfo.IsKeyboard(mode) ? width / 2 : 0);
        var high = low + width;
        if (low < e.LowHz || high > e.HighHz)
        {
            reason = Loc.F("{0:0.000} kHz is outside {1} transmit limits.", low / 1000.0, BandPlan.Display(e.Band));
            return false;
        }
        if (!UsDataSegments.Contains(Licence, low, high))
        {
            reason = LicenceRefusal(e, low, high);
            return false;
        }
        reason = string.Empty;
        return true;
    }

    /// <summary>
    /// True when <see cref="Licence"/> has no data segment anywhere inside the band's transmit limits for a mode, so the
    /// band is receive only for this operator. False when the band has no row, or for <see cref="UsLicenceClass.NotUs"/>.
    /// </summary>
    public bool ReceiveOnly(string band, Mode mode)
    {
        var e = Find(band, mode) ?? Entries.FirstOrDefault(x => string.Equals(x.Band, band, StringComparison.OrdinalIgnoreCase));
        return e is not null && Licence != UsLicenceClass.NotUs && UsDataSegments.Within(Licence, e.LowHz, e.HighHz).Count == 0;
    }

    // Rule 4: say exactly where this class may send data on the band, and where the signal would have gone.
    private string LicenceRefusal(FrequencyEntry e, long low, long high)
    {
        var name = UsDataSegments.Name(Licence);
        var band = BandPlan.Display(e.Band);
        var Fix = Loc.T("Wrong licence class, or licensed outside the US? Change it in Settings › Station.");
        var allowed = UsDataSegments.Within(Licence, e.LowHz, e.HighHz);
        if (allowed.Count == 0)
        {
            var where = Licence == UsLicenceClass.Technician ? Loc.T(" Technicians may send data on 10 m (28.000-28.300 MHz), 6 m and 2 m.") : string.Empty;
            return Loc.F("Not sent: your {0} licence doesn't allow data on {1}, so the band is receive only for you.{2} {3}", name, band, where, Fix);
        }
        return Loc.F("Not sent: your {0} licence allows data on {1} only on {2}, and this signal would take {3}-{4} MHz. {5}",
            name, band, UsDataSegments.Describe(allowed), UsDataSegments.Mhz(low), UsDataSegments.Mhz(high), Fix);
    }
}
