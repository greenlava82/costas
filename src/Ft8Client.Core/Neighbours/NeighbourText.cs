// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core.Localization;

namespace Ft8Client.Core.Neighbours;

/// <summary>The fixed display texts for the neighbour comparison. Every value comes straight from data.</summary>
public static class NeighbourText
{
    /// <summary>A difference smaller than this reads as level.</summary>
    public const int LevelDb = 3;

    /// <summary>"Europe", "North America" and so on for a two-letter continent.</summary>
    public static string Continent(string code) => code switch
    {
        "NA" => Loc.T("North America"),
        "SA" => Loc.T("South America"),
        "EU" => Loc.T("Europe"),
        "AF" => Loc.T("Africa"),
        "AS" => Loc.T("Asia"),
        "OC" => Loc.T("Oceania"),
        "AN" => Loc.T("Antarctica"),
        _ => code,
    };

    /// <summary>"Level", "7 dB weaker", "3 dB stronger".</summary>
    public static string Difference(int diffDb) =>
        Math.Abs(diffDb) < LevelDb ? Loc.T("Level") : diffDb < 0 ? Loc.F("{0} dB weaker", -diffDb) : Loc.F("{0} dB stronger", diffDb);

    /// <summary>
    /// The one-line summary, from the continent with the largest difference: "7 dB weaker than stations near you into
    /// Europe." or "Level with stations near you."; blank when no continent has enough shared receivers.
    /// </summary>
    public static string Headline(NeighbourResult r)
    {
        var biggest = r.Rows.OrderByDescending(x => Math.Abs(x.DiffDb)).ThenByDescending(x => x.Receivers).FirstOrDefault();
        if (biggest is null) return string.Empty;
        if (Math.Abs(biggest.DiffDb) < LevelDb) return Loc.T("Level with stations near you.");
        return Loc.F("{0} than stations near you into {1}.", Difference(biggest.DiffDb), Continent(biggest.Continent));
    }

    /// <summary>"You and 9 stations within 300 miles, last 30 minutes." (or kilometres).</summary>
    public static string Basis(NeighbourResult r, DistanceUnit units) =>
        Loc.F("Compared with {0} {1} within {2}, last 30 minutes.", r.Neighbours, (r.Neighbours == 1 ? Loc.T("station") : Loc.T("stations")), (units == DistanceUnit.Miles ? Loc.T("300 miles") : Loc.T("480 km")));
}
