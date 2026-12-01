// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Ft8Client.Core;
using Ft8Client.Core.Bands;
using Ft8Client.Core.Geo;
using Ft8Client.Core.Logbook;
using Ft8Client.Core.Messages;
using Ft8Client.Core.Pota;
using Ft8Client.Core.Ranking;
using Ft8Client.App.Localization;

namespace Ft8Client.App.ViewModels;

/// <summary>One row of Next in line or Already worked.</summary>
public sealed partial class StationRowViewModel : ObservableObject
{
    /// <summary>Builds a row.</summary>
    /// <param name="r">The ranked station.</param>
    /// <param name="rank">Rank from 1.</param>
    /// <param name="units">Distance units.</param>
    /// <param name="nowUtc">Now.</param>
    /// <param name="last">The most recent log contact with this call on any band or mode, if any.</param>
    /// <param name="contacts">How many log contacts there are with this call.</param>
    /// <param name="mostWantedRank">The station's entity on Club Log's most-wanted list, if known; shown for new countries.</param>
    /// <param name="whyTip">Tooltip for Why: for a new band, the bands the country is already in the log on.</param>
    /// <param name="park">The park the station is activating (POTA), shown under Why; display only.</param>
    /// <param name="dxpedition">The announced DXpedition the station is (NG3K), shown under Why; display only.</param>
    /// <param name="band">The band heard on ("20m"), so a new band reads "New DXCC 20 m".</param>
    /// <param name="spot">The station's newest DX cluster spot on this band, shown under Why; display only.</param>
    public StationRowViewModel(RankedStation r, int rank, DistanceUnit units, DateTime nowUtc, LogContact? last = null, int contacts = 0,
                               int? mostWantedRank = null, string whyTip = "", ParkInfo? park = null, Core.Dxpeditions.Dxpedition? dxpedition = null,
                               string? band = null, Core.Cluster.ClusterSpot? spot = null)
    {
        Spotted = Core.Cluster.ClusterText.Why(spot, nowUtc);
        SpottedTip = Core.Cluster.ClusterText.Details(spot, nowUtc);
        Dxpedition = Core.Dxpeditions.DxpeditionText.Why(dxpedition);
        DxpeditionTip = Core.Dxpeditions.DxpeditionText.Details(dxpedition, nowUtc);
        Park = PotaText.Why(park);
        ParkTip = PotaText.Tip(park);
        ParkKind = park is { NewPark: true } ? TextKind.Accent : TextKind.Secondary;
        if (r.Need.Tag == NeedTag.NewCountry && mostWantedRank is { } mw)
        {
            RarityLevel = Rarity.Level(mw);
            RarityTip = Rarity.Describe(mw);
        }
        LastWorked = last is null ? Loc.T("Never") : StationText.LastWorked(last, nowUtc);
        LastWorkedTip = last is null ? Loc.T("Not in your log yet") : LastWorkedText(last, contacts);
        Source = r;
        Rank = rank;
        Call = r.Station.Call;
        Where = StationText.Where(r.Station, units);
        Place = StationText.Place(r.Station);
        Distance = StationText.Distance(r.Station, units);
        // In a contest the Why column says what the contact is worth to the score: a new multiplier, or a dupe.
        Why = r.ContestTag ?? StationText.Why(r.Need.Tag, r.Station.Grid, band);
        WhyTip = r.ContestDupe ? Loc.T("Already worked in this contest on this band: it would not score again")
            : string.IsNullOrEmpty(whyTip) ? null : whyTip;
        WhyKind = r.ContestDupe ? TextKind.Secondary : r.ContestTag is not null ? TextKind.Success : KindOf(r.Need.Tag);
        DoingNow = StationText.DoingNow(r.Station);
        HearsYou = StationText.Hears(r.Hears);
        Db = Report.Format(r.Station.LastSnr);
        Chance = StationText.Chance(r.Chance);
        ChanceReason = StationText.ChanceReason(r.Hears);
        ChanceBold = r.Chance == Core.Ranking.Chance.Good;
        History = r.Station.SnrHistory;
        HistoryTip = HistoryText(r.Station.SnrHistory);
        _heardEndUtc = r.Station.LastHeardEndUtc;
        Refresh(nowUtc);
        CallText = r.CallingMe ? Loc.T("Answer") : Loc.T("Call");
        IsFox = r.Station.RunsFox;
    }

