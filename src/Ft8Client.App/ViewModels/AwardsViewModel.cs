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
using Ft8Client.App.Services;
using Ft8Client.Core.Awards;
using Ft8Client.Core.Bands;
using Ft8Client.Core.Geo;
using Ft8Client.Core.Logbook;
using Ft8Client.Core.Messages;
using Ft8Client.Core.Neighbours;
using Ft8Client.Core.Ranking;
using Ft8Client.App.Localization;

namespace Ft8Client.App.ViewModels;

/// <summary>
/// The Awards view: DXCC, 5-band DXCC, WAS, WAZ and VUCC progress from the log, and the countries still needed
/// with when the operator has heard each one.
/// </summary>
public sealed partial class AwardsViewModel : ObservableObject
{
    /// <summary>The scope that means "not worked on any band".</summary>
    public const string AnyBand = "Any band";

    private readonly Func<LogIndex> _log;
    private readonly CountryFile _countries;
    private readonly HeardHistoryService _history;
    private readonly Func<DateTime> _now;
    private AwardSummary? _summary;
    private bool _filling;
    private Core.Dxpeditions.DxpeditionCalendar _dxpeditions = Core.Dxpeditions.DxpeditionCalendar.Empty;

    /// <summary>The stations heard now and the band, for "Heard now" on the DXpeditions list. Set by the owner.</summary>
    public Func<(string Band, IReadOnlyList<Core.Stations.Station> Stations)>? HeardNow { get; init; }

    /// <summary>DXpeditions on the air now (NG3K), the new countries first.</summary>
    public ObservableCollection<DxpeditionRowViewModel> DxpeditionsOnAir { get; } = [];

    /// <summary>DXpeditions starting in the next two weeks.</summary>
    public ObservableCollection<DxpeditionRowViewModel> DxpeditionsSoon { get; } = [];

    /// <summary>"12 on the air · list from NG3K, read 07 Nov", or why there is none.</summary>
    [ObservableProperty]
    public partial string DxpeditionText { get; set; } = Loc.T("The DXpedition list has not been read yet.");

    /// <summary>The starting-soon heading is shown.</summary>
    [ObservableProperty]
    public partial bool HasDxpeditionsSoon { get; set; }

    /// <summary>Uses a new DXpedition list. UI thread.</summary>
    public void SetDxpeditions(Core.Dxpeditions.DxpeditionCalendar calendar)
    {
        _dxpeditions = calendar;
        FillDxpeditions();
    }

    private Core.Cluster.ClusterSpots _clusterSpots = Core.Cluster.ClusterSpots.Empty;
    private bool _clusterOn;

    /// <summary>The band and mode being worked, for the cluster list. Set by the owner.</summary>
    public Func<(string Band, Core.Mode Mode)>? Working { get; init; }

    /// <summary>The frequency table, for which cluster spots are of the mode being worked. Set by the owner.</summary>
    public Core.Bands.FrequencyTable? Frequencies { get; init; }

    /// <summary>Count a country as worked only when confirmed (the ranking setting). Set by the owner.</summary>
    public Func<bool>? ConfirmedOnly { get; init; }

    /// <summary>
    /// Changes band for a cluster row's Go to button (band, mode), through the same path as the band menu. Only an
    /// operator's click calls it. Set by the owner.
    /// </summary>
    public Action<string, Core.Mode>? GoToBand { get; init; }

    /// <summary>Needed stations spotted on the DX cluster in the mode being worked, new countries first.</summary>
    public ObservableCollection<ClusterSpotRowViewModel> ClusterSpots { get; } = [];

    /// <summary>"3 needed stations spotted in the last 30 minutes", or why there are none.</summary>
    [ObservableProperty]
    public partial string ClusterText { get; set; } = Loc.T("DX cluster spots are off. Settings > Who to call > DX cluster turns them on.");

    /// <summary>Uses new cluster spots; <paramref name="on"/> says whether the cluster is set up at all. UI thread.</summary>
    public void SetClusterSpots(Core.Cluster.ClusterSpots spots, bool on)
    {
        _clusterSpots = spots;
        _clusterOn = on;
        FillClusterSpots();
    }

