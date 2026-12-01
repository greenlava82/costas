// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Ft8Client.App.Engine;
using Ft8Client.Core;
using Ft8Client.Core.Contacts;
using Ft8Client.Core.Geo;
using Ft8Client.Core.Logbook;
using Ft8Client.Core.Messages;
using Ft8Client.Core.Ranking;
using Ft8Client.Core.Stations;
using Ft8Client.App.Localization;

namespace Ft8Client.App.ViewModels;

/// <summary>
/// The heard-here map on the Operate view: who I am hearing (and, optionally, who hears me) on a map, with choices for
/// the projection, which stations to show and what the colour means. Also the band activity chart under it.
/// </summary>
public sealed partial class HeardMapViewModel : ObservableObject
{
    /// <summary>How far back a station counts as on the map.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    /// <summary>View choices.</summary>
    public static IReadOnlyList<string> Views { get; } = ["Around me", "World"];

    /// <summary>Show choices.</summary>
    public static IReadOnlyList<string> Shows { get; } = ["Everyone heard", "Needed only", "Calling CQ"];

    /// <summary>Colour choices.</summary>
    public static IReadOnlyList<string> Colours { get; } = ["Need", "Signal", "Last heard"];

    private SessionSnapshot? _snap;
    private DateTime _now;

    /// <summary>Country file, for placing reporters with no grid.</summary>
    public CountryFile? Countries { get; set; }

    /// <summary>Distance units.</summary>
    [ObservableProperty]
    public partial DistanceUnit Units { get; set; } = DistanceUnit.Miles;

    /// <summary>Raised when a choice changes, so it can be saved.</summary>
    public event Action? ChoicesChanged;

    /// <summary>Selected view.</summary>
    [ObservableProperty]
    public partial string View { get; set; } = "Around me";

    /// <summary>Selected stations to show.</summary>
    [ObservableProperty]
    public partial string Show { get; set; } = "Everyone heard";

    /// <summary>What colour means.</summary>
    [ObservableProperty]
    public partial string Colour { get; set; } = "Need";

    /// <summary>Also show stations that heard me.</summary>
    [ObservableProperty]
    public partial bool HearsMe { get; set; } = true;

    /// <summary>Shade night on the world view.</summary>
    [ObservableProperty]
    public partial bool DayNight { get; set; } = true;

    /// <summary>True for the flat world map.</summary>
    public bool World => View == "World";

    /// <summary>Points to draw.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<MapPoint> Points { get; set; } = [];

    /// <summary>My position.</summary>
    [ObservableProperty]
    public partial LatLon? Centre { get; set; }

    /// <summary>The active contact, independent of the map filters.</summary>
    [ObservableProperty]
    public partial MapPoint? ContactPoint { get; set; }

    /// <summary>Now, for the night shading and the activity chart.</summary>
    [ObservableProperty]
    public partial DateTime NowUtc { get; set; }

    /// <summary>"32 stations heard · 7 hear you".</summary>
    [ObservableProperty]
    public partial string Headline { get; set; } = string.Empty;

    /// <summary>Note under the map when it cannot be centred on me.</summary>
    [ObservableProperty]
    public partial string Notice { get; set; } = string.Empty;

    /// <summary>Legend lines.</summary>
    public ObservableCollection<LegendItem> Legend { get; } = [];

    /// <summary>Per-slot activity for the chart.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<SlotActivity> Activity { get; set; } = [];

    /// <summary>"Busier than half an hour ago" and similar.</summary>
    [ObservableProperty]
    public partial string ActivityText { get; set; } = string.Empty;

    /// <summary>The legend for the grey bars: decodes per slot, or in PSK and RTTY stations read per three minutes.</summary>
    [ObservableProperty]
    public partial string ActivityLegend { get; set; } = Loc.T("Decodes per slot");

    /// <summary>Applies a snapshot. UI thread.</summary>
    public void Apply(SessionSnapshot s, DateTime nowUtc)
    {
        _snap = s;
        _now = nowUtc;
        Rebuild();
    }

    partial void OnViewChanged(string value)
    {
        OnPropertyChanged(nameof(World));
        Changed();
    }

    partial void OnShowChanged(string value) => Changed();

    partial void OnColourChanged(string value) => Changed();

    partial void OnHearsMeChanged(bool value) => Changed();

