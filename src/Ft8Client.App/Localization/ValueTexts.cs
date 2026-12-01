// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.


namespace Ft8Client.App.Localization;

/// <summary>
/// Setting values and list choices that are stored or compared in English and shown in the operator's language through
/// <see cref="TrConverter"/> (the <c>tr</c> class on a ComboBox). Listing them here puts them in the translation files;
/// <c>LocalizationTests</c> checks that every choice these lists offer is listed.
/// </summary>
internal static class ValueTexts
{
    /// <summary>Every such text.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        // Settings: slots, saved audio, theme, units, Operate layout, licence class.
        Loc.N("even"), Loc.N("odd"),
        Loc.N("none"), Loc.N("decoded"), Loc.N("all"),
        Loc.N("system"), Loc.N("light"), Loc.N("dark"),
        Loc.N("miles"), Loc.N("km"),
        Loc.N("automatic"), Loc.N("roomy"), Loc.N("compact"),
        Loc.N("Not US / don't check"),
        // Setup: the steps down the side and the automatic baud rate.
        Loc.N("Station"), Loc.N("Radio"), Loc.N("Audio"), Loc.N("Transmit test"), Loc.N("Clock check"), Loc.N("Automatic"),
        // Settings sidebar groups and pages.
        Loc.N("STATION"), Loc.N("FINDING STATIONS"), Loc.N("CONNECTIONS"), Loc.N("COSTAS"),
        // Hunt list and blocked calls.
        Loc.N("Country"), Loc.N("Call"), Loc.N("US state"), Loc.N("Grid"), Loc.N("Any new country"),
        Loc.N("Any band"), Loc.N("Every band"), Loc.N("Every mode"),
        // Reach and the Heard map.
        Loc.N("15 minutes"), Loc.N("1 hour"), Loc.N("24 hours"),
        Loc.N("Around me"), Loc.N("World"),
        Loc.N("Everyone heard"), Loc.N("Needed only"), Loc.N("Calling CQ"),
        Loc.N("Need"), Loc.N("Signal"), Loc.N("Last heard"),
        // Log filters and Awards.
        Loc.N("All bands"), Loc.N("All time"), Loc.N("Today (UTC)"), Loc.N("Last 7 days"), Loc.N("Last 30 days"),
        Loc.N("This year"), Loc.N("Custom range (UTC)"), Loc.N("Confirmed or not"), Loc.N("Confirmed"), Loc.N("Not confirmed"),
        Loc.N("All stations"), Loc.N("This station"), Loc.N("All digital"), Loc.N("All modes"),
    ];
}