    /// <summary>Fills the cluster list from the spots, the log and the band and mode being worked. UI thread.</summary>
    public void FillClusterSpots()
    {
        ClusterSpots.Clear();
        if (!_clusterOn)
        {
            ClusterText = Loc.T("DX cluster spots are off. Settings > Who to call > DX cluster turns them on.");
            return;
        }
        var now = _now();
        var (band, mode) = Working?.Invoke() ?? ("20m", Core.Mode.Ft8);
        var modeName = Core.Cluster.ClusterModeFilter.ModeName(mode);
        var needed = Frequencies is null ? []
            : Core.Cluster.ClusterNeeds.Find(_clusterSpots, _log(), _countries, mode, Frequencies, now, ConfirmedOnly?.Invoke() ?? false);
        foreach (var n in needed.Take(MaxClusterRows))
        {
            var here = string.Equals(n.Band, band, StringComparison.OrdinalIgnoreCase);
            ClusterSpots.Add(new ClusterSpotRowViewModel(n.Spot.DxCall, n.Entity.Name, StationText.Need(n.Need, n.Band), n.Need == NeedTag.NewCountry,
                Core.Cluster.ClusterText.Khz(n.Spot.FrequencyHz) + " · " + Core.Cluster.ClusterText.Details(n.Spot, now), n.Band,
                here ? string.Empty : Loc.F("Go to {0}", BandPlan.Display(n.Band))));
        }
        ClusterText = needed.Count == 0
            ? Loc.F("No needed {0} stations spotted in the last {1} minutes.", modeName, (int)Core.Cluster.ClusterSpots.MaxAge.TotalMinutes)
            : (needed.Count == 1
                ? Loc.F("1 needed {0} station spotted in the last {1} minutes", modeName, (int)Core.Cluster.ClusterSpots.MaxAge.TotalMinutes)
                : Loc.F("{0} needed {1} stations spotted in the last {2} minutes", needed.Count, modeName, (int)Core.Cluster.ClusterSpots.MaxAge.TotalMinutes))
              + (needed.Count > MaxClusterRows ? Loc.F("; the newest {0} are shown.", MaxClusterRows) : ".")
              + Loc.T(" Spots never change who is called; Go to only changes band.");
    }

    /// <summary>Most cluster rows shown.</summary>
    public const int MaxClusterRows = 12;

    /// <summary>Changes to the band of a cluster row (an operator's click). Nothing is sent and nobody is called.</summary>
    [RelayCommand]
    private void GoToCluster(ClusterSpotRowViewModel? row)
    {
        if (row is null || !row.CanGo || Working?.Invoke() is not { } w) return;
        GoToBand?.Invoke(row.Band, w.Mode);
    }

    /// <summary>Days ahead the starting-soon list looks.</summary>
    public const int SoonDays = 14;