    partial void OnDayNightChanged(bool value) => Changed();

    private void Changed()
    {
        Rebuild();
        ChoicesChanged?.Invoke();
    }

    private void Rebuild()
    {
        if (_snap is not { } s) return;
        NowUtc = _now;
        Centre = Grid.ToLatLon(s.MyGrid);
        ContactPoint = null;
        if (s.Contact is { Outcome: ContactOutcome.InProgress } contact)
        {
            var station = s.Stations.FirstOrDefault(x => Callsign.EqualsCall(x.Call, contact.DxCall))
                ?? s.Rank.Line.Concat(s.Rank.Watching).Concat(s.Rank.Worked)
                    .Select(x => x.Station).FirstOrDefault(x => Callsign.EqualsCall(x.Call, contact.DxCall));
            var position = Grid.ToLatLon(contact.DxGrid) ?? Grid.ToLatLon(station?.Grid)
                ?? station?.Entity?.Position ?? Countries?.Lookup(contact.DxCall)?.Position;
            if (position is { } at)
                ContactPoint = new MapPoint(at, contact.DxCall, Loc.F("Calling {0}", contact.DxCall), TextKind.Critical, 6, 1, false);
        }
        Notice = Centre is null ? Loc.T("Set your grid in Settings to centre the map on you.") : string.Empty;

        var all = s.Rank.Line.Concat(s.Rank.Watching).Concat(s.Rank.Worked);
        var heard = BuildHeard(all, _now, Show, Colour, Units, s.Band);
        var hears = HearsMe ? BuildHearsMe(s.Reports, Countries, _now) : [];
        // Rings underneath, so a station that hears me and that I hear shows as a dot inside a ring.
        Points = [.. hears, .. heard];
        Headline = (heard.Count == 1 ? Loc.T("1 station heard in the last 15 minutes") : Loc.F("{0} stations heard in the last 15 minutes", heard.Count))
                   + (HearsMe ? Loc.F(" · {0} heard you", hears.Count) : string.Empty);

        Legend.Clear();
        foreach (var item in LegendFor(Colour)) Legend.Add(item);
        if (HearsMe) Legend.Add(new LegendItem(TextKind.Success, Loc.T("Heard you (PSK Reporter)"), Ring: true));
        if (ContactPoint is not null) Legend.Add(new LegendItem(TextKind.Critical, Loc.T("You and your contact")));

        Activity = s.Activity;
        var slotted = ModeInfo.IsSlotted(s.Mode);
        ActivityText = ActivitySentence(s.Activity, _now, slotted);
        ActivityLegend = slotted ? Loc.T("Decodes per slot") : Loc.T("Stations per three minutes");
    }

    /// <summary>Dots for stations I heard in the window, filtered and coloured by the choices.</summary>
    public static IReadOnlyList<MapPoint> BuildHeard(IEnumerable<RankedStation> stations, DateTime nowUtc, string show, string colour, DistanceUnit units,
                                                     string? band = null)
    {
        var list = new List<MapPoint>();
        foreach (var r in stations)
        {
            var st = r.Station;
            var age = nowUtc - st.LastHeardEndUtc;
            if (age > Window) continue;
            var needed = r.Need.Tag != NeedTag.Worked;
            if (show == "Needed only" && !needed) continue;
            if (show == "Calling CQ" && st.State != StationState.CallingCq) continue;
            if ((Grid.ToLatLon(st.Grid) ?? st.Entity?.Position) is not { } pos) continue;

            var (kind, size, opacity) = colour switch
            {
                "Signal" => (TextKind.Accent, st.LastSnr >= -10 ? 6.0 : st.LastSnr >= -17 ? 4.5 : 3.5, st.LastSnr >= -10 ? 1.0 : st.LastSnr >= -17 ? 0.75 : 0.45),
                "Last heard" => (TextKind.Accent, 4.5, age <= TimeSpan.FromMinutes(1) ? 1.0 : age <= TimeSpan.FromMinutes(5) ? 0.6 : 0.3),
                _ => (needed ? StationRowViewModel.KindOf(r.Need.Tag) : TextKind.Secondary, needed ? 5.0 : 3.5, needed ? 1.0 : 0.55),
            };
            var tip = Loc.F("{0} · {1} · {2} · {3} · heard {4}", st.Call, StationText.Where(st, units), StationText.Need(r.Need.Tag, band), Report.Format(st.LastSnr), StationText.Ago(age));
            list.Add(new MapPoint(pos, st.Call, tip, kind, size, opacity, Ring: false));
        }
        return list;
    }

