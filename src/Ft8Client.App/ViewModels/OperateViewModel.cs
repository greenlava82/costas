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
using Ft8Client.App.Engine;
using Ft8Client.Core;
using Ft8Client.Core.Bands;
using Ft8Client.Core.Contacts;
using Ft8Client.Core.Geo;
using Ft8Client.Core.Logbook;
using Ft8Client.Core.Messages;
using Ft8Client.Core.Neighbours;
using Ft8Client.Core.Ranking;
using Ft8Client.Core.Stations;
using Ft8Client.Core.Time;
using Ft8Client.Data.Log;
using Ft8Client.App.Localization;

namespace Ft8Client.App.ViewModels;

/// <summary>The Operate view: band summary or contact on top, the line, Watching, and the right column.</summary>
public sealed partial class OperateViewModel : ObservableObject
{
    /// <summary>Rows shown in Next in line before "and N more".</summary>
    public const int MaxLine = 12;

    /// <summary>Rows shown in Watching.</summary>
    public const int MaxWatching = 8;

    /// <summary>Rows shown in Repeats before "and N more".</summary>
    public const int MaxRepeats = 8;

    private readonly IOperateCommands _commands;
    private readonly Func<DateTime> _now;
    private readonly LineStabilizer<IReadOnlyList<RankedStation>> _line;
    private static readonly TimeSpan KeyboardRankEvery = TimeSpan.FromSeconds(3);
    private DateTime _lastKeyboardRank;
    private readonly LineStabilizer<IReadOnlyList<RankedStation>> _repeats;
    private (DateTime? Slot, bool Early)? _lastRanked;

    // What the snapshot's station list reflects: a slot's early pass, until that slot's full decode has been applied.
    private static (DateTime? Slot, bool Early) RankedKey(SessionSnapshot s) =>
        s.EarlyDecodedSlot is { } early && (s.LastDecodedSlot is not { } full || early > full) ? (early, true) : (s.LastDecodedSlot, false);
    private (string Band, Ft8Client.Core.Mode Mode) _lastRankedBand;
    private SessionSnapshot? _snap;
    private string? _inContact;

    /// <summary>Creates the view model.</summary>
    public OperateViewModel(IOperateCommands commands, Func<DateTime> now)
    {
        _commands = commands;
        _now = now;
        _line = new LineStabilizer<IReadOnlyList<RankedStation>>(now);
        _line.AppliedChanged += ApplyLine;
        _repeats = new LineStabilizer<IReadOnlyList<RankedStation>>(now);
        _repeats.AppliedChanged += ApplyRepeats;
        Keyboard = new KeyboardPanelViewModel(commands);
        ContestBar = new ContestBarViewModel(commands);
    }

    /// <summary>The PSK and RTTY conversation box, type-ahead line and macro keys.</summary>
    public KeyboardPanelViewModel Keyboard { get; }

    /// <summary>The contest bar.</summary>
    public ContestBarViewModel ContestBar { get; }

    /// <summary>RTTY: mark and space swapped (the Reverse switch beside the macro keys). Saved as the setting.</summary>
    [ObservableProperty]
    public partial bool RttyReverse { get; set; }

    /// <summary>Called when the operator flips Reverse.</summary>
    public Action<bool>? RttyReverseChanged { get; set; }

    private bool _applyingReverse;

    partial void OnRttyReverseChanged(bool value)
    {
        if (!_applyingReverse) RttyReverseChanged?.Invoke(value);
    }

    /// <summary>Shows the stored Reverse setting without saving it again.</summary>
    public void ShowRttyReverse(bool value)
    {
        _applyingReverse = true;
        RttyReverse = value;
        _applyingReverse = false;
    }

    /// <summary>PSK and RTTY: channels follow a drifting signal (the AFC switch beside the macro keys). Saved as the setting.</summary>
    [ObservableProperty]
    public partial bool KeyboardAfc { get; set; } = true;

    /// <summary>Called when the operator flips AFC.</summary>
    public Action<bool>? KeyboardAfcChanged { get; set; }

    partial void OnKeyboardAfcChanged(bool value)
    {
        if (!_applyingReverse) KeyboardAfcChanged?.Invoke(value);
    }

    /// <summary>Shows the stored AFC setting without saving it again.</summary>
    public void ShowKeyboardAfc(bool value)
    {
        _applyingReverse = true;
        KeyboardAfc = value;
        _applyingReverse = false;
    }

    /// <summary>The unit after the reports: dB in FT8 and FT4, none for an RST.</summary>
    [ObservableProperty]
    public partial string ReportUnit { get; set; } = "dB";

    /// <summary>Distance units.</summary>
    public DistanceUnit Units { get; set; } = DistanceUnit.Miles;

    /// <summary>Ranking settings, for the "How the line is ordered" sentence.</summary>
    public RankingSettings Ranking { get; set; } = new();

    /// <summary>Country file, for the reach card.</summary>
    public CountryFile? Countries { get; set; }

    /// <summary>Log index provider, for the reach card and details.</summary>
    public Func<LogIndex>? Log { get; set; }

    /// <summary>QRZ name provider.</summary>
    public Func<string, string?>? QrzName { get; set; }

    /// <summary>QRZ lookup data provider (held in memory; never goes to the network).</summary>
    public Func<string, CallsignCacheEntry?>? QrzLookup { get; set; }

    /// <summary>Opens or folds the Watching list.</summary>
    [RelayCommand]
    private void ToggleWatching() => WatchingOpened = !WatchingOpened;

    /// <summary>Line rows.</summary>
    public ObservableCollection<StationRowViewModel> Line { get; } = [];

    /// <summary>Watching rows.</summary>
    public ObservableCollection<WatchRowViewModel> Watching { get; } = [];

    /// <summary>True when Watching holds only new calls and grids, so it can fold to one line.</summary>
    [ObservableProperty]
    public partial bool WatchingCanFold { get; set; }

    /// <summary>True when the operator opened a folded Watching list; kept until they fold it again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WatchingFolded))]
    public partial bool WatchingOpened { get; set; }

    /// <summary>True while Watching shows its one-line summary instead of rows.</summary>
    public bool WatchingFolded => WatchingCanFold && !WatchingOpened;

    /// <summary>"12 needed stations busy: 11 new calls, 1 new grid".</summary>
    [ObservableProperty]
    public partial string WatchingSummaryText { get; set; } = string.Empty;

    /// <summary>Repeats: stations heard now that are already in the log on this band and mode.</summary>
    public ObservableCollection<RepeatRowViewModel> Repeats { get; } = [];

    /// <summary>Whether the Repeats card is shown (Settings › Who to call › Show Repeats).</summary>
    [ObservableProperty]
    public partial bool ShowRepeats { get; set; } = true;

    // Hiding Repeats closes a details strip open under one of its rows.
    partial void OnShowRepeatsChanged(bool value)
    {
        if (value || _repeatDetails is null) return;
        _repeatDetails = null;
        Details = null;
        MarkDetails();
    }