    /// <summary>Fills the DXpeditions lists from the calendar, the log and what is heard now. UI thread.</summary>
    public void FillDxpeditions()
    {
        var now = _now();
        DxpeditionsOnAir.Clear();
        DxpeditionsSoon.Clear();
        if (_dxpeditions.Entries.Count == 0)
        {
            DxpeditionText = Loc.T("No DXpedition list yet. It comes from NG3K's announced DX operations (Settings > Who to call turns it on or off).");
            HasDxpeditionsSoon = false;
            return;
        }
        var missing = _summary?.Dxcc.Missing.Select(i => i.Key).ToHashSet(StringComparer.Ordinal) ?? [];
        var unconfirmed = _summary?.Dxcc.Unconfirmed.Select(i => i.Key).ToHashSet(StringComparer.Ordinal) ?? [];
        var heard = HeardNow?.Invoke();
        DxpeditionRowViewModel Row(Core.Dxpeditions.Dxpedition d)
        {
            var key = _countries.Lookup(d.Call)?.Entity.Key;
            var known = key is not null && _summary is not null && !_log().IsEmpty;
            var isNew = known && missing.Contains(key!);
            var need = !known ? string.Empty : isNew ? Loc.T("New DXCC") : unconfirmed.Contains(key!) ? Loc.T("Worked, not confirmed") : Loc.T("Worked");
            var station = heard?.Stations.Where(s => ReferenceEquals(_dxpeditions.Match(s.Call, now), d))
                .OrderByDescending(s => s.LastHeardEndUtc).FirstOrDefault();
            var heardText = station is null ? string.Empty
                : Loc.F("Heard now: {0} on {1}, {2} dB", station.Call, BandPlan.Display(heard!.Value.Band), Report.Format(station.LastSnr));
            var tip = (d.Qsl.Length > 0 ? "QSL " + d.Qsl + "\n" : string.Empty) + d.Info;
            return new DxpeditionRowViewModel(d.Call, d.Entity, Core.Dxpeditions.DxpeditionText.Dates(d, now) + " · " + Core.Dxpeditions.DxpeditionText.When(d, now) + (d.MentionsFt8 ? Loc.T(" · digital") : string.Empty),
                need, isNew, heardText, tip);
        }
        var onAir = _dxpeditions.OnAir(now).Select(Row)
            .OrderByDescending(r => r.IsHeard).ThenByDescending(r => r.NewCountry).ToList();
        foreach (var r in onAir) DxpeditionsOnAir.Add(r);
        foreach (var d in _dxpeditions.StartingSoon(now, SoonDays)) DxpeditionsSoon.Add(Row(d));
        HasDxpeditionsSoon = DxpeditionsSoon.Count > 0;
        var newCount = onAir.Count(r => r.NewCountry);
        DxpeditionText = Loc.F("{0} on the air", onAir.Count) + (newCount > 0 ? Loc.F(", {0} of them new DXCC for you", newCount) : string.Empty)
            + Loc.F(". From NG3K's announced DX operations, read {0} UTC. ", _dxpeditions.FetchedUtc.ToString("d MMM HH:mm", Loc.Culture))
            + Loc.T("Dates and calls are as announced; not every operation runs FT8.");
    }

    /// <summary>Creates the view model.</summary>
    /// <param name="log">The current log index.</param>
    /// <param name="countries">The country file.</param>
    /// <param name="history">Receive history from the decode journal.</param>
    /// <param name="now">UTC now.</param>
    /// <param name="dispatch">Runs an action on the UI thread.</param>
    public AwardsViewModel(Func<LogIndex> log, CountryFile countries, HeardHistoryService history, Func<DateTime> now, Action<Action> dispatch)
    {
        _log = log;
        _countries = countries;
        _history = history;
        _now = now;
        _history.Changed += () => dispatch(FillNeeded);
    }

    /// <summary>Mode choices: "All digital" (the default; PSK and RTTY count beside FT8 and FT4), "All modes", or one mode.</summary>
    public IReadOnlyList<string> ModeChoices { get; } = ModeGroups.Choices;

    /// <summary>The chosen mode; the cards and the needed list count only its contacts.</summary>
    [ObservableProperty]
    public partial string SelectedMode { get; set; } = ModeGroups.AllDigital;

    partial void OnSelectedModeChanged(string value) => Refresh();

    /// <summary>DXCC, WAS, WAZ and VUCC cards.</summary>
    public ObservableCollection<AwardCardViewModel> Cards { get; } = [];

    /// <summary>DXCC per band.</summary>
    public ObservableCollection<AwardBandRowViewModel> Bands { get; } = [];

    /// <summary>"2 of 5 bands have 100 countries confirmed (80, 40, 20, 15 and 10 m)."</summary>
    [ObservableProperty]
    public partial string FiveBandText { get; set; } = string.Empty;

    /// <summary>Scope choices for the needed list: "Any band", then each band in the table.</summary>
    public ObservableCollection<string> Scopes { get; } = [AnyBand];