    /// <summary>Rings for stations that reported hearing me in the window, one per receiver (its best report).</summary>
    public static IReadOnlyList<MapPoint> BuildHearsMe(IEnumerable<ReceptionReport> reports, CountryFile? countries, DateTime nowUtc)
    {
        var list = new List<MapPoint>();
        foreach (var g in reports.Where(r => nowUtc - r.TimeUtc <= Window).GroupBy(r => Callsign.Normalize(r.ReceiverCall)))
        {
            var best = g.MaxBy(r => r.Snr)!;
            if ((Grid.ToLatLon(best.ReceiverGrid) ?? countries?.Lookup(g.Key)?.Position) is not { } pos) continue;
            var tip = Loc.F("{0} heard you at {1} · {2}", g.Key, Report.Format(best.Snr), StationText.Ago(nowUtc - g.Max(r => r.TimeUtc)));
            list.Add(new MapPoint(pos, g.Key, tip, TextKind.Success, 5.5, 0.9, Ring: true));
        }
        return list;
    }

    /// <summary>Legend for a colour choice.</summary>
    public static IReadOnlyList<LegendItem> LegendFor(string colour) => colour switch
    {
        "Signal" =>
        [
            new(TextKind.Accent, Loc.T("Strong, -10 dB or better")),
            new(TextKind.Accent, Loc.T("Fair, -11 to -17 dB"), Opacity: 0.75),
            new(TextKind.Accent, Loc.T("Weak, -18 dB or below"), Opacity: 0.45),
        ],
        "Last heard" =>
        [
            new(TextKind.Accent, Loc.T("In the last minute")),
            new(TextKind.Accent, Loc.T("1 to 5 minutes ago"), Opacity: 0.6),
            new(TextKind.Accent, Loc.T("5 to 15 minutes ago"), Opacity: 0.3),
        ],
        _ =>
        [
            new(TextKind.Caution, Loc.T("New DXCC")),
            new(TextKind.Accent, Loc.T("New band DXCC or new grid")),
            new(TextKind.Normal, Loc.T("New call")),
            new(TextKind.Secondary, Loc.T("Already worked"), Opacity: 0.55),
        ],
    };

    /// <summary>
    /// One line about the trend: the last 10 minutes against 30 to 40 minutes ago, by average decodes per slot, with the
    /// needed stations per slot. Decodes per slot are left out: the band summary already shows them. PSK and RTTY have no
    /// slots: each entry is three minutes of stations read (<paramref name="slotted"/> false).
    /// </summary>
    public static string ActivitySentence(IReadOnlyList<SlotActivity> activity, DateTime nowUtc, bool slotted = true)
    {
        var per = slotted ? Loc.T("slot") : Loc.T("three minutes");
        var recent = activity.Where(a => nowUtc - a.SlotStartUtc <= TimeSpan.FromMinutes(10)).ToList();
        var earlier = activity.Where(a => nowUtc - a.SlotStartUtc is var t && t > TimeSpan.FromMinutes(30) && t <= TimeSpan.FromMinutes(40)).ToList();
        if (recent.Count < 2) return slotted ? Loc.T("Band activity appears here as slots are decoded.") : Loc.T("Band activity appears here every three minutes, as stations are read.");
        var now = recent.Average(a => a.Decodes);
        var needed = recent.Average(a => a.Needed);
        var head = Math.Round(needed) == 1 ? Loc.F("About 1 needed station per {0}.", per) : Loc.F("About {0:0} needed stations per {1}.", Math.Round(needed), per);
        if (earlier.Count < 2) return head;
        var then = earlier.Average(a => a.Decodes);
        var change = then <= 0 ? (now > 0 ? 1 : 0) : (now - then) / then;
        var trend = change >= 0.25 ? Loc.T("Busier than half an hour ago.") : change <= -0.25 ? Loc.T("Quieter than half an hour ago.") : Loc.T("About as busy as half an hour ago.");
        return $"{head} {trend}";
    }
}