    /// <summary>Waiting for you.</summary>
    public ObservableCollection<WaitingRowViewModel> WaitingRows { get; } = [];

    /// <summary>Worked tonight (newest three).</summary>
    public ObservableCollection<TonightRowViewModel> TonightRows { get; } = [];

    /// <summary>Newest reports of my signal (three).</summary>
    public ObservableCollection<ReportRowViewModel> ReportRows { get; } = [];

    /// <summary>The heard-here map and band activity chart.</summary>
    public HeardMapViewModel Map { get; } = new();

    /// <summary>The band summary (idle top slot).</summary>
    [ObservableProperty]
    public partial SummaryViewModel? Summary { get; set; }

    /// <summary>Windows narrower than this get the compact layout.</summary>
    public const double CompactBelowWidth = 1280;

    /// <summary>Windows shorter than this get the compact layout (a 13-inch laptop gives about 720, a 1080p monitor about 1000).</summary>
    public const double CompactBelowHeight = 900;

    /// <summary>
    /// True when a window of this size (in device-independent pixels) gets the compact layout. Owner request 2026-11-16:
    /// the compact layout is for small screens only; big monitors keep the roomy layout from before 2026-11-14.
    /// </summary>
    public static bool IsCompactSize(double width, double height) =>
        width > 0 && height > 0 && (width < CompactBelowWidth || height < CompactBelowHeight);

    /// <summary>The layout choices in Settings › Appearance: automatic follows the window's size.</summary>
    public static IReadOnlyList<string> Layouts { get; } = ["automatic", "roomy", "compact"];

    /// <summary>The operator's layout choice (<c>Appearance.Layout</c>): automatic, roomy or compact.</summary>
    [ObservableProperty]
    public partial string Layout { get; set; } = "automatic";

    partial void OnLayoutChanged(string value) => UpdateCompact();

    private bool _smallWindow;

    /// <summary>Tells the view model its window's client size, for the automatic layout.</summary>
    public void FitWindow(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        _smallWindow = IsCompactSize(width, height);
        UpdateCompact();
    }

    private void UpdateCompact() => Compact = Layout switch
    {
        "compact" => true,
        "roomy" => false,
        _ => _smallWindow,
    };

    /// <summary>
    /// True on a small window: the idle contact card folds to one line with the band strip under it, and the side column
    /// is one card with tabs that folds to a rail. False on a big one: the full idle card with the band summary under it,
    /// and the side column's cards stacked. Follows <see cref="Layout"/>, and the window's size when that is automatic.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStrip), nameof(FoldIdleCard), nameof(ShowSummaryCard), nameof(ShowSideTabs), nameof(ShowSideRail))]
    public partial bool Compact { get; set; }

    /// <summary>True when the contact card folds to one line: compact layout, no contact.</summary>
    public bool FoldIdleCard => Compact && Panel.IsIdle;

    /// <summary>
    /// True when the full band summary card shows under the idle contact card: roomy layout, no contact, FT8 or FT4. In
    /// PSK and RTTY it folds to the one-line strip, so the conversation box and the station text have the room.
    /// </summary>
    public bool ShowSummaryCard => !Compact && !InContact && !Keyboard.Visible;

    /// <summary>The Doing now column's heading: in PSK and RTTY it holds what each station is sending.</summary>
    public string DoingNowHeader => Keyboard.Visible ? Loc.T("Sending now") : Loc.T("Doing now");

    /// <summary>True when the side column shows as one card with tabs: compact layout, not folded.</summary>
    public bool ShowSideTabs => Compact && !SideCollapsed;

    /// <summary>True when the side column is folded to its rail: compact layout only.</summary>
    public bool ShowSideRail => Compact && SideCollapsed;

    /// <summary>Side column tabs, in order.</summary>
    public const int BandTab = 0, HeardTab = 1, SignalTab = 2, SessionTab = 3;

    /// <summary>The side column tab showing: Band, Heard, Signal or Session. Starts on Heard, the map.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStrip))]
    public partial int SideTab { get; set; } = HeardTab;

    /// <summary>True when the side column is folded to a thin rail, so the call list has the full width.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStrip), nameof(ShowSideTabs), nameof(ShowSideRail))]
    public partial bool SideCollapsed { get; set; }

    /// <summary>
    /// True when the one-line band strip shows under the idle contact card, with no contact: in the compact layout when
    /// the full band summary is not already on screen in the side column's Band tab (nothing is shown twice), and in the
    /// roomy layout in PSK and RTTY, where it takes the place of the summary card.
    /// </summary>
    public bool ShowStrip => !InContact && Summary is not null && (Compact ? SideCollapsed || SideTab != BandTab : Keyboard.Visible);

    /// <summary>The block link in a station's details: "Block on 20 m".</summary>
    [ObservableProperty]
    public partial string BlockText { get; set; } = Loc.T("Block on this band");

    /// <summary>The band on the folded side column's rail: "20 m · 198 you need".</summary>
    [ObservableProperty]
    public partial string RailBand { get; set; } = Loc.T("Band");

    /// <summary>My signal on the folded side column's rail: "Your signal · 146 heard you".</summary>
    [ObservableProperty]
    public partial string RailSignal { get; set; } = Loc.T("Your signal");

    /// <summary>Opens the side column on a tab; the rail and the strip's More button use it.</summary>
    [RelayCommand]
    private void ShowSide(string tab)
    {
        SideTab = Math.Clamp(int.Parse(tab, System.Globalization.CultureInfo.InvariantCulture), BandTab, SessionTab);
        SideCollapsed = false;
    }

    /// <summary>Folds the side column to its rail, or opens it again.</summary>
    [RelayCommand]
    private void ToggleSide() => SideCollapsed = !SideCollapsed;

    /// <summary>The contact (top slot in a contact).</summary>
    [ObservableProperty]
    public partial ContactPanelViewModel? Contact { get; set; }

    /// <summary>True while the top slot shows a contact.</summary>
    public bool InContact => Contact is not null;

    /// <summary>What the contact card at the top shows: the contact, or the idle card when there is none.</summary>
    public ContactPanelViewModel Panel => Contact ?? (_snap switch
    {
        { CallingCq: true } s => CqCard(s.UnansweredCqs),
        { CqListening: true } => ContactPanelViewModel.CqListening,
        { AutoCall: true } => ContactPanelViewModel.IdleAutoCall,
        _ => ContactPanelViewModel.Idle,
    });

    private (int Count, ContactPanelViewModel Card)? _cqCard;

    // The idle CQ card, made again only when the count changes so the card is not rebuilt on every refresh.
    private ContactPanelViewModel CqCard(int unanswered)
    {
        if (_cqCard is not { } c || c.Count != unanswered) _cqCard = c = (unanswered, ContactPanelViewModel.CallingCq(unanswered));
        return c.Card;
    }

    /// <summary>Selected line row.</summary>
    [ObservableProperty]
    public partial StationRowViewModel? Selected { get; set; }