    /// <summary>The chosen scope.</summary>
    [ObservableProperty]
    public partial string SelectedScope { get; set; } = AnyBand;

    /// <summary>Also list countries worked but not confirmed.</summary>
    [ObservableProperty]
    public partial bool IncludeUnconfirmed { get; set; }

    /// <summary>Countries still needed, the ones you hear first.</summary>
    public ObservableCollection<NeededCountryViewModel> Needed { get; } = [];

    /// <summary>"152 countries not worked on any band".</summary>
    [ObservableProperty]
    public partial string NeededText { get; set; } = string.Empty;

    /// <summary>Where the "when to look" hints come from, or that the journal is being read.</summary>
    [ObservableProperty]
    public partial string HistoryText { get; set; } = string.Empty;

    /// <summary>Shown when the log is empty.</summary>
    [ObservableProperty]
    public partial bool LogEmpty { get; set; }

    /// <summary>Recounts from the log, and re-reads the journal in the background when the cached history is old.</summary>
    public void Refresh()
    {
        var index = _log();
        LogEmpty = index.IsEmpty;
        var mode = SelectedMode;
        _summary = AwardBuilder.Build(Snapshot(index).Where(c => ModeGroups.Matches(mode, c.ModeKey)), _countries, index.Source);
        var s = _summary;

        Cards.Clear();
        Cards.Add(Card(s.Dxcc, Loc.T("Countries, any band"), "countries", listMissing: false));
        Cards.Add(Card(s.Was, Loc.T("Worked All States: the 50 US states"), "states", listMissing: true));
        Cards.Add(Card(s.Waz, Loc.T("Worked All Zones: the 40 CQ zones, from each call's prefix"), "zones", listMissing: true));
        if (s.Vucc is { } v) Cards.Add(Card(v, Loc.T("Grid squares on 6 m"), "grids", listMissing: false));

        Bands.Clear();
        foreach (var b in s.DxccByBand)
        {
            Bands.Add(new AwardBandRowViewModel(BandPlan.Display(b.Band!), N(b.Worked), N(b.Confirmed), Share(b.Confirmed, b.Goal),
                AwardBuilder.FiveBands.Contains(b.Band!) ? "5-band" : string.Empty));
        }
        FiveBandText = Loc.F("5-band DXCC: {0} of 5 bands have {1} countries confirmed", s.FiveBandConfirmed, AwardBuilder.DxccGoal)
            + (s.FiveBandWorked > s.FiveBandConfirmed ? Loc.F(", {0} have {1} worked.", s.FiveBandWorked, AwardBuilder.DxccGoal) : ".");

        _filling = true;
        var keep = SelectedScope;
        Scopes.Clear();
        Scopes.Add(AnyBand);
        foreach (var b in s.DxccByBand) Scopes.Add(BandPlan.Display(b.Band!));
        SelectedScope = Scopes.Contains(keep) ? keep : AnyBand;
        _filling = false;

        FillNeeded();
        FillDxpeditions();
        FillClusterSpots();
        _ = _history.RefreshIfOlderThan(HeardHistoryService.MaxAge);
    }

    partial void OnSelectedScopeChanged(string value)
    {
        if (!_filling) FillNeeded();
    }

    partial void OnIncludeUnconfirmedChanged(bool value) => FillNeeded();

