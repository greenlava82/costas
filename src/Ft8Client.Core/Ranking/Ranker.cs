// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core.Localization;
using Ft8Client.Core.Logbook;
using Ft8Client.Core.Stations;

namespace Ft8Client.Core.Ranking;

/// <summary>
/// Orders stations into "Next in line", "Watching" and "Already worked". A pure function of its input.
/// See docs/04-domain-logic.md, section 6.
/// </summary>
public static class Ranker
{
    /// <summary>Ranks the stations.</summary>
    public static RankResult Rank(RankInput input)
    {
        var line = new List<RankedStation>();
        var watching = new List<RankedStation>();
        var worked = new List<RankedStation>();
        var callingMe = new List<RankedStation>();
        var settings = input.Settings;

        foreach (var s in input.Stations)
        {
            var need = input.Log.Need(s.Call, s.EntityKey, s.Grid, input.Band, input.ModeKey, settings.TierOrder, settings.ConfirmedOnly,
                settings.CallWorkedSince(input.NowUtc));
            var hears = input.HearsMe?.For(s, input.NowUtc) ?? HearsYou.Unavailable;
            var chance = HearsMe.ChanceOf(hears, s.LastSnr);
            var reason = NotCallableReason(s, input);
            var dupe = input.Contest?.IsDupe(s.Call) == true;
            var mult = input.Contest is { } ct && !dupe ? ct.NewMult(s) : null;
            var ranked = new RankedStation(s, need, hears, chance, reason is null, reason)
            {
                UsesLotw = input.Lotw?.IsUser(s.Call, input.NowUtc) == true,
                NewPark = settings.PreferNewParks && input.Parks?.Match(s.Call, input.Band, s.CqModifier) is { NewPark: true },
                ContestDupe = dupe,
                ContestTag = dupe ? Loc.T("Dupe") : mult is null ? null : Loc.F("New mult · {0}", mult),
            };

            if (s.State == StationState.CallingMe && s.HeardInLastOwnSlot) callingMe.Add(ranked);

            // In a contest only a dupe is already worked: a station worked before the contest counts again.
            if (input.Contest is not null ? dupe : need.Tag == NeedTag.Worked && !ranked.NewPark)
            {
                worked.Add(ranked);
                continue;
            }
            if (reason is not null)
            {
                watching.Add(ranked);
                continue;
            }
            if (settings.SkipLongShots && chance == Chance.LongShot && s.State != StationState.CallingMe)
            {
                watching.Add(ranked with { Callable = false, Reason = new WatchReason(WatchReasonKind.LongShot) });
                continue;
            }
            line.Add(ranked);
        }

        line.Sort((a, b) => CompareLine(a, b, settings));
        worked.Sort((a, b) => CompareLine(a, b, settings));
        watching.Sort((a, b) =>
        {
            var c = a.Need.Tier.CompareTo(b.Need.Tier);
            if (c != 0) return c;
            c = b.Station.LastHeardUtc.CompareTo(a.Station.LastHeardUtc);
            return c != 0 ? c : string.CompareOrdinal(a.Station.Call, b.Station.Call);
        });
        callingMe.Sort((a, b) => a.Station.LastHeardUtc.CompareTo(b.Station.LastHeardUtc) is var c && c != 0 ? c : string.CompareOrdinal(a.Station.Call, b.Station.Call));
        return new RankResult(line, watching, worked, callingMe);
    }