    /// <summary>"and N more" footer, or empty.</summary>
    [ObservableProperty]
    public partial string MoreText { get; set; } = string.Empty;

    /// <summary>Empty-state text for the line.</summary>
    [ObservableProperty]
    public partial bool LineEmpty { get; set; } = true;

    /// <summary>PSK and RTTY: the signals with no callsign yet, under Next in line; empty when none.</summary>
    [ObservableProperty]
    public partial string UnnamedText { get; set; } = string.Empty;

    /// <summary>"A signal without a callsign yet, at 1240 Hz", or "3 signals ... at 1240, 1500 and 1890 Hz"; empty for none.</summary>
    internal static string UnnamedSignalsText(IReadOnlyList<int> offsets)
    {
        if (offsets.Count == 0) return string.Empty;
        var hz = offsets.Select(o => o.ToString(CultureInfo.InvariantCulture)).ToList();
        var at = hz.Count == 1 ? hz[0] : string.Join(", ", hz.Take(hz.Count - 1)) + " and " + hz[^1];
        return hz.Count == 1 ? Loc.F("A signal without a callsign yet, at {0} Hz.", at) : Loc.F("{0} signals without a callsign yet, at {1} Hz.", hz.Count, at);
    }

    /// <summary>"List updated" pill.</summary>
    [ObservableProperty]
    public partial bool ListUpdated { get; set; }

    /// <summary>"Already in your log on 20 m".</summary>
    [ObservableProperty]
    public partial string RepeatsSubtitle { get; set; } = string.Empty;

    /// <summary>Empty-state text for Repeats, or empty when there are rows.</summary>
    [ObservableProperty]
    public partial string RepeatsEmptyText { get; set; } = string.Empty;

    /// <summary>"and N more" under Repeats, or empty.</summary>
    [ObservableProperty]
    public partial string RepeatsMoreText { get; set; } = string.Empty;

    /// <summary>Waiting title.</summary>
    [ObservableProperty]
    public partial string WaitingTitle { get; set; } = string.Empty;

    /// <summary>True when anyone is waiting.</summary>
    [ObservableProperty]
    public partial bool HasWaiting { get; set; }

    /// <summary>Signal card title.</summary>
    [ObservableProperty]
    public partial string SignalTitle { get; set; } = string.Empty;

    /// <summary>"PSK Reporter · live".</summary>
    [ObservableProperty]
    public partial string SignalSource { get; set; } = string.Empty;

    /// <summary>Headline.</summary>
    [ObservableProperty]
    public partial string SignalHeadline { get; set; } = string.Empty;

    /// <summary>Five-minute distinct receiver counts.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ReceptionBucket> SignalHistory { get; set; } = [];

    /// <summary>"USA 30 · Canada 2": the countries that heard me, most stations first.</summary>
    [ObservableProperty]
    public partial string SignalCountries { get; set; } = string.Empty;

    /// <summary>Every country that heard me, with its best report and farthest station.</summary>
    [ObservableProperty]
    public partial string SignalCountriesTip { get; set; } = string.Empty;

    /// <summary>Farthest.</summary>
    [ObservableProperty]
    public partial string SignalFarthest { get; set; } = "—";

    /// <summary>Best report.</summary>
    [ObservableProperty]
    public partial string SignalBest { get; set; } = "—";

    /// <summary>"7 dB weaker than stations near you into Europe.", or blank when there is not enough to compare.</summary>
    [ObservableProperty]
    public partial string SignalNeighbours { get; set; } = string.Empty;

    /// <summary>Worked tonight title.</summary>
    [ObservableProperty]
    public partial string TonightTitle { get; set; } = Loc.T("Worked this session · 0");

    /// <summary>Worked tonight subline.</summary>
    [ObservableProperty]
    public partial string TonightSubline { get; set; } = string.Empty;

    /// <summary>"Show all N in the log".</summary>
    [ObservableProperty]
    public partial string TonightLink { get; set; } = string.Empty;

    /// <summary>"Call CQ" or "Stop CQ", for the contact card.</summary>
    [ObservableProperty]
    public partial string CqText { get; set; } = Loc.T("Call CQ");


    /// <summary>True while Auto-call is calling down Next in line.</summary>
    [ObservableProperty]
    public partial bool AutoCallOn { get; set; }

    /// <summary>"Auto-call" or "Stop auto-call", for the contact card.</summary>
    [ObservableProperty]
    public partial string AutoCallText { get; set; } = Loc.T("Auto-call");

    /// <summary>The CQ modifiers in the picker beside Call CQ.</summary>
    public ObservableCollection<CqModifierChoice> CqModifiers { get; } = new(CqModifierChoice.All());

    /// <summary>The CQ modifier in use; picking another saves it.</summary>
    [ObservableProperty]
    public partial CqModifierChoice? SelectedCqModifier { get; set; }

    private bool _showingCqModifier;

    /// <summary>
    /// Shows the modifier from settings in the picker, adding it to the choices if it is not a common one; while a contest
    /// runs, shows the contest.
    /// </summary>
    public void ShowCqModifier(string modifier, Core.Contests.ContestId contest = Core.Contests.ContestId.None)
    {
        var m = modifier.Trim().ToUpperInvariant();
        if (contest != Core.Contests.ContestId.None)
        {
            if (SelectedCqModifier?.Contest == contest) return;
            _showingCqModifier = true;
            SelectedCqModifier = CqModifiers.FirstOrDefault(c => c.Contest == contest);
            _showingCqModifier = false;
            return;
        }
        if (SelectedCqModifier is { Contest: Core.Contests.ContestId.None, IsHeader: false } cur && cur.Modifier == m) return;
        var choice = CqModifiers.FirstOrDefault(c => c.Modifier == m && c is { Contest: Core.Contests.ContestId.None, IsHeader: false });
        if (choice is null)
        {
            choice = new CqModifierChoice(m);
            CqModifiers.Insert(CqModifiers.IndexOf(CqModifierChoice.ContestHeader), choice);
        }
        _showingCqModifier = true;
        SelectedCqModifier = choice;
        _showingCqModifier = false;
    }

    partial void OnSelectedCqModifierChanged(CqModifierChoice? value)
    {
        if (_showingCqModifier || value is null) return;
        if (value.IsHeader) return; // the heading cannot be picked; the next snapshot shows the real choice again
        if (value.Contest != Core.Contests.ContestId.None) _commands.SetContest(value.Contest);
        else _commands.SetCqModifier(value.Modifier);
    }

    /// <summary>True while transmitting.</summary>
    [ObservableProperty]
    public partial bool Transmitting { get; set; }

    /// <summary>"Transmitting" or "Receiving".</summary>
    [ObservableProperty]
    public partial string SlotLabel { get; set; } = Loc.T("Receiving");

    /// <summary>
    /// True when the slot readout on the contact card shows: always in FT8 and FT4; in PSK and RTTY only while sending
    /// or with text typed ahead (see <see cref="KeyboardPanelViewModel.ReadoutShown"/>).
    /// </summary>
    [ObservableProperty]
    public partial bool SlotReadoutShown { get; set; } = true;

