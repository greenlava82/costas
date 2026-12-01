// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core.Localization;
using System.Globalization;
using Ft8Client.Core.Geo;
using Ft8Client.Core.Logbook;
using Ft8Client.Core.Messages;
using Ft8Client.Core.Stations;

namespace Ft8Client.Core.Ranking;

/// <summary>The fixed display texts for station data. Every value comes straight from data.</summary>
public static class StationText
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>
    /// "New DXCC", "New DXCC 20 m", "New grid", "New call", "Worked before". A new band (the DXCC entity is in the log,
    /// but not on this band) names the band when <paramref name="band"/> is given ("20m"), else reads "New band DXCC"
    /// (owner request 2026-11-14: "New band" alone did not say what was new on the band).
    /// </summary>
    public static string Need(NeedTag tag, string? band = null) => tag switch
    {
        NeedTag.NewCountry => Loc.T("New DXCC"),
        NeedTag.NewBand => band is null ? Loc.T("New band DXCC") : Loc.F("New DXCC {0}", Bands.BandPlan.Display(band)),
        NeedTag.NewGrid => Loc.T("New grid"),
        NeedTag.NewCall => Loc.T("New call"),
        _ => Loc.T("Worked before"),
    };

    /// <summary>
    /// The Why column: the need tag, with the grid for a new grid ("New grid DO62") and the band for a new band ("New DXCC
    /// 20 m") so the operator sees which one.
    /// </summary>
    public static string Why(NeedTag tag, string? grid, string? band = null) =>
        tag == NeedTag.NewGrid && Grid.Grid4(grid) is { } g ? Loc.F("New grid {0}", g) : Need(tag, band);

    /// <summary>
    /// The Why tooltip for a new band: "Canada is in your log on 40 m and 15 m, not on 20 m yet". Empty for other tags
    /// or when the bands are not known.
    /// </summary>
    public static string WhyTip(NeedTag tag, string? entityName, IReadOnlyList<string> bandsWorked, string band)
    {
        if (tag != NeedTag.NewBand || entityName is null || bandsWorked.Count == 0) return string.Empty;
        var names = bandsWorked.Select(Bands.BandPlan.Display).ToList();
        var list = names.Count == 1 ? names[0] : Loc.F("{0} and {1}", string.Join(", ", names.Take(names.Count - 1)), names[^1]);
        return Loc.F("{0} is in your log on {1}, not on {2} yet", entityName, list, Bands.BandPlan.Display(band));
    }

    /// <summary>
    /// The LoTW line of the Why tooltip: "Uses LoTW", or, when only confirmed contacts count and the LoTW user list is
    /// loaded, that the station has not uploaded to LoTW in the last year. Empty otherwise.
    /// </summary>
    public static string LotwNote(bool usesLotw, bool confirmedOnly, bool listLoaded) =>
        usesLotw ? Loc.T("Uses LoTW, so a contact can count once confirmed")
        : confirmedOnly && listLoaded ? Loc.T("Has not uploaded to LoTW in the last year, so a contact may never be confirmed")
        : string.Empty;

    /// <summary>"Confirmed" or "Not confirmed": the Why column in Repeats.</summary>
    public static string Confirmation(bool confirmed) => confirmed ? Loc.T("Confirmed") : Loc.T("Not confirmed");

    /// <summary>
    /// What the chance is based on, shown beside it: "hears you at -07", "heard in Japan at -17", "no reports yet",
    /// or empty without PSK Reporter (the chance then comes from the signal alone).
    /// </summary>
    public static string ChanceReason(HearsYou h) => h.Kind switch
    {
        HearsYouKind.Direct => Loc.F("hears you at {0}", Report.Format(h.Snr ?? 0)),
        HearsYouKind.Regional => Loc.F("heard in {0} at {1}", h.RegionName, Report.Format(h.Snr ?? 0)),
        HearsYouKind.None => Loc.T("no reports yet"),
        _ => string.Empty,
    };

    /// <summary>"Good", "Fair", "Long shot".</summary>
    public static string Chance(Chance c) => c switch
    {
        Ranking.Chance.Good => Loc.T("Good"),
        Ranking.Chance.Fair => Loc.T("Fair"),
        _ => Loc.T("Long shot"),
    };

    /// <summary>"Yes, -22", "Japan does, at -17", "No reports yet", or "—" when unavailable.</summary>
    public static string Hears(HearsYou h) => h.Kind switch
    {
        HearsYouKind.Direct => Loc.F("Yes, {0}", Report.Format(h.Snr ?? 0)),
        HearsYouKind.Regional => Loc.F("{0} does, at {1}", h.RegionName, Report.Format(h.Snr ?? 0)),
        HearsYouKind.None => Loc.T("No reports yet"),
        _ => "—",
    };

    /// <summary>The tag on a Fox's row (a Fox/Hound DXpedition): it can only be worked the Hound way.</summary>
    public const string FoxTag = "Fox · Hound";

    /// <summary>What calling a Fox does, for the tooltip on <see cref="FoxTag"/>.</summary>
    public static string FoxTip => Loc.T("DXpedition Fox (Fox/Hound). Click Call and Costas works it the Hound way: your call every slot above 1000 Hz for up to 2 minutes, then your report on the frequency the Fox answers on. Its RR73 logs the contact.");

    /// <summary>The tag on a SuperFox station's row.</summary>
    public const string SuperFoxTag = "SuperFox · Hound";

    /// <summary>What calling a SuperFox station does, for the tooltip on <see cref="SuperFoxTag"/>.</summary>
    public static string SuperFoxTip => Loc.T("DXpedition SuperFox. Click Call and Costas works it the Hound way: your call every slot above 1000 Hz for up to 2 minutes, then your report on the same frequency. Its RR73 logs the contact.");

    /// <summary>Added to <see cref="SuperFoxTip"/> for each result of the signature check.</summary>
    public static string SuperFoxCheckTip(FoxCheck check) => check switch
    {
        FoxCheck.Verified => Loc.T(" Its signature checked out online: this is the real DXpedition."),
        FoxCheck.Invalid => Loc.T(" Its signature did NOT check out: it may be a pirate using the DXpedition's call. Compare with the DXpedition's announced frequency before you call."),
        _ => Loc.T(" Its signature has not been checked (no signature heard yet, no answer from the check, or the check is off in Settings)."),
    };

    /// <summary>The Fox tag for a station: SuperFox or the older Fox/Hound.</summary>
    public static string FoxTagFor(Station s) => !s.RunsSuperFox ? FoxTag : s.FoxCheck switch
    {
        FoxCheck.Verified => "SuperFox ✓ · Hound",
        FoxCheck.Invalid => Loc.T("SuperFox ✗ not verified"),
        _ => SuperFoxTag,
    };

    /// <summary>The Fox tag tooltip for a station.</summary>
    public static string FoxTipFor(Station s) => s.RunsSuperFox ? SuperFoxTip + SuperFoxCheckTip(s.FoxCheck) : FoxTip;

    /// <summary>The "Doing now" column.</summary>
    public static string DoingNow(Station s)
    {
        if (s.RunsSuperFox && s.State != StationState.CallingMe)
            return s.FoxCheck switch
            {
                FoxCheck.Verified => Loc.T("DXpedition (SuperFox, verified), working Hounds"),
                FoxCheck.Invalid => Loc.T("SuperFox signature did not check out: possibly a pirate"),
                _ => Loc.T("DXpedition (SuperFox), working Hounds"),
            };
        if (s.RunsFox && s.State != StationState.CallingMe) return Loc.T("DXpedition (Fox/Hound), working Hounds");
        // A keyboard-mode station shows what it is sending (docs/09-keyboard-modes.md section 6).
        if (s.RecentText is { } text) return text.Trim();
        switch (s.State)
        {
            case StationState.CallingMe:
                return Loc.T("Calling you");
            case StationState.CallingCq or StationState.Quiet when s.LastCalledCq && !s.HeardInLastOwnSlot:
                var was = s.CqModifier is null ? Loc.T("Calling CQ") : Loc.F("Calling CQ {0}", s.CqModifier);
                return s.MissedSlots == 1 ? Loc.F("{0}, missed last slot", was) : Loc.F("{0}, missed {1} slots", was, s.MissedSlots);
            case StationState.CallingCq:
                var cq = s.CqModifier is null ? Loc.T("Calling CQ") : Loc.F("Calling CQ {0}", s.CqModifier);
                var slots = s.CqStreak == 1 ? "1 slot" : $"{s.CqStreak} slots";
                return s.Trend == SignalTrend.Fading ? $"{cq}, {slots}, fading" : $"{cq}, {slots}";
            case StationState.InContact:
                return s.Partner is null ? Loc.T("In a contact") : Loc.F("In a contact with {0}", s.Partner);
            case StationState.Finishing:
                return s.Partner is null ? Loc.T("Finishing a contact") : Loc.F("Finishing a contact with {0}", s.Partner);
            default:
                return Loc.T("Quiet");
        }
    }

    /// <summary>The Watching reason.</summary>
    public static string Watch(WatchReason r, DateTime nowUtc) => r.Kind switch
    {
        WatchReasonKind.WentQuiet => Loc.F("Went quiet {0}", Ago(nowUtc - (r.SinceUtc ?? nowUtc))),
        WatchReasonKind.InContact => r.OtherCall is null ? Loc.T("In a contact") : Loc.F("In a contact with {0}", r.OtherCall),
        WatchReasonKind.Finishing => r.OtherCall is null ? Loc.T("Finishing a contact") : Loc.F("Finishing a contact with {0}", r.OtherCall),
        WatchReasonKind.JustFinished => r.OtherCall is null ? Loc.T("Just finished a contact") : Loc.F("Just finished with {0}", r.OtherCall),
        WatchReasonKind.NotCallingYou => Loc.F("Calling CQ {0}", r.Modifier),
        WatchReasonKind.Contest => Loc.F("Contest (CQ {0}): pick it beside Call CQ to work it", r.Modifier),
        WatchReasonKind.Unresolved => Loc.T("Call not resolved"),
        _ => Loc.T("Long shot"),
    };

    /// <summary>"45 seconds ago", "1 minute ago", "3 minutes ago".</summary>
    public static string Ago(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t.TotalSeconds < 60)
        {
            var s = (int)t.TotalSeconds;
            return s == 1 ? Loc.T("1 second ago") : Loc.F("{0} seconds ago", s);
        }
        if (t.TotalMinutes < 60)
        {
            var m = (int)t.TotalMinutes;
            return m == 1 ? Loc.T("1 minute ago") : Loc.F("{0} minutes ago", m);
        }
        var h = (int)t.TotalHours;
        return h == 1 ? Loc.T("1 hour ago") : Loc.F("{0} hours ago", h);
    }

    /// <summary>
    /// When and where a station was last worked, from its most recent log contact: "Today · 20 m",
    /// "Yesterday · 40 m", "2026-10-03 · 20 m". Days are UTC days. Empty when there is no contact.
    /// </summary>
    public static string LastWorked(LogContact? c, DateTime nowUtc)
    {
        if (c is null) return string.Empty;
        var days = (nowUtc.Date - c.DateUtc.Date).Days;
        var when = days switch
        {
            <= 0 => Loc.T("Today"),
            1 => Loc.T("Yesterday"),
            _ => c.DateUtc.ToString("yyyy-MM-dd", Inv),
        };
        return $"{when} · {Bands.BandPlan.Display(c.Band)}";
    }

    /// <summary>Short age for report lists: "2 min ago", "now".</summary>
    public static string ShortAgo(TimeSpan t)
    {
        var m = (int)Math.Max(0, t.TotalMinutes);
        return m == 0 ? Loc.T("now") : m < 60 ? Loc.F("{0} min ago", m) : Loc.F("{0} h ago", m / 60);
    }

    /// <summary>"7,180 mi" or "11,555 km".</summary>
    public static string Distance(double km, DistanceUnit unit) =>
        unit == DistanceUnit.Miles
            ? string.Format(Inv, "{0:N0} mi", GreatCircle.ToMiles(km))
            : string.Format(Inv, "{0:N0} km", km);

    /// <summary>
    /// Country, or "State, USA" / "Province, Canada" when known. With a city: "City, ST, USA", "City, ON, Canada" or
    /// "City, Country".
    /// </summary>
    public static string Place(EntityMatch? entity, string? region, string? city = null)
    {
        if (entity is null) return Loc.T("Unknown");
        var e = entity.Entity;
        var town = string.IsNullOrWhiteSpace(city) ? null : city.Trim();
        if (e.Key == Entity.UsaKey)
        {
            var code = UsStates.Normalize(region);
            if (town is not null) return string.IsNullOrWhiteSpace(region) ? $"{town}, USA" : $"{town}, {code ?? region!.Trim()}, USA";
            var name = code is not null ? UsStates.Names[code] : region;
            return string.IsNullOrWhiteSpace(name) ? "USA" : $"{name}, USA";
        }
        if (e.Key == Entity.CanadaKey)
        {
            if (town is not null) return string.IsNullOrWhiteSpace(region) ? Loc.F("{0}, Canada", town) : Loc.F("{0}, {1}, Canada", town, region.Trim());
            return string.IsNullOrWhiteSpace(region) ? Loc.T("Canada") : Loc.F("{0}, Canada", region);
        }
        return town is null ? e.Name : $"{town}, {e.Name}";
    }

    /// <summary>Place, then distance when known: "London, ON, Canada · 1,550 mi".</summary>
    public static string Where(Station s, DistanceUnit unit) =>
        s.DistanceKm is { } km ? $"{Place(s)} · {Distance(km, unit)}" : Place(s);

    /// <summary>The "Where" column of the Operate tables: the place only, as <see cref="Place(EntityMatch?, string?, string?)"/>.</summary>
    public static string Place(Station s) => Place(s.Entity, s.Region, s.City);

    /// <summary>The "Distance" column: "1,550 mi" or "2,494 km", or empty when the station's grid is not known.</summary>
    public static string Distance(Station s, DistanceUnit unit) => s.DistanceKm is { } km ? Distance(km, unit) : string.Empty;
}
