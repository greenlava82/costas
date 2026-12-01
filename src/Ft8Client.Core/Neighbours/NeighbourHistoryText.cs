// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core.Localization;
using System.Globalization;

namespace Ft8Client.Core.Neighbours;

/// <summary>Plain sentences about the neighbour history: "Into Europe: 2 dB behind neighbours since your change on 9 Oct, ...".</summary>
public static class NeighbourHistoryText
{
    /// <summary>Days the chart covers.</summary>
    public const int ChartDays = 30;

    /// <summary>Days before a marked change that it is compared with.</summary>
    public const int BeforeDays = 14;

    /// <summary>"level with neighbours", "7 dB behind neighbours", "3 dB ahead of neighbours".</summary>
    public static string Long(int db) => db == 0 ? Loc.T("level with neighbours") : db < 0 ? Loc.F("{0} dB behind neighbours", -db) : Loc.F("{0} dB ahead of neighbours", db);

    /// <summary>"level", "7 dB behind", "3 dB ahead".</summary>
    public static string Short(int db) => db == 0 ? Loc.T("level") : db < 0 ? Loc.F("{0} dB behind", -db) : Loc.F("{0} dB ahead", db);

    /// <summary>"9 Oct".</summary>
    public static string Date(DateOnly day) => Loc.Date(day.ToDateTime(TimeOnly.MinValue), "d MMM");

    /// <summary>
    /// The sentence for one continent. With a marked change: after it (the marked day included) against the
    /// <see cref="BeforeDays"/> days before it. Without one: the last 7 days against the 7 before. Blank when nothing
    /// was measured in the last <see cref="ChartDays"/> days and none around the mark.
    /// </summary>
    public static string Sentence(NeighbourHistory h, string call, string band, string mode, string continent, DateOnly today)
    {
        var into = Loc.F("Into {0}: ", NeighbourText.Continent(continent));
        if (h.LatestMark(call, today) is { } mark)
        {
            var after = h.Period(call, band, mode, continent, mark.Day, today);
            var before = h.Period(call, band, mode, continent, mark.Day.AddDays(-BeforeDays), mark.Day.AddDays(-1));
            var change = Loc.F("your change on {0}", Date(mark.Day)) + (mark.Note.Length > 0 ? $" ({mark.Note})" : string.Empty);
            if (after.MedianDb is { } a && before.MedianDb is { } b)
                return Loc.F("{0}{1} since {2}, {3} in the two weeks before.", into, Long(a), change, Short(b));
            if (after.MedianDb is { } a2) return Loc.F("{0}{1} since {2}. Nothing measured in the two weeks before.", into, Long(a2), change);
            if (before.MedianDb is { } b2) return Loc.F("{0}{1} in the two weeks before {2}. Nothing measured since yet.", into, Long(b2), change);
        }
        var week = h.Period(call, band, mode, continent, today.AddDays(-6), today);
        var prior = h.Period(call, band, mode, continent, today.AddDays(-13), today.AddDays(-7));
        if (week.MedianDb is { } w && prior.MedianDb is { } p) return Loc.F("{0}{1} this past week, {2} the week before.", into, Long(w), Short(p));
        if (week.MedianDb is { } w2) return Loc.F("{0}{1} this past week.", into, Long(w2));
        if (prior.MedianDb is { } p2) return Loc.F("{0}{1} the week before last. Nothing measured this past week.", into, Long(p2));
        var month = h.Period(call, band, mode, continent, today.AddDays(1 - ChartDays), today);
        return month.MedianDb is { } m ? Loc.F("{0}{1} over the last {2} days.", into, Long(m), ChartDays) : string.Empty;
    }
}