    /// <summary>Seconds left in this slot: "9 s".</summary>
    [ObservableProperty]
    public partial string SlotLeft { get; set; } = string.Empty;

    /// <summary>The word after the countdown: "left", or for PSK and RTTY "characters left" or "characters ready".</summary>
    [ObservableProperty]
    public partial string SlotUnit { get; set; } = "left";

    /// <summary>Slot progress 0 to 1.</summary>
    [ObservableProperty]
    public partial double SlotProgress { get; set; }

    /// <summary>How the line is ordered.</summary>
    [ObservableProperty]
    public partial string OrderText { get; set; } = string.Empty;

    /// <summary>Club Log's most-wanted list for the rarity meter; <see cref="Core.Geo.MostWanted.None"/> until loaded.</summary>
    public Core.Geo.MostWanted MostWanted { get; set; } = Core.Geo.MostWanted.None;

    /// <summary>POTA spots and worked parks for the park line under Why (display only); empty until loaded or when off.</summary>
    public Core.Pota.PotaParks Parks { get; set; } = Core.Pota.PotaParks.Empty;

    /// <summary>Announced DXpeditions (NG3K), for the line under Why. Display only.</summary>
    public Core.Dxpeditions.DxpeditionCalendar Dxpeditions { get; set; } = Core.Dxpeditions.DxpeditionCalendar.Empty;

    /// <summary>DX cluster spots, for the Spotted line under Why and in station details. Display only.</summary>
    public Core.Cluster.ClusterSpots ClusterSpots { get; set; } = Core.Cluster.ClusterSpots.Empty;

    /// <summary>ARRL's list of LoTW users; <see cref="LotwUsers.None"/> until loaded.</summary>
    public LotwUsers Lotw { get; set; } = LotwUsers.None;

    /// <summary>The details strip under the selected row: the station shown, or null when it is closed.</summary>
    [ObservableProperty]
    public partial StationDetailsViewModel? Details { get; set; }

    partial void OnDetailsChanged(StationDetailsViewModel? value) => MarkDetails();

    // The row the last single click in Next in line went to (null: a details strip), for the double-click that follows.
    private StationRowViewModel? _firstClick;

    // The row (Next in line or Repeats) whose single click waits for the double-click time before its strip opens or folds.
    private object? _pendingClick;

    // Whether that waiting click opens a strip: it was on the call, or a strip was open (an open strip follows the click).
    private bool _pendingShowDetails;

    // The Repeats station whose details are open, or null when they belong to the selected line row. One strip is open
    // at a time, in one list or the other.
    private string? _repeatDetails;

    // Opens the strip under the selected line row or the clicked Repeats row only, and only while its details are loaded.
    private void MarkDetails()
    {
        foreach (var r in Line) r.DetailsOpen = _repeatDetails is null && r.IsSelected && Details is { } d && Callsign.EqualsCall(d.Call, r.Call);
        foreach (var r in Repeats)
            r.DetailsOpen = _repeatDetails is { } c && Callsign.EqualsCall(r.Call, c) && Details is { } d && Callsign.EqualsCall(d.Call, r.Call);
    }

    /// <summary>"Who you're calling": what is known about the station in the current contact; null outside a contact.</summary>
    [ObservableProperty]
    public partial StationDetailsViewModel? Calling { get; set; }

    /// <summary>The list stabiliser (for pointer events and tests).</summary>
    public LineStabilizer<IReadOnlyList<RankedStation>> Stabilizer => _line;