    /// <summary>Null when the station is callable now; otherwise why not.</summary>
    public static WatchReason? NotCallableReason(Station s, RankInput input)
    {
        if (s.Call.StartsWith('<')) return new WatchReason(WatchReasonKind.Unresolved);
        // A Fox is always working Hounds, so it is never "in a contact" to a Hound: calling it starts a Hound contact.
        if (s.RunsFox && s.HeardInLastOwnSlot) return null;
        if (!s.HeardInLastOwnSlot)
        {
            // A CQ caller missed in a slot or two is usually still calling (a fade or a busy slot): keep it listed
            // for the operator's chosen time unless it was heard working someone since.
            if (KeptCqCaller(s, input)) return CqReason(s, input);
            return s.JustFinished && s.State != StationState.Quiet
                ? new WatchReason(WatchReasonKind.JustFinished, s.Partner, s.LastHeardEndUtc)
                : new WatchReason(WatchReasonKind.WentQuiet, null, s.LastHeardEndUtc);
        }
        switch (s.State)
        {
            case StationState.CallingMe:
                return null;
            case StationState.CallingCq:
                return CqReason(s, input);
            case StationState.Finishing:
                return input.Settings.OnlyCallingCq ? new WatchReason(WatchReasonKind.Finishing, s.Partner) : null;
            case StationState.InContact:
                return new WatchReason(WatchReasonKind.InContact, s.Partner);
            default:
                return new WatchReason(WatchReasonKind.WentQuiet, null, s.LastHeardEndUtc);
        }
    }

    /// <summary>
    /// True for a station not decoded in its latest own slot whose latest message was a CQ, last heard within the
    /// operator's <see cref="RankingSettings.KeepCqCallers"/>.
    /// </summary>
    public static bool KeptCqCaller(Station s, RankInput input) =>
        !s.HeardInLastOwnSlot && s.LastCalledCq && input.Settings.KeepCqCallers > TimeSpan.Zero
        && input.NowUtc - s.LastHeardUtc <= input.Settings.KeepCqCallers;

    private static WatchReason? CqReason(Station s, RankInput input)
    {
        // Owner decision 2026-10-12: a contest CQ wants an exchange the standard contact cannot send, so it is not callable,
        // unless that contest is the one being run (owner decision 2026-11-07).
        if (input.Contest is { } c && c.Info.Matches(s.CqModifier)) return null;
        if (CqModifierRule.IsContest(s.CqModifier)) return new WatchReason(WatchReasonKind.Contest, Modifier: s.CqModifier);
        return CqModifierRule.Allows(s.CqModifier, input.MyEntity, s.EntityKey, input.Countries)
            ? null
            : new WatchReason(WatchReasonKind.NotCallingYou, Modifier: s.CqModifier);
    }

    private static int CompareLine(RankedStation a, RankedStation b, RankingSettings settings)
    {
        // Stations heard in the most recent slot first, so the top row can be called at once; within a slot the usual
        // order (owner decision 2026-11-24, issue #200).
        var c = b.Station.LastHeardUtc.CompareTo(a.Station.LastHeardUtc);
        if (c != 0) return c;
        c = LineBucket(a).CompareTo(LineBucket(b));
        if (c != 0) return c;
        c = (b.ContestTag is not null).CompareTo(a.ContestTag is not null); // in a contest, a new multiplier first
        if (c != 0) return c;
        c = a.Need.Tier.CompareTo(b.Need.Tier);
        if (c != 0) return c;
        c = b.CallingMe.CompareTo(a.CallingMe);
        if (c != 0) return c;
        // Stations heard in their latest slot come before CQ callers kept on after a missed slot.
        c = b.Station.HeardInLastOwnSlot.CompareTo(a.Station.HeardInLastOwnSlot);
        if (c != 0) return c;
        if (settings.PreferHearsMe)
        {
            c = a.Chance.CompareTo(b.Chance);
            if (c != 0) return c;
        }
        // Counting only confirmed contacts, a LoTW user is the one likely to confirm.
        if (settings.ConfirmedOnly)
        {
            c = b.UsesLotw.CompareTo(a.UsesLotw);
            if (c != 0) return c;
        }
        if (settings.PreferHearsMe)
        {
            c = ReportKey(b).CompareTo(ReportKey(a));
            if (c != 0) return c;
        }
        c = b.Station.LastSnr.CompareTo(a.Station.LastSnr);
        return c != 0 ? c : string.CompareOrdinal(a.Station.Call, b.Station.Call);
    }

    // The first tier (a new country by default) leads, then activators at new parks, then everyone else by tier.
    private static int LineBucket(RankedStation r) => r.Need.Tier == 1 ? 0 : r.NewPark ? 1 : 2;

    private static int ReportKey(RankedStation r) => r.Hears.HasReport ? r.Hears.Snr ?? -99 : -1000;
}