    /// <summary>SNR in the station's last few own slots, oldest first, for the sparkline.</summary>
    public IReadOnlyList<int?> History { get; }

    /// <summary>The sparkline in words: "Last 6 slots: -12, -10, missed, -8 dB".</summary>
    public string HistoryTip { get; }

    /// <summary>The sparkline in words.</summary>
    public static string HistoryText(IReadOnlyList<int?> history) =>
        history.Count == 0 ? Loc.T("No signal history yet")
            : Loc.F("Last {0} slots: {1} dB", history.Count, string.Join(", ", history.Select(h => h is { } v ? Report.Format(v) : Loc.T("missed"))));

    /// <summary>"Today · 20 m", "2026-10-03 · 40 m" (any band or mode), or "Never".</summary>
    public string LastWorked { get; }

    /// <summary>Tooltip for <see cref="LastWorked"/>: contact count, exact time, band, mode and confirmation.</summary>
    public string LastWorkedTip { get; }

    /// <summary>"2 contacts in your log. Last: 2026-10-03 18:05 UTC on 20 m FT8, confirmed".</summary>
    public static string LastWorkedText(LogContact last, int contacts) =>
        (contacts == 1
            ? Loc.F("1 contact in your log. Last: {0} UTC on {1} {2}", last.DateUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), BandPlan.Display(last.Band), last.ModeKey)
            : Loc.F("{0} contacts in your log. Last: {1} UTC on {2} {3}", contacts, last.DateUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), BandPlan.Display(last.Band), last.ModeKey)) +
        (last.Confirmed ? Loc.T(", confirmed") : string.Empty);

    /// <summary>"Answer" for a station calling me (the button answers it from Waiting for you), otherwise "Call".</summary>
    public string CallText { get; }

    /// <summary>The ranked station.</summary>
    public RankedStation Source { get; }

    /// <summary>True for a Fox (Fox/Hound DXpedition): the row carries the Fox tag, and Call works it the Hound way.</summary>
    public bool IsFox { get; }

    /// <summary>The Fox tag text.</summary>
    public string FoxTag => StationText.FoxTagFor(Source.Station);

    /// <summary>The Fox tag tooltip.</summary>
    public string FoxTip => StationText.FoxTipFor(Source.Station);

    /// <summary>Rank from 1.</summary>
    public int Rank { get; }

    /// <summary>Call.</summary>
    public string Call { get; }

    /// <summary>Place and distance; updated in place when a lookup arrives between re-ranks.</summary>
    [ObservableProperty]
    public partial string Where { get; private set; }

    /// <summary>The place alone, for the Where column; updated with <see cref="Where"/>.</summary>
    [ObservableProperty]
    public partial string Place { get; private set; }

    /// <summary>The distance alone ("1,550 mi"), for the Distance column, or empty when not known; updated with <see cref="Where"/>.</summary>
    [ObservableProperty]
    public partial string Distance { get; private set; }

    /// <summary>Shows the latest place for the station (a QRZ lookup may have filled in its city and state).</summary>
    public void UpdatePlace(Core.Stations.Station s, DistanceUnit units)
    {
        Where = StationText.Where(s, units);
        Place = StationText.Place(s);
        Distance = StationText.Distance(s, units);
        // A held list keeps its rows, but the age counts from the station's newest decode.
        if (s.LastHeardEndUtc > _heardEndUtc) _heardEndUtc = s.LastHeardEndUtc;
    }

    private DateTime _heardEndUtc;

    /// <summary>Need tag text, with the grid for a new grid: "New grid DO62".</summary>
    public string Why { get; }

    /// <summary>Tooltip for <see cref="Why"/>, or null for none.</summary>
    public string? WhyTip { get; }

    /// <summary>Need tag colour.</summary>
    public TextKind WhyKind { get; }

    /// <summary>The DXpedition line under Why: "DXpedition · Solomon Is", or blank.</summary>
    public string Dxpedition { get; }

    /// <summary>Tooltip for <see cref="Dxpedition"/>: call, dates, QSL route and notes.</summary>
    public string DxpeditionTip { get; }

    /// <summary>The DXpedition line is shown.</summary>
    public bool HasDxpedition => Dxpedition.Length > 0;

    /// <summary>DXpedition line colour.</summary>
    public TextKind DxpeditionKind => TextKind.Accent;

    /// <summary>The park line under Why: "New park US-1234", "Park US-1234", "POTA", or blank.</summary>
    public string Park { get; }

    /// <summary>Tooltip for <see cref="Park"/>: park name and location.</summary>
    public string ParkTip { get; }

    /// <summary>The park line is shown.</summary>
    public bool HasPark => Park.Length > 0;

    /// <summary>The DX cluster line under Why: "Spotted 4 min ago", or blank.</summary>
    public string Spotted { get; }

    /// <summary>Tooltip for <see cref="Spotted"/>: "Spotted 4 min ago on 15 m by DL1ABC · FT8 -12 dB".</summary>
    public string SpottedTip { get; }

    /// <summary>The DX cluster line is shown.</summary>
    public bool HasSpotted => Spotted.Length > 0;

    /// <summary>Park line colour: accent for a new park, secondary otherwise.</summary>
    public TextKind ParkKind { get; }

    /// <summary>Rarity meter, 1 to 5, for a new country on Club Log's most-wanted list; 0 hides it.</summary>
    public int RarityLevel { get; }

    /// <summary>"Rare: #61 on Club Log's most-wanted list", or blank.</summary>
    public string RarityTip { get; } = string.Empty;

    /// <summary>The rarity meter is shown.</summary>
    public bool HasRarity => RarityLevel > 0;

    /// <summary>True for a bold need tag (new country, band, grid).</summary>
    public bool WhyBold => WhyKind is TextKind.Accent or TextKind.Caution;

    /// <summary>Doing now.</summary>
    public string DoingNow { get; }

    /// <summary>How long since the station was last decoded: "45 seconds ago".</summary>
    [ObservableProperty]
    public partial string LastHeard { get; private set; } = string.Empty;

    /// <summary>Hears you (the phone remote shows it; the desk shows <see cref="ChanceReason"/>).</summary>
    public string HearsYou { get; }

    /// <summary>What the chance is based on, beside it: "hears you at -07", "no reports yet".</summary>
    public string ChanceReason { get; }

    /// <summary>SNR at my station.</summary>
    public string Db { get; }

    /// <summary>Chance.</summary>
    public string Chance { get; }

    /// <summary>Good is bold.</summary>
    public bool ChanceBold { get; }

    /// <summary>The keyboard and click cursor (Enter calls it, its details open under it). Not the station in contact.</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>The station's details strip is open under this row.</summary>
    [ObservableProperty]
    public partial bool DetailsOpen { get; set; }

    /// <summary>The station I am in a contact with right now.</summary>
    [ObservableProperty]
    public partial bool IsInContact { get; set; }

    /// <summary>Other stations calling this one right now: "3 calling", or blank. Updated every snapshot.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCallers))]
    public partial string Callers { get; private set; } = string.Empty;

    /// <summary>Who is calling, strongest first, with their reports at my station.</summary>
    [ObservableProperty]
    public partial string CallersTip { get; private set; } = string.Empty;

    /// <summary>The callers marker is shown.</summary>
    public bool HasCallers => Callers.Length > 0;

    /// <summary>Shows the current pileup on this station (from my own decodes), or clears it.</summary>
    public void UpdateCallers(Core.Pileups.Pileup? p)
    {
        Callers = Core.Pileups.PileupText.RowBadge(p);
        CallersTip = Core.Pileups.PileupText.RowTip(p);
    }

    /// <summary>Updates the age text. Called on every timer tick so a held list does not show a stale age.</summary>
    public void Refresh(DateTime nowUtc) => LastHeard = StationText.Ago(nowUtc - _heardEndUtc);

    /// <summary>Colour for a need tag.</summary>
    public static TextKind KindOf(NeedTag t) => t switch
    {
        NeedTag.NewCountry => TextKind.Caution,
        NeedTag.NewBand or NeedTag.NewGrid => TextKind.Accent,
        NeedTag.Worked => TextKind.Secondary,
        _ => TextKind.Normal,
    };
}