    /// <summary>Applies a snapshot. UI thread.</summary>
    public void Apply(SessionSnapshot s, IReadOnlyList<TonightRowViewModel> tonight, int tonightTotal)
    {
        _snap = s;
        _inContact = s.Contact is { Outcome: ContactOutcome.InProgress } c ? c.DxCall : null;
        var now = _now();
        CqText = s.CallingCq ? Loc.T("Stop CQ") : Loc.T("Call CQ");
        AutoCallOn = s.AutoCall;
        AutoCallText = s.AutoCall ? Loc.T("Stop auto-call") : Loc.T("Auto-call");
        Transmitting = s.Transmitting;
        Keyboard.Apply(s);
        ContestBar.Apply(s.Contest);
        ReportUnit = ModeInfo.IsSlotted(s.Mode) ? "dB" : string.Empty;
        UpdateSlot(now);

        // Re-rank only when a slot's early pass or full decode has arrived, or the band or mode changed (the old band's
        // stations, with Call buttons that no longer work, stayed until the next decode). A keyboard mode has no slots,
        // so it re-ranks every few seconds. The full decode after the early pass of the same slot does not reorder the
        // list: rows shown keep their order and new ones go in at their rank (PR #150, owner sign-off 2026-11-14).
        var bandMode = (s.Band, s.Mode);
        var keyboardDue = ModeInfo.IsKeyboard(s.Mode) && now - _lastKeyboardRank >= KeyboardRankEvery;
        var listKey = RankedKey(s);
        if (_lastRanked != listKey || _line.Applied is null || _lastRankedBand != bandMode || keyboardDue)
        {
            var newBand = _lastRankedBand != bandMode;
            var secondUpdate = !newBand && _lastRanked is { Early: true } before && !listKey.Early && before.Slot == listKey.Slot;
            _lastRanked = listKey;
            _lastKeyboardRank = now;
            _lastRankedBand = bandMode;
            var log = Log?.Invoke();
            var mode = ModeInfo.Name(s.Mode);
            var line = s.Rank.Line;
            var repeats = RepeatOrder(s.Rank.Worked, r => log?.CallConfirmed(r.Station.Call, s.Band, mode) ?? false);
            if (secondUpdate)
            {
                line = LineMerge.KeepOrder(_line.Pending ?? _line.Applied ?? [], line);
                repeats = LineMerge.KeepOrder(_repeats.Pending ?? _repeats.Applied ?? [], repeats);
            }
            _line.Offer(line);
            _repeats.Offer(repeats);
            // The old band's stations go at once, even with the pointer over the list: their Call buttons no longer work.
            if (newBand)
            {
                _line.ApplyPending();
                _repeats.ApplyPending();
            }
        }
        ListUpdated = _line.HasPending;
        MarkInContact();
        // Lookups arrive between re-ranks; show them now rather than at the next slot.
        var byCall = s.Stations.ToDictionary(x => x.Call, StringComparer.Ordinal);
        foreach (var row in Line)
        {
            if (byCall.TryGetValue(row.Call, out var st)) row.UpdatePlace(st, Units);
        }
        foreach (var row in Repeats)
        {
            if (byCall.TryGetValue(row.Call, out var st)) row.UpdatePlace(st, Units);
        }
        MarkCallers();

        Watching.Clear();
        var marked = s.CallWhenFree.ToHashSet(StringComparer.Ordinal);
        // A station marked "call when free" stays listed past the row limit, so its mark can always be seen and cancelled.
        foreach (var w in s.Rank.Watching.Where((w, i) => i < MaxWatching || marked.Contains(w.Station.Call)))
            Watching.Add(new WatchRowViewModel(w, now, Units, marked.Contains(w.Station.Call), s.Band));
        WatchingCanFold = WatchingSummary.CanFold(s.Rank.Watching) && !Watching.Any(w => w.CallWhenFree);
        WatchingSummaryText = WatchingSummary.Text(s.Rank.Watching);
        OnPropertyChanged(nameof(WatchingFolded));
        var band = BandPlan.Display(s.Band);
        RepeatsSubtitle = Loc.F("Heard now and already in your log on {0} {1}.", band, ModeInfo.Name(s.Mode));
        RepeatsEmptyText = Repeats.Count > 0 ? string.Empty : Loc.F("Nobody you have worked on {0} is on the air right now.", band);

        UnnamedText = ModeInfo.IsKeyboard(s.Mode) ? UnnamedSignalsText(s.UnnamedSignals) : string.Empty;
        Summary = s.Summary is null ? null : new SummaryViewModel(s.Summary, s.LogIsEmpty, ModeInfo.IsKeyboard(s.Mode) ? s.Activity : null);
        Contact = s.Contact is null ? null : ContactPanelViewModel.For(s.Contact, s, now, Units, QrzName?.Invoke(s.Contact.DxCall));
        OnPropertyChanged(nameof(InContact));
        OnPropertyChanged(nameof(ShowStrip));
        OnPropertyChanged(nameof(ShowSummaryCard));
        OnPropertyChanged(nameof(DoingNowHeader));
        OnPropertyChanged(nameof(FoldIdleCard));
        RailBand = s.Summary is null ? Loc.T("Band") : Loc.F("{0} · {1} you need", BandPlan.Display(s.Summary.Band), s.Summary.YouNeed);
        BlockText = Loc.F("Block on {0}", BandPlan.Display(s.Band));
        OnPropertyChanged(nameof(Panel));
        Calling = s.Contact is null ? null : DetailsFor(s.Contact.DxCall, s, now);
        // A lookup may have arrived since the details strip opened.
        if (Details is not null) Details = DetailsFor(Details.Call, s, now);

        WaitingRows.Clear();
        foreach (var w in s.Waiting)
        {
            var st = s.Stations.FirstOrDefault(x => Callsign.EqualsCall(x.Call, w.Call));
            var ranked = s.Rank.CallingMe.FirstOrDefault(x => Callsign.EqualsCall(x.Station.Call, w.Call));
            var need = ranked?.Need.Tag;
            var verb = w.AfterStop ? Loc.T("Resume") : Loc.T("Answer");
            WaitingRows.Add(new WaitingRowViewModel(w.Call, st is null ? string.Empty : StationText.Place(st.Entity, st.Region, st.City),
                need is { } n ? StationText.Need(n, s.Band) : string.Empty, need is { } n2 ? StationRowViewModel.KindOf(n2) : TextKind.Normal,
                w.AfterStop ? Loc.F("Last heard at {0:HH:mm:ss} · {1}", w.LastCalledUtc, Report.Format(w.Snr)) : Loc.F("Called you at {0:HH:mm:ss} · {1}", w.FirstCalledUtc, Report.Format(w.Snr)),
                s.Contact?.Outcome == ContactOutcome.InProgress
                    ? (w.AnswerAfter ? Loc.F("Will {0} after this contact", verb.ToLowerInvariant()) : Loc.F("{0} after this contact", verb))
                    : verb,
                w.AnswerAfter, w.AfterStop, w.AfterStop ? Loc.F("Replied after you stopped: {0}", w.LastMessage) : string.Empty));
        }
        HasWaiting = WaitingRows.Count > 0;
        WaitingTitle = Loc.F("Calling you · {0}", WaitingRows.Count);

        ApplySignal(s, now, band);
        Map.Units = Units;
        Map.Countries = Countries;
        Map.Apply(s, now);

        TonightRows.Clear();
        foreach (var t in tonight.Take(3)) TonightRows.Add(t);
        TonightTitle = Loc.F("Worked this session · {0}", s.Tonight.Count);
        TonightSubline = Loc.F("{0} new DXCC · {1} new band DXCC", s.Tonight.Count(t => t.Need == NeedTag.NewCountry), s.Tonight.Count(t => t.Need == NeedTag.NewBand));
        TonightLink = Loc.F("Show all {0} in the log", tonightTotal);

        OrderText = OrderSentence(Ranking);
    }

    /// <summary>Applies the waiting list if the click hold has passed (timer).</summary>
    public void Tick()
    {
        _line.Tick();
        ListUpdated = _line.HasPending;
        var now = _now();
        foreach (var r in Line) r.Refresh(now);
        foreach (var r in Repeats) r.Refresh(now);
        UpdateSlot(now);
    }

    private void UpdateSlot(DateTime now)
    {
        var mode = _snap?.Mode ?? Mode.Ft8;
        if (ModeInfo.IsKeyboard(mode))
        {
            // Keyboard modes have no slot to count down: the readout counts what is typed ahead or still to send.
            SlotProgress = Keyboard.ReadoutProgress;
            SlotLeft = Keyboard.ReadoutCount;
            SlotLabel = Keyboard.ReadoutLabel;
            SlotUnit = Keyboard.ReadoutUnit;
            SlotReadoutShown = Keyboard.ReadoutShown;
            return;
        }
        SlotReadoutShown = true;
        SlotUnit = "left";
        // Count down to the slot boundary, and call the whole slot a transmission went out in the transmit slot.
        var len = ModeInfo.SlotLength(mode);
        var into = now - SlotMath.SlotStart(now, mode);
        SlotProgress = Math.Clamp(into / len, 0, 1);
        SlotLeft = $"{Math.Max(0, (int)Math.Ceiling((len - into).TotalSeconds))} s";
        SlotLabel = (_snap?.InTransmitSlot(now) ?? Transmitting) ? Loc.T("Transmitting") : Loc.T("Receiving");
    }

    /// <summary>Pointer entered Repeats: hold its order still.</summary>
    public void PointerEnteredRepeats() => _repeats.PointerEntered();

    /// <summary>Pointer left Repeats.</summary>
    public void PointerExitedRepeats() => _repeats.PointerExited();

    /// <summary>Pointer entered the line.</summary>
    public void PointerEnteredLine() => _line.PointerEntered();

    /// <summary>Pointer left the line.</summary>
    public void PointerExitedLine()
    {
        _line.PointerExited();
        ListUpdated = _line.HasPending;
    }

    /// <summary>Applies the waiting list now (the pill).</summary>
    [RelayCommand]
    private void ApplyUpdate()
    {
        _line.ApplyPending();
        ListUpdated = false;
    }