    /// <summary>Fills the needed list for the scope, the countries heard most often first. UI thread.</summary>
    public void FillNeeded()
    {
        HistoryText = HistoryLine();
        if (_summary is null) return;
        var scope = SelectedScope == AnyBand ? null : SelectedScope.Replace(" ", string.Empty, StringComparison.Ordinal);
        var p = scope is null ? _summary.Dxcc : _summary.DxccByBand.FirstOrDefault(b => b.Band == scope) ?? _summary.Dxcc;
        var where = scope is null ? Loc.T("on any band") : Loc.F("on {0}", BandPlan.Display(scope));
        NeededText = (p.Missing.Count == 1 ? Loc.F("1 country not worked {0}", where) : Loc.F("{0} countries not worked {1}", p.Missing.Count, where))
            + (p.Unconfirmed.Count > 0 ? Loc.F(" · {0} worked, not confirmed", p.Unconfirmed.Count) : string.Empty);

        var items = p.Missing.Select(i => (Item: i, Status: Loc.T("not worked")))
            .Concat(IncludeUnconfirmed ? p.Unconfirmed.Select(i => (Item: i, Status: Loc.T("worked, not confirmed"))) : []);
        var rows = items.Select(x =>
            {
                var heard = _history.Current?.For(x.Item.Key);
                var continent = _countries.FindByKey(x.Item.Key)?.Continent;
                var detail = (continent is null ? string.Empty : NeighbourText.Continent(continent) + " · ") + x.Status;
                var when = _history.Describe(x.Item.Key) ?? Loc.T("Not heard in your decodes yet.");
                return (Times: heard?.Times ?? 0, Row: new NeededCountryViewModel(x.Item.Name, detail, when, heard is not null));
            })
            .OrderByDescending(r => r.Times).ThenBy(r => r.Row.Name, StringComparer.Ordinal)
            .Select(r => r.Row);
        Needed.Clear();
        foreach (var r in rows) Needed.Add(r);
    }

    // The session adds a just-logged contact to the index from its own thread; copy again if that happens mid-copy.
    private static List<LogContact> Snapshot(LogIndex index)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return index.Contacts.ToList();
            }
            catch (InvalidOperationException) when (attempt < 3)
            {
            }
        }
    }

    private string HistoryLine()
    {
        if (_history.Reading) return Loc.T("Reading your decode journal for when you hear each country…");
        if (_history.Error is { } e) return e;
        if (_history.Current is not { } h) return string.Empty;
        if (h.Countries == 0) return Loc.T("Your decode journal has no decodes yet, so there is nothing to say about when you hear each country.");
        var at = _history.ReadUtc is { } t ? t.ToString("HH:mm", CultureInfo.InvariantCulture) + " UTC" : string.Empty;
        return Loc.F("When you hear each country comes from {0} decodes in your journal, read at {1}. ", N((int)Math.Min(int.MaxValue, h.Decodes)), at)
            + Loc.T("A time is an hour in which you decoded that country on one band.");
    }

    private static AwardCardViewModel Card(AwardProgress p, string about, string noun, bool listMissing)
    {
        var headline = Loc.F("{0} worked · {1} confirmed", N(p.Worked), N(p.Confirmed));
        var goal = Loc.F("{0} confirmed for the award", p.Goal) + (p.Total is { } t ? Loc.F(" · {0} in all", t) : string.Empty) + (p.Reached ? Loc.T(" · reached") : string.Empty);
        string missing = string.Empty, tip = string.Empty, unconfirmed = string.Empty;
        if (listMissing && p.Total is not null)
        {
            if (p.Missing.Count > 0)
            {
                missing = Loc.F("Still needed ({0}): ", p.Missing.Count) + string.Join(", ", p.Missing.Select(ShortName));
                tip = string.Join("\n", p.Missing.Select(i => i.Name));
            }
            else missing = Loc.F("Every one of the {0} worked.", noun);
            if (p.Unconfirmed.Count > 0) unconfirmed = Loc.T("Worked, not confirmed yet: ") + string.Join(", ", p.Unconfirmed.Select(ShortName));
        }
        return new AwardCardViewModel(p.Title, about, headline, goal, Share(p.Confirmed, p.Goal), Share(p.Worked, p.Goal), missing, tip, unconfirmed);
    }

    // Zones are listed by number on the card ("23"); their full names are in the tooltip.
    private static string ShortName(AwardItem i) => i.Name.StartsWith("Zone ", StringComparison.Ordinal) ? i.Key : i.Name;

    private static double Share(int n, int goal) => goal <= 0 ? 0 : Math.Min(1.0, (double)n / goal);

    private static string N(int n) => n.ToString("N0", CultureInfo.InvariantCulture);
}