    /// <summary>
    /// A row was clicked: select it. In PSK and RTTY the conversation box reads its signal. The details strip opens only
    /// for a click on the call itself (<paramref name="showDetails"/>) or the I key, so picking a row does not push the
    /// list around (a Reddit user found the details in the way); an open strip follows the selection.
    /// </summary>
    /// <remarks>
    /// A press in Next in line: <paramref name="row"/> is the row under the pointer, or null when the press was in a
    /// details strip. A single click selects the row at once; its details strip opens (or, on the row already showing it,
    /// folds) only in <see cref="CompleteClick"/>, which the view calls once the double-click time has passed with no
    /// second click. So a double-click never opens the strip: its second click cancels that and calls the row the first
    /// click picked, wherever it lands (a strip closing elsewhere can move the rows under a pointer that has not moved).
    /// A double-click that starts in a strip calls nobody.
    /// </remarks>
    public void RowClicked(StationRowViewModel? row, int clickCount = 1, bool showDetails = false)
    {
        if (clickCount != 1)
        {
            _pendingClick = null;
            if (clickCount == 2 && _firstClick is { } first && ReferenceEquals(first, Selected)) DoubleClickedRow(first);
            return;
        }
        _firstClick = row;
        _pendingClick = row;
        if (row is null) return;
        _line.Clicked();
        if (Keyboard.Visible) _commands.KeyboardListen(row.Source.Station.OffsetHz);
        // The strip opens after the wait for a click on the call, or when one is open now (it follows the selection).
        _pendingShowDetails = showDetails || Details is not null;
        if (ReferenceEquals(row, Selected)) return;
        // Selected now, so Enter and the outline follow the click; the strip waits.
        _repeatDetails = null;
        foreach (var r in Line) r.IsSelected = ReferenceEquals(r, row);
        Selected = row;
        Details = null;
    }

    /// <summary>
    /// A Repeats row was clicked. Once <see cref="CompleteClick"/> confirms a single click, its details open under it
    /// (Next in line then has no row selected) when the click was on the call (<paramref name="showDetails"/>) or a strip
    /// was already open, or fold when they were open on this row. A double-click never opens them.
    /// </summary>
    public void RepeatClicked(RepeatRowViewModel row, int clickCount = 1, bool showDetails = false)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (clickCount != 1)
        {
            var first = _pendingClick as RepeatRowViewModel;
            _pendingClick = null;
            if (clickCount == 2 && first is not null) DoubleClickedRepeat(first);
            return;
        }
        _firstClick = null;
        _pendingClick = row;
        _pendingShowDetails = showDetails || Details is not null;
        _repeats.Clicked();
        if (Keyboard.Visible) _commands.KeyboardListen(row.Source.Station.OffsetHz);
    }

    /// <summary>
    /// The double-click time has passed since a single click with no second click: the clicked row's details strip folds
    /// when it was open on that row, or opens when the click was on the call or a strip was open elsewhere. The row stays
    /// selected either way, so Enter still calls it.
    /// </summary>
    public void CompleteClick()
    {
        var pending = _pendingClick;
        var show = _pendingShowDetails;
        _pendingClick = null;
        _pendingShowDetails = false;
        switch (pending)
        {
            // Matched by call: the line may have been rebuilt since the click.
            case StationRowViewModel clicked when Selected is { } row && Callsign.EqualsCall(row.Call, clicked.Call):
                if (row.DetailsOpen) Details = null;
                else if (show) Select(row, showDetails: true);
                break;
            case RepeatRowViewModel clicked when Repeats.FirstOrDefault(r => Callsign.EqualsCall(r.Call, clicked.Call)) is { } row:
                if (row.DetailsOpen)
                {
                    Details = null;
                    break;
                }
                if (!show) break;
                Select(null);
                _repeatDetails = row.Call;
                Details = LoadDetails(row.Call, row.Source.Station);
                break;
        }
    }

    /// <summary>Opens the details card for the selected row, or closes it when it is open (the I key).</summary>
    public void ToggleDetails()
    {
        if (Details is not null) Details = null;
        else if (Selected is { } row) Select(row, showDetails: true);
    }

    /// <summary>Selects a row and, with <paramref name="showDetails"/>, loads its details into the card.</summary>
    public void Select(StationRowViewModel? row, bool showDetails = false)
    {
        _repeatDetails = null;
        foreach (var r in Line) r.IsSelected = ReferenceEquals(r, row);
        Selected = row;
        if (row is null)
        {
            Details = null;
            return;
        }
        if (showDetails) Details = LoadDetails(row.Call, row.Source.Station);
        else _commands.Lookup(row.Call);
    }

    private StationDetailsViewModel LoadDetails(string call, Station station)
    {
        _commands.Lookup(call);
        return _snap is null
            ? StationDetailsViewModel.From(call, station, QrzLookup?.Invoke(call), Log?.Invoke(), Units, _now(),
                mostWantedRank: MostWanted.RankOf(station.EntityKey), lotwUpload: Lotw.LastUpload(call), park: ParkOf(station),
                dxpedition: DxpeditionOf(call), spot: ClusterSpots.Latest(call, _now()))
            : DetailsFor(call, _snap, _now(), station);
    }

    private StationDetailsViewModel DetailsFor(string call, SessionSnapshot s, DateTime now, Station? fallback = null)
    {
        var station = s.Stations.FirstOrDefault(x => Callsign.EqualsCall(x.Call, call)) ?? fallback;
        return StationDetailsViewModel.From(call, station, QrzLookup?.Invoke(call), Log?.Invoke(), Units, now, QrzName?.Invoke(call),
            s.Pileups.GetValueOrDefault(Callsign.Normalize(call)), s.TxOffsetHz, s.Mode,
            MostWanted.RankOf(station?.EntityKey), Lotw.LastUpload(call), station is null ? null : ParkOf(station), DxpeditionOf(call),
            ClusterSpots.Latest(call, now));
    }

    /// <summary>Adds the station's call to the Hunt list.</summary>
    [RelayCommand]
    private void HuntCall(StationDetailsViewModel? d)
    {
        if (d is not null) _commands.Hunt(new Core.Hunting.HuntTarget(Core.Hunting.HuntTargetKind.Call, Callsign.Normalize(d.Call), null));
    }

    /// <summary>Puts the station's call on the block list for this band: hidden, never answered or auto-called here.</summary>
    [RelayCommand]
    private void BlockCall(StationDetailsViewModel? d)
    {
        if (d is null || _snap is null) return;
        if (Core.Blocking.BlockedCall.Create(d.Call, _snap.Band, null, out _) is { } b)
        {
            Details = null;
            _commands.Block(b);
        }
    }

    /// <summary>Adds the station's country to the Hunt list.</summary>
    [RelayCommand]
    private void HuntCountry(StationDetailsViewModel? d)
    {
        if (d?.EntityKey is { } e) _commands.Hunt(new Core.Hunting.HuntTarget(Core.Hunting.HuntTargetKind.Country, e, null));
    }

    // The park a station is activating, from a POTA spot on this band or its CQ POTA. Display only.
    private Core.Pota.ParkInfo? ParkOf(Station s) => _snap is null ? null : Parks.Match(s.Call, _snap.Band, s.CqModifier);

    // The announced DXpedition a station is (NG3K). Display only.
    private Core.Dxpeditions.Dxpedition? DxpeditionOf(string call) => Dxpeditions.Match(call, _now());

    /// <summary>Opens the station's QRZ page.</summary>
    [RelayCommand]
    private void OpenQrz(StationDetailsViewModel? d)
    {
        if (d is not null) Services.Browser.Open(d.QrzUrl);
    }

    /// <summary>Opens the station's QRZ photo.</summary>
    [RelayCommand]
    private void OpenPhoto(StationDetailsViewModel? d)
    {
        if (d?.PhotoUrl is { } url) Services.Browser.Open(url);
    }

    /// <summary>
    /// Selects the station <paramref name="call"/> in Next in line, as a click on its row would (a clicked desktop
    /// notification). Only selects: it never calls. False when the station is not in the list.
    /// </summary>
    public bool SelectCall(string call)
    {
        var row = Line.FirstOrDefault(r => Callsign.EqualsCall(r.Call, call));
        if (row is null) return false;
        _line.Clicked();
        Select(row);
        return true;
    }

    /// <summary>Moves the selection (Up/Down).</summary>
    public void MoveSelection(int delta)
    {
        if (Line.Count == 0) return;
        var i = Selected is null ? 0 : Line.IndexOf(Selected) + delta;
        _line.Clicked();
        Select(Line[Math.Clamp(i, 0, Line.Count - 1)], Details is not null);
    }

    /// <summary>
    /// Double-clicking another station during a contact abandons the contact and calls it (FT8 and FT4; the operator's
    /// <c>Operating.DoubleClickSwitches</c>, off by default).
    /// </summary>
    public bool DoubleClickSwitches { get; set; }

    /// <summary>A row in Next in line was double-clicked.</summary>
    public void DoubleClickedRow(StationRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        _line.Clicked();
        CallOnDoubleClick(row.Call);
    }

    /// <summary>A row in Repeats was double-clicked.</summary>
    public void DoubleClickedRepeat(RepeatRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        _repeats.Clicked();
        CallOnDoubleClick(row.Call);
    }

    // Outside a contact a double-click calls the station. During one it does nothing, unless the operator turned on
    // DoubleClickSwitches: then, in FT8 and FT4, another station is called and the contact is abandoned on the way
    // (the session does that). The station already in contact is left alone.
    private void CallOnDoubleClick(string call)
    {
        if (Contact is { Active: true } c && (!DoubleClickSwitches || Keyboard.Visible || Callsign.EqualsCall(c.Call, call))) return;
        _commands.Call(call);
    }

    /// <summary>Calls the selected row (Enter). In a contact, nothing.</summary>
    public void CallSelected()
    {
        if (Contact is { Active: true }) return;
        var row = Selected ?? Line.FirstOrDefault();
        if (row is not null) _commands.Call(row.Call);
    }

    /// <summary>Calls a row.</summary>
    [RelayCommand]
    private void CallRow(StationRowViewModel row)
    {
        _line.Clicked();
        _commands.Call(row.Call);
    }

    /// <summary>Marks a Watching station to be called once its contact is over, or cancels the mark.</summary>
    [RelayCommand]
    private void ToggleCallWhenFree(WatchRowViewModel row) => _commands.CallWhenFree(row.Call, !row.CallWhenFree);

    /// <summary>Answers a waiting caller.</summary>
    [RelayCommand]
    private void AnswerRow(WaitingRowViewModel row)
    {
        if (Contact is { Active: true }) _commands.AnswerAfter(row.Call);
        else _commands.Answer(row.Call);
    }

    /// <summary>Takes a caller off Calling you without answering it.</summary>
    [RelayCommand]
    private void DismissRow(WaitingRowViewModel row) => _commands.DismissCaller(row.Call);

    /// <summary>Calls or answers a station in Repeats.</summary>
    [RelayCommand]
    private void CallRepeat(RepeatRowViewModel row)
    {
        _repeats.Clicked();
        _commands.Call(row.Call);
    }

    /// <summary>Resend.</summary>
    [RelayCommand]
    private void Resend() => _commands.Resend();

    /// <summary>Log now.</summary>
    [RelayCommand]
    private void LogNow() => _commands.LogNow();

    /// <summary>Hound: another 2 minutes of calling the Fox.</summary>
    [RelayCommand]
    private void RestartHoundCall() => _commands.RestartHoundCall();

    /// <summary>Call CQ, or stop.</summary>
    [RelayCommand]
    private void ToggleCq() => _commands.ToggleCq();

    /// <summary>Auto-call on or off.</summary>
    [RelayCommand]
    private void ToggleAutoCall() => _commands.SetAutoCall(!AutoCallOn);

    /// <summary>Abandon.</summary>
    [RelayCommand]
    private void Abandon() => _commands.Abandon();

    /// <summary>Jump to a step.</summary>
    [RelayCommand]
    private void Jump(StepViewModel step)
    {
        if (step.CanJump) _commands.JumpTo(step.Index);
    }

    /// <summary>Open reach.</summary>
    [RelayCommand]
    private void OpenReach() => _commands.OpenReach();

    /// <summary>Open log.</summary>
    [RelayCommand]
    private void OpenLog() => _commands.OpenLog();

    /// <summary>Open ranking settings.</summary>
    [RelayCommand]
    private void OpenRanking() => _commands.OpenRankingSettings();

    /// <summary>Retry an upload.</summary>
    [RelayCommand]
    private void RetryUpload(TonightRowViewModel row) => _commands.RetryUpload(row.QsoId);

    /// <summary>Closes the details strip (Esc). The row stays selected.</summary>
    public void CloseDetails() => Details = null;

    private void ApplyLine(IReadOnlyList<RankedStation> list)
    {
        var keep = Selected?.Call;
        var now = _now();
        var log = Log?.Invoke();
        Line.Clear();
        var i = 1;
        foreach (var r in list.Take(MaxLine))
            Line.Add(new StationRowViewModel(r, i++, Units, now, log?.LastContactWith(r.Station.Call), log?.ContactsWith(r.Station.Call).Count ?? 0,
                MostWanted.RankOf(r.Station.EntityKey), WhyTip(r, log), ParkOf(r.Station), DxpeditionOf(r.Station.Call), _snap?.Band,
                _snap is null ? null : ClusterSpots.SpotFor(r.Station.Call, _snap.Band, now)));
        MoreText = list.Count > MaxLine ? Loc.F("and {0} more", list.Count - MaxLine) : string.Empty;
        LineEmpty = Line.Count == 0;
        // Only a row the operator picked stays selected; nothing is selected for them, so the highlight never
        // points at a station they are not working.
        var sel = Line.FirstOrDefault(r => r.Call == keep);
        foreach (var r in Line) r.IsSelected = ReferenceEquals(r, sel);
        Selected = sel;
        // The station left the line: its strip has no row to open under, so it closes rather than coming back later.
        if (sel is null && keep is not null) Details = null;
        MarkDetails();
        MarkInContact();
        MarkCallers();
    }

    // Marks rows with other stations calling them, so a pileup shows before the operator clicks Call.
    private void MarkCallers()
    {
        if (_snap is null) return;
        foreach (var r in Line) r.UpdateCallers(_snap.Pileups.GetValueOrDefault(Callsign.Normalize(r.Call)));
        foreach (var r in Repeats) r.UpdateCallers(_snap.Pileups.GetValueOrDefault(Callsign.Normalize(r.Call)));
    }

    // Highlights the station in contact in Next in line and Repeats.
    private void MarkInContact()
    {
        foreach (var r in Line) r.IsInContact = _inContact is not null && Callsign.EqualsCall(r.Call, _inContact);
        foreach (var r in Repeats) r.IsInContact = _inContact is not null && Callsign.EqualsCall(r.Call, _inContact);
    }

    private void ApplyRepeats(IReadOnlyList<RankedStation> list)
    {
        var now = _now();
        var log = Log?.Invoke();
        Repeats.Clear();
        var i = 1;
        foreach (var r in list.Take(MaxRepeats))
            Repeats.Add(new RepeatRowViewModel(r, log?.LastContactWith(r.Station.Call), log?.ContactsWith(r.Station.Call).Count ?? 0, Units, now, i++,
                _snap is not null && (log?.CallConfirmed(r.Station.Call, _snap.Band, ModeInfo.Name(_snap.Mode)) ?? false)));
        // The station left Repeats: its strip closes, as it does in Next in line.
        if (_repeatDetails is { } open && !Repeats.Any(r => Callsign.EqualsCall(r.Call, open)))
        {
            _repeatDetails = null;
            Details = null;
        }
        MarkDetails();
        MarkInContact();
        MarkCallers();
        RepeatsMoreText = list.Count > MaxRepeats ? Loc.F("and {0} more", list.Count - MaxRepeats) : string.Empty;
        if (_snap is not null)
            RepeatsEmptyText = Repeats.Count > 0 ? string.Empty : Loc.F("Nobody you have worked on {0} is on the air right now.", BandPlan.Display(_snap.Band));
    }

    /// <summary>
    /// Repeats order: stations that can be called now first, then those not confirmed on this band and mode, then the
    /// ranker's order (calling me, chance, signal).
    /// </summary>
    public static IReadOnlyList<RankedStation> RepeatOrder(IReadOnlyList<RankedStation> worked, Func<RankedStation, bool>? confirmed = null) =>
        worked.OrderBy(r => r.Callable ? 0 : 1).ThenBy(r => confirmed?.Invoke(r) == true ? 1 : 0).ToList();

    // For a new band: the bands the country is already in the log on. Then whether the station uses LoTW.
    private string WhyTip(RankedStation r, LogIndex? log)
    {
        var band = log is null || _snap is null || r.Station.EntityKey is not { } e ? string.Empty
            : StationText.WhyTip(r.Need.Tag, r.Station.Entity?.Entity.Name, log.BandsWorked(e), _snap.Band);
        var lotw = StationText.LotwNote(r.UsesLotw, Ranking.ConfirmedOnly, Lotw.Count > 0);
        return string.Join(Environment.NewLine, new[] { band, lotw }.Where(x => x.Length > 0));
    }

    private void ApplySignal(SessionSnapshot s, DateTime now, string band)
    {
        SignalTitle = Loc.F("Your signal on {0}", band);
        SignalHistory = s.ReceptionHistory;
        SignalNeighbours = NeighbourText.Headline(s.Neighbours);
        SignalSource = SignalSourceText.For(s.Services, now);
        if (Countries is null || Log is null) return;
        var points = ReachPoint.From(s.Reports, now, TimeSpan.FromMinutes(15), s.MyGrid, Countries, Log(), s.Band, ModeInfo.Name(s.Mode));
        var countries = CountryReach.From(points, Countries, Units);
        RailSignal = points.Count == 0 ? Loc.T("Your signal") : Loc.F("Your signal · {0} heard you", points.Count);
        SignalHeadline = points.Count == 0
            ? Loc.T("No reports yet. Reports appear a few minutes after you transmit.")
            : Loc.F("{0} stations in {1} countries heard you in the last 15 minutes.", points.Count, countries.Count);
        SignalCountries = CountryReach.Summary(countries);
        SignalCountriesTip = CountryReach.Tip(countries);
        var far = points.MaxBy(p => p.Km);
        SignalFarthest = far is null ? "—" : $"{far.Call} · {StationText.Distance(far.Km, Units)}";
        var best = points.MaxBy(p => p.Snr);
        SignalBest = best is null ? "—" : Loc.F("{0} from {1}", Report.Format(best.Snr), best.Call);
        ReportRows.Clear();
        foreach (var p in points.OrderByDescending(p => p.TimeUtc).Take(3))
            ReportRows.Add(new ReportRowViewModel(p.Call, p.Where, Report.Format(p.Snr), StationText.ShortAgo(now - p.TimeUtc)));
    }

    /// <summary>The one-sentence description of the ranking settings.</summary>
    public static string OrderSentence(RankingSettings r)
    {
        static string Plural(NeedTag t) => t switch
        {
            NeedTag.NewCountry => "DXCC",
            NeedTag.NewBand => Loc.T("band DXCC"),
            NeedTag.NewGrid => Loc.T("grids"),
            _ => Loc.T("calls"),
        };
        var order = r.TierOrder.ToList();
        var head = Loc.F("Stations heard in the latest slot first. Within a slot, new {0} first, then {1} and {2}.", Plural(order[0]), string.Join(", ", order.Skip(1).Take(order.Count - 2).Select(Plural)), Plural(order[^1]));
        var parts = new List<string> { head };
        if (r.PreferHearsMe) parts.Add(Loc.T("Stations that hear you rank higher."));
        if (!r.OnlyCallingCq) parts.Add(Loc.T("Stations finishing a contact are included."));
        if (r.SkipLongShots) parts.Add(Loc.T("Long shots are left out."));
        if (r.ConfirmedOnly) parts.Add(Loc.T("Only confirmed contacts count."));
        if (r.PreferNewParks) parts.Add(Loc.T("Stations at a park you have not worked come next after the first need."));
        if (r.KeepCqCallers > TimeSpan.Zero)
            parts.Add(r.KeepCqCallers.TotalMinutes == 1 ? Loc.T("CQ callers stay listed for 1 minute after they were last heard.")
                : Loc.F("CQ callers stay listed for {0:0} minutes after they were last heard.", r.KeepCqCallers.TotalMinutes));
        if (r.NewAgainAfter is { } again)
            parts.Add(again.TotalDays == 1 ? Loc.T("A station last worked on this band over 1 day ago counts as new again.")
                : Loc.F("A station last worked on this band over {0:0} days ago counts as new again.", again.TotalDays));
        return string.Join(" ", parts);
    }

    /// <summary>Formats a time for display.</summary>
    public static string Hm(DateTime utc) => utc.ToString("HH:mm", CultureInfo.InvariantCulture) + " UTC";
}
