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
using Ft8Client.App.Services;
using Ft8Client.Core;
using Ft8Client.Core.Messages;
using Ft8Client.Core.Neighbours;
using Ft8Client.Core.Notifications;
using Ft8Client.Core.Bands;
using Ft8Client.Core.Contacts;
using Ft8Client.Core.Decoding;
using Ft8Client.Core.Hunting;
using Ft8Client.Core.Ranking;
using Ft8Client.Core.Services;
using Ft8Client.Core.Time;
using Ft8Client.Core.Transmit;
using Ft8Client.Data.Log;
using Ft8Client.Data.Settings;
using Ft8Client.Modems.Rtty;
using Ft8Client.App.Localization;

namespace Ft8Client.App.ViewModels;

/// <summary>The main window: top bar, views, bottom bar, keyboard.</summary>
public sealed partial class MainViewModel : ObservableObject, IOperateCommands, IWsprCommands
{
    private readonly AppHost _host;
    private readonly CallerAlert _callers = new();
    private bool _escArmed;
    private readonly HashSet<string> _cacheChecked = new(StringComparer.Ordinal);
    private bool _updatingBand;

    /// <summary>Creates the view model.</summary>
    public MainViewModel(AppHost host)
    {
        _host = host;
        Operate = new OperateViewModel(this, () => host.Clock.UtcNow)
        {
            Countries = host.Countries,
            Log = () => host.Session.LogIndex,
            QrzName = host.Session.NameOf,
            QrzLookup = host.Session.LookupOf,
            MostWanted = host.MostWanted.Current,
            Parks = host.Pota.Current,
            Dxpeditions = host.Dxpeditions.Current,
            ClusterSpots = host.Cluster.Current,
        };
        host.MostWanted.Changed += list => Dispatch(() => Operate.MostWanted = list);
        host.Pota.Changed += parks => Dispatch(() => Operate.Parks = parks);
        host.Dxpeditions.Changed += cal => Dispatch(() => Operate.Dxpeditions = cal);
        Operate.ShowRttyReverse(host.Settings.Current.Operating.RttyReverse);
        Operate.RttyReverseChanged = on => host.Settings.Update(x => x.Operating.RttyReverse = on);
        Operate.ShowKeyboardAfc(host.Settings.Current.Operating.KeyboardAfc);
        Operate.KeyboardAfcChanged = on => host.Settings.Update(x => x.Operating.KeyboardAfc = on);
        Operate.Lotw = host.Lotw.Users;
        host.Lotw.UsersChanged += list => Dispatch(() => Operate.Lotw = list);
        host.Hunt.Alert += s => Dispatch(() => ShowHunt(s));
        LoadMapChoices(host.Settings.Current.Map);
        Operate.Map.ChoicesChanged += SaveMapChoices;
        Raw = new RawDecodesViewModel(c => Call(c));
        Reach = new ReachViewModel(host.Spots, host.Countries, () => host.Session.LogIndex, () => host.Clock.UtcNow)
        {
            BandActivity = Bands,
            History = host.NeighbourHistory,
        };
        LogView = new LogViewModel(host.Qsos, host.Countries, () => (host.Settings.Current.Profile.Id, host.Settings.Current.Profile.Callsign),
            host.Qrz.SyncNowAsync, () => host.Qrz.LastSyncUtc, host.RebuildLogIndex)
        {
            LotwDownload = host.Lotw.DownloadNowAsync,
            LotwUpload = host.Lotw.UploadNowAsync,
            WavelogDownload = host.Cloudlog.DownloadNowAsync,
            WavelogUpload = host.Cloudlog.UploadNowAsync,
            WavelogState = host.Cloudlog.LogState,
            WavelogLastDownload = () => host.Cloudlog.LastDownloadUtc,
            SendToLoggers = host.ResendToLoggersAsync,
            ExportOptionsChanged = (ascii, leaveOut) => host.Settings.Update(s =>
            {
                s.LogExport.PlainAscii = ascii;
                s.LogExport.LeaveOutNameQthComment = leaveOut;
            }),
        };
        LogView.ExportPlainAscii = host.Settings.Current.LogExport.PlainAscii;
        LogView.ExportWithoutNameQthComment = host.Settings.Current.LogExport.LeaveOutNameQthComment;
        var heard = new HeardHistoryService(host.Paths.Journal, host.Countries, host.Clock);
        Awards = new AwardsViewModel(() => host.Session.LogIndex, host.Countries, heard, () => host.Clock.UtcNow, a => Dispatch(a))
        {
            HeardNow = () => (host.Session.Snapshot.Band, host.Session.Snapshot.Stations),
            Working = () => (host.Session.Config.Band, host.Session.Config.Mode),
            Frequencies = host.Frequencies,
            ConfirmedOnly = () => host.Settings.Current.Ranking.ConfirmedOnly,
            GoToBand = (band, mode) => GoToBand(band, mode, "cluster_go"),
        };
        Awards.SetClusterSpots(host.Cluster.Current, ClusterOn);
        host.Settings.Changed += _ => Dispatch(() => Awards.SetClusterSpots(host.Cluster.Current, ClusterOn));
        host.Cluster.Changed += spots => Dispatch(() =>
        {
            Operate.ClusterSpots = spots;
            Awards.SetClusterSpots(spots, ClusterOn);
        });
        Awards.SetDxpeditions(host.Dxpeditions.Current);
        host.Dxpeditions.Changed += cal => Dispatch(() => Awards.SetDxpeditions(cal));
        Contest = new ContestViewModel(this, () => host.Clock.UtcNow);
        Wspr = new WsprViewModel(this, () => host.Clock.UtcNow);
        StationDetailsViewModel.HeardHistory = (call, key) =>
        {
            _ = heard.RefreshIfOlderThan(HeardHistoryService.MaxAge);
            return heard.Describe(key ?? host.Countries.Lookup(call)?.Entity.Key, withName: true);
        };
        _ = heard.Refresh();
        Update = new UpdateBarViewModel(host.Updates, () => host.Session.Snapshot.Transmitting || host.Session.Snapshot.Contact is { Outcome: ContactOutcome.InProgress },
            () => Shutdown(), version => ShowUpdateSplash(version), (name, props) => host.Usage?.Track(name, props));
        Logged = new LoggedNoticeViewModel(() => host.Clock.UtcNow, new LoggedContactStore(host.Qsos, host.Countries, host.LogHold, host.RebuildLogIndex));
        Mini = new MiniViewModel(Operate, this, () => HaltCommand.Execute(null));
        Mini.HuntDismissed += () => HuntDismissCommand.Execute(null);
        Modes = [.. ModeInfo.Operable.Select(ModeInfo.Name)];
        ApplySettings();
        _host.Settings.Changed += _ => Dispatch(ApplySettings);
        _host.Remote.Changed += () => Dispatch(UpdateRemote);
        _host.RadioPower.Changed += () => Dispatch(UpdatePower);
        _host.Accessories.Changed += () => Dispatch(UpdateAccessories);
        // The first reading can arrive before this subscribes, and Changed only fires when the value changes.
        UpdatePower();
        UpdateAccessories();
        UpdateRemote();
        _host.Udp.Inbound += m => Dispatch(() => OnUdp(m));
    }

    // Reply, Halt Tx and Highlight Callsign from GridTracker, JTAlert and the like. A Reply is the operator's click in
    // that program, so it calls exactly as a double-click in Raw decodes would.
    private void OnUdp(Integrations.Wsjtx.WsjtxInboundMessage m)
    {
        switch (m)
        {
            case Integrations.Wsjtx.WsjtxReply r when !ModeInfo.IsSlotted(_host.Session.Snapshot.Mode):
                // Keyboard text is never sent as decodes, so a Reply cannot name one; calling from it would key the radio
                // on another program's guess.
                StatusText = Loc.T("Another program asked to reply, which works only in FT8 and FT4. Call PSK and RTTY stations here.");
                break;
            case Integrations.Wsjtx.WsjtxReply r:
                if (UdpReplyRule.Sender(r, _host.Session.Snapshot.RawDecodes) is { } call) Call(call);
                else StatusText = Loc.F("Another program asked to reply to \"{0}\". Only a recent CQ or a station calling you can be called that way.", r.Message.Trim());
                break;
            case Integrations.Wsjtx.WsjtxHaltTx:
                Halt();
                break;
            case Integrations.Wsjtx.WsjtxConfigure c when Callsign.IsValid(Callsign.Normalize(c.DxCall)):
                // DXLab SpotCollector sends this when a spot is double-clicked (WSJT-X fills in DX Call and DX Grid and
                // generates its messages but does not transmit). Costas selects the station; calling stays the operator's click.
                var dx = Callsign.Normalize(c.DxCall);
                SelectTab(0);
                StatusText = Operate.SelectCall(dx)
                    ? Loc.F("Another program picked {0}; it is selected in Next in line. Click Call to call it.", dx)
                    : Loc.F("Another program picked {0}, which is not in Next in line on this band right now.", dx);
                StatusKind = TextKind.Normal;
                break;
            case Integrations.Wsjtx.WsjtxHighlight h:
                Raw.Highlight(h);
                Dispatch(Raw.ApplyHighlights);
                break;
        }
    }

    /// <summary>"Phone in control" or "Phone connected" in the bottom bar, or blank.</summary>
    [ObservableProperty]
    public partial string RemoteText { get; set; } = string.Empty;

    /// <summary>Tooltip for <see cref="RemoteText"/>.</summary>
    [ObservableProperty]
    public partial string RemoteTip { get; set; } = string.Empty;

    /// <summary>True when there is more than one station profile: the top bar then shows the callsign in use.</summary>
    [ObservableProperty]
    public partial bool HasProfiles { get; set; }

    /// <summary>The callsign and profile in use, as "K1UTA · Ash".</summary>
    [ObservableProperty]
    public partial string ProfileText { get; set; } = string.Empty;

    /// <summary>Tooltip for <see cref="ProfileText"/>.</summary>
    [ObservableProperty]
    public partial string ProfileTip { get; set; } = string.Empty;

    /// <summary>True for a minute after a phone switched the profile, so the desk sees whose callsign is in use now.</summary>
    [ObservableProperty]
    public partial bool ProfileFlagged { get; set; }

    /// <summary>The station profiles, for the callsign chip's menu.</summary>
    public ObservableCollection<ProfileMenuItem> ProfileItems { get; } = [];

    // Who is on the air is always on screen when the station has more than one operator's profile (owner request
    // 2026-11-18): a phone can switch to its user's profile, and the desk keeps it when it takes control back.
    private void UpdateProfile(AppSettings s)
    {
        var p = s.Profile;
        HasProfiles = s.Profiles.Count > 1;
        ProfileText = p.Callsign.Length > 0 ? $"{p.Callsign} · {p.Name}" : p.Name;
        ProfileTip = (p.Callsign.Length > 0 ? Loc.F("Operating as {0}, the {1} profile.", p.Callsign, p.Name) : Loc.F("The {0} profile has no callsign yet.", p.Name))
                     + Loc.T(" Click to switch to another profile; it changes only while the station is idle.");
        var items = s.Profiles.Select(x => new ProfileMenuItem(x.Id, x.Callsign.Length > 0 ? $"{x.Callsign} · {x.Name}" : x.Name, x.Id == p.Id,
            SwitchProfileCommand)).ToList();
        if (!items.SequenceEqual(ProfileItems))
        {
            ProfileItems.Clear();
            foreach (var i in items) ProfileItems.Add(i);
        }
        UpdateProfileFlag();
        OnPropertyChanged(nameof(Title));
    }

    // Amber while the desk's notice of a phone's switch shows (a minute), then plain again.
    private void UpdateProfileFlag() =>
        ProfileFlagged = HasProfiles && _host.RemoteProfileSwitchUtc is { } switched
                         && _host.Clock.UtcNow - switched < Ft8Client.App.Remote.RemoteNotices.DeskLifetime;

    /// <summary>Switches to another station profile from the callsign chip; refused, on the status line, while busy.</summary>
    [RelayCommand]
    private void SwitchProfile(string? id)
    {
        if (id is not null && _host.SwitchProfileAtDesk(id) is { } why) StatusText = why;
    }

    private void UpdateRemote()
    {
        UpdateProfileFlag();
        var r = _host.Remote;
        // Someone signing in or taking control shows here for a minute, so the operator at the desk knows to share.
        if (r.Running && r.Control.Notices.ForDesk(_host.Clock.UtcNow) is { } notice)
        {
            (RemoteText, RemoteTip) = (notice, notice + Loc.T(" Phones that are signed in are told too."));
            return;
        }
        (RemoteText, RemoteTip) = !r.Running ? (string.Empty, string.Empty)
            : r.Control.Lease.IsHeld ? (Loc.T("Phone in control"), Loc.T("A phone is the control point. Transmit stops if it loses touch for 15 seconds. Click or press a key here to take control back."))
            : r.Connected > 0 ? (Loc.T("Phone connected"), Loc.T("A phone has the remote page open. It takes control when it sends a command."))
            : (string.Empty, string.Empty);
    }

    /// <summary>Marshals to the UI thread (set by the view).</summary>
    public static Action<Action> Dispatch { get; set; } = a => a();

    /// <summary>Closes the app normally (set by the app; releases PTT and stops the child processes).</summary>
    public static Action Shutdown { get; set; } = () => { };

    /// <summary>
    /// Puts the update splash up where the main window is, in the theme's colours, before Costas closes for an update
    /// (set by App; returns the splash, or null when there is none). The argument is the version being installed.
    /// </summary>
    public static Func<string, Task<System.Diagnostics.Process?>> ShowUpdateSplash { get; set; } = _ => Task.FromResult<System.Diagnostics.Process?>(null);

    /// <summary>Red bar text while the radio is keyed.</summary>
    [ObservableProperty]
    public partial string OnAirText { get; set; } = Loc.T("ON AIR");

    /// <summary>Yellow bar: no working radio (and not transmitting).</summary>
    [ObservableProperty]
    public partial bool NoRadio { get; set; }

    /// <summary>Why there is no radio.</summary>
    [ObservableProperty]
    public partial string NoRadioText { get; set; } = string.Empty;

    /// <summary>The update bar.</summary>
    public UpdateBarViewModel Update { get; }

    /// <summary>The "Logged" notice in the corner of the window.</summary>
    public LoggedNoticeViewModel Logged { get; }

    /// <summary>Operate view.</summary>
    public OperateViewModel Operate { get; }

    /// <summary>The WSPR screen, shown in place of Operate in WSPR mode.</summary>
    public WsprViewModel Wspr { get; }

    /// <summary>Operate is showing: the Operate tab, and not WSPR mode (which has its own screen).</summary>
    [ObservableProperty]
    public partial bool ShowOperate { get; set; } = true;

    /// <summary>Raw decodes view.</summary>
    public RawDecodesViewModel Raw { get; }

    /// <summary>Reach view.</summary>
    public ReachViewModel Reach { get; }

    /// <summary>Log view.</summary>
    public LogViewModel LogView { get; }

    /// <summary>Awards view.</summary>
    public AwardsViewModel Awards { get; }

    /// <summary>Contest view (its tab shows only while a contest is picked).</summary>
    public ContestViewModel Contest { get; }

    /// <summary>The number of views the tab keys step through: the Contest view is the sixth while a contest is picked.</summary>
    public int TabCount => Contest.Visible ? 6 : 5;

    /// <summary>The host (for dialogs).</summary>
    public AppHost Host => _host;

    /// <summary>Bands for the current mode.</summary>
    public ObservableCollection<BandChoiceViewModel> Bands { get; } = [];

    /// <summary>Modes.</summary>
    public IReadOnlyList<string> Modes { get; }

    /// <summary>Selected band (display form "20 m").</summary>
    [ObservableProperty]
    public partial string? SelectedBand { get; set; }

    /// <summary>
    /// The band menu's row for <see cref="SelectedBand"/>. The menu binds to this rather than to a selected value: refilling
    /// the rows (start-up, mode change) drops the menu's selection without changing the value, which left the box empty.
    /// </summary>
    [ObservableProperty]
    public partial BandChoiceViewModel? SelectedBandChoice { get; set; }

    /// <summary>Selected mode.</summary>
    [ObservableProperty]
    public partial string SelectedMode { get; set; } = "FT8";

    /// <summary>Band and mode can change (not while transmitting).</summary>
    [ObservableProperty]
    public partial bool CanChangeBand { get; set; } = true;

    /// <summary>"14.074.000".</summary>
    [ObservableProperty]
    public partial string Frequency { get; set; } = string.Empty;

    /// <summary>What the operator typed in the frequency menu.</summary>
    [ObservableProperty]
    public partial string DialEntry { get; set; } = string.Empty;

    /// <summary>Why the frequency menu could not tune or save, or empty.</summary>
    [ObservableProperty]
    public partial string DialMessage { get; set; } = string.Empty;

    /// <summary>Dial frequencies the operator saved, lowest first.</summary>
    public ObservableCollection<SavedDialViewModel> SavedDials { get; } = [];

    /// <summary>Selected view: 0 Operate, 1 Raw decodes, 2 Reach, 3 Log, 4 Awards.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentTabOut), nameof(CanPopOut), nameof(CurrentTabName))]
    public partial int Tab { get; set; }

    // Views popped out into their own windows, by tab number. Operate (0) never pops out: it is the main window's job.
    private readonly HashSet<int> _out = [];

    /// <summary>Raised with a tab number when its view goes out to its own window (true) or comes back (false).</summary>
    public event Action<int, bool>? PanelOutChanged;

    /// <summary>The tab names used for popped-out views, by tab number.</summary>
    public static readonly string[] PanelNames = ["Operate", "Raw decodes", "Reach", "Log", "Awards"];

    /// <summary>True for a view that can be popped out into its own window: every view except Operate.</summary>
    public static bool CanPop(int tab) => tab > 0 && tab < PanelNames.Length;

    /// <summary>True when the given view is in its own window.</summary>
    public bool IsOut(int tab) => _out.Contains(tab);

    /// <summary>True when the selected tab's view is in its own window, so the main window shows a placeholder.</summary>
    public bool CurrentTabOut => IsOut(Tab);

    /// <summary>True when the selected view can be popped out now.</summary>
    public bool CanPopOut => CanPop(Tab) && !CurrentTabOut;

    /// <summary>The selected view's name, for the placeholder and the pop-out button.</summary>
    public string CurrentTabName => Tab >= 0 && Tab < PanelNames.Length ? Loc.T(PanelNames[Tab]) : string.Empty;

    /// <summary>Opens the selected view in its own window.</summary>
    [RelayCommand]
    public void PopOut() => SetOut(Tab, true);

    /// <summary>Puts the selected view back in the main window.</summary>
    [RelayCommand]
    public void PopIn() => SetOut(Tab, false);

    /// <summary>Records that a view went out to its own window or came back, and refreshes it if it is now on screen.</summary>
    public void SetOut(int tab, bool isOut)
    {
        if (!CanPop(tab) || (isOut ? !_out.Add(tab) : !_out.Remove(tab))) return;
        OnPropertyChanged(nameof(CurrentTabOut));
        OnPropertyChanged(nameof(CanPopOut));
        if (isOut) RefreshView(tab);
        PanelOutChanged?.Invoke(tab, isOut);
    }

    /// <summary>True when a view is on screen: its tab is selected or it has its own window.</summary>
    public bool Showing(int tab) => Tab == tab || IsOut(tab);

    /// <summary>
    /// The bottom bar shows Call CQ, the slot countdown and the radio's controls (power, amp and tuner, Tune, transmit
    /// offset, Auto-select) only on views other than Operate, whose contact card has its own. Halt Tx is not in the bar: it is
    /// the ON AIR banner's Halt (Esc), the contact card's Stop CQ and Abandon, and Esc (owner request 2026-11-30).
    /// </summary>
    [ObservableProperty]
    public partial bool BarShowsCqAndSlot { get; set; } = true;

    /// <summary>UTC clock.</summary>
    [ObservableProperty]
    public partial string ClockText { get; set; } = string.Empty;

    /// <summary>Clock colour.</summary>
    [ObservableProperty]
    public partial TextKind ClockKind { get; set; }

    /// <summary>Clock tooltip.</summary>
    [ObservableProperty]
    public partial string ClockTip { get; set; } = Loc.T("Clock offset not measured yet.");

    /// <summary>Status line.</summary>
    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    /// <summary>Status colour.</summary>
    [ObservableProperty]
    public partial TextKind StatusKind { get; set; }

    private static readonly TimeSpan NoteTime = TimeSpan.FromSeconds(8);
    private DateTime _noteUntilUtc;
    private bool _applyingStatus;

    partial void OnStatusTextChanged(string value)
    {
        if (!_applyingStatus) _noteUntilUtc = DateTime.UtcNow + NoteTime;
    }

    /// <summary>"Tx offset 1650 Hz · clear".</summary>
    [ObservableProperty]
    public partial string TxOffsetText { get; set; } = string.Empty;

    /// <summary>The transmit offset on the Radio row's button: "1650 Hz", with "manual" and "busy" when they apply.</summary>
    [ObservableProperty]
    public partial string TxOffsetShort { get; set; } = string.Empty;

    /// <summary>
    /// The transmit offset for the Radio row, short enough to sit beside power and Tune: "1650 Hz", plus "manual" when the
    /// operator set it and "busy" when someone else is there. The full line (<see cref="TxOffsetText"/>) is its tooltip.
    /// </summary>
    public static string ShortOffset(int hz, bool clear, bool auto) =>
        Loc.F("{0} Hz", hz) + (auto ? string.Empty : Loc.T(" · manual")) + (clear ? string.Empty : Loc.T(" · busy"));

    /// <summary>True once the radio has reported a transmit meter, so the meter strip shows.</summary>
    [ObservableProperty]
    public partial bool HasMeters { get; set; }

    /// <summary>ALC or SWR warning from the last transmission ("SWR 3.4 · ALC 70%"), or empty.</summary>
    [ObservableProperty]
    public partial string MeterText { get; set; } = string.Empty;

    /// <summary>The full ALC or SWR advice for <see cref="MeterText"/>.</summary>
    [ObservableProperty]
    public partial string MeterWarningTip { get; set; } = string.Empty;

    /// <summary>Colour of the meter warning.</summary>
    [ObservableProperty]
    public partial TextKind MeterKind { get; set; }

    /// <summary>What the strip shows and, after a transmission outside limits, what to do about it.</summary>
    [ObservableProperty]
    public partial string MeterTip { get; set; } = string.Empty;

    /// <summary>True when the radio reports its power output.</summary>
    [ObservableProperty]
    public partial bool HasPowerOut { get; set; }

    /// <summary>Power output, "24 W".</summary>
    [ObservableProperty]
    public partial string PowerOutText { get; set; } = string.Empty;

    /// <summary>Power output on the faceplate bar, 0 to 1 of the radio's maximum.</summary>
    [ObservableProperty]
    public partial double PowerOutBar { get; set; }

    /// <summary>True when the radio reports ALC.</summary>
    [ObservableProperty]
    public partial bool HasAlc { get; set; }

    /// <summary>ALC on the bar, 0 to 1.</summary>
    [ObservableProperty]
    public partial double AlcBar { get; set; }

    /// <summary>"OK" or "High".</summary>
    [ObservableProperty]
    public partial string AlcText { get; set; } = string.Empty;

    /// <summary>Colour of <see cref="AlcText"/>.</summary>
    [ObservableProperty]
    public partial TextKind AlcKind { get; set; }

    /// <summary>True when the radio reports SWR.</summary>
    [ObservableProperty]
    public partial bool HasSwr { get; set; }

    /// <summary>SWR, "1.3".</summary>
    [ObservableProperty]
    public partial string SwrText { get; set; } = string.Empty;

    /// <summary>SWR on the faceplate bar: 1.0 empty, 3.0 and above full, caution from 2.0 at the middle.</summary>
    [ObservableProperty]
    public partial double SwrBar { get; set; }

    /// <summary>Colour of <see cref="SwrText"/>.</summary>
    [ObservableProperty]
    public partial TextKind SwrKind { get; set; }

    /// <summary>Manual offset entry.</summary>
    [ObservableProperty]
    public partial string ManualOffset { get; set; } = "1500";

    /// <summary>The radio's power setting, "50 W", for the bottom bar.</summary>
    [ObservableProperty]
    public partial string PowerText { get; set; } = string.Empty;

    /// <summary>True when the radio reports its power, so it can be changed here.</summary>
    [ObservableProperty]
    public partial bool HasPower { get; set; }

    /// <summary>"1 to 100 W".</summary>
    [ObservableProperty]
    public partial string PowerRange { get; set; } = string.Empty;

    /// <summary>What the operator typed in the power box.</summary>
    [ObservableProperty]
    public partial string PowerEntry { get; set; } = string.Empty;

    /// <summary>Why the power was not changed, or what the radio set instead; empty when it took it.</summary>
    [ObservableProperty]
    public partial string PowerMessage { get; set; } = string.Empty;

    /// <summary>
    /// The FlexRadio's paired amplifier and tuner for the bottom bar's button and flyout; <see cref="AccessoryPanel.None"/>
    /// hides it.
    /// </summary>
    [ObservableProperty]
    public partial AccessoryPanel Accessory { get; set; } = AccessoryPanel.None;

    /// <summary>Why the last amp or tuner change was not made; empty when it was.</summary>
    [ObservableProperty]
    public partial string AccessoryMessage { get; set; } = string.Empty;

    /// <summary>"Call CQ" or "Stop CQ".</summary>
    [ObservableProperty]
    public partial string CqText { get; set; } = Loc.T("Call CQ");


    /// <summary>True while transmitting.</summary>
    [ObservableProperty]
    public partial bool Transmitting { get; set; }

    /// <summary>"Tune", or "Stop tune" while the tone is on the air.</summary>
    [ObservableProperty]
    public partial string TuneText { get; set; } = Loc.T("Tune");

    /// <summary>True when Tune can be pressed: nothing else is being sent, or the tone is on and can be stopped.</summary>
    [ObservableProperty]
    public partial bool CanTune { get; set; } = true;

    /// <summary>"Receiving" or "Transmitting".</summary>
    [ObservableProperty]
    public partial string SlotLabel { get; set; } = Loc.T("Receiving");

    /// <summary>"2 s to next slot".</summary>
    [ObservableProperty]
    public partial string SlotRemaining { get; set; } = string.Empty;

    /// <summary>Slot progress 0 to 1.</summary>
    [ObservableProperty]
    public partial double SlotProgress { get; set; }

    /// <summary>The status lights in the top bar, one per connection.</summary>
    public ObservableCollection<IndicatorViewModel> Indicators { get; } = [];

    /// <summary>Words beside the status lights for what needs a look ("eQSL retrying +1"); empty when all is well.</summary>
    [ObservableProperty]
    public partial string StatusAttentionText { get; set; } = string.Empty;

    /// <summary>The worst health among the lights that need a look (colours their words).</summary>
    [ObservableProperty]
    public partial ServiceHealth StatusAttentionHealth { get; set; } = ServiceHealth.Ok;

    /// <summary>The colour of the one dot that stands for all the lights when the top bar is short of room.</summary>
    [ObservableProperty]
    public partial ServiceHealth StatusOverallHealth { get; set; } = ServiceHealth.Off;

    /// <summary>Every status light, one per line: the tooltip and screen-reader name.</summary>
    [ObservableProperty]
    public partial string StatusLightsTip { get; set; } = Loc.T("Connections");

    /// <summary>
    /// Updates the lights in place, and only what changed: snapshots come several times a second and a rebuilt list
    /// would flicker in the open list of connections.
    /// </summary>
    internal void ApplyLights(IReadOnlyList<IndicatorViewModel> lights)
    {
        for (var i = 0; i < lights.Count; i++)
        {
            if (i < Indicators.Count) { if (Indicators[i] != lights[i]) Indicators[i] = lights[i]; }
            else Indicators.Add(lights[i]);
        }
        while (Indicators.Count > lights.Count) Indicators.RemoveAt(Indicators.Count - 1);
        (StatusAttentionText, StatusAttentionHealth) = StatusLights.Attention(lights);
        StatusOverallHealth = StatusLights.Overall(lights);
        StatusLightsTip = StatusLights.Tip(lights);
    }

    /// <summary>
    /// Tests that set the lights themselves turn this on, so the live session's next snapshot does not put its own lights
    /// back between the test's <see cref="ApplyLights"/> and its check.
    /// </summary>
    internal bool HoldLightsForTests { get; set; }

    /// <summary>True in simulation.</summary>
    public bool Simulating => _host.Simulating;

    /// <summary>Window title.</summary>
    public string Title => (Simulating ? Loc.F("{0} · simulation", AppInfo.ProductName) : AppInfo.ProductName)
                           + (HasProfiles && _host.Settings.Current.Profile.Callsign is { Length: > 0 } call ? $" · {call}" : string.Empty);

    /// <summary>Mini mode: the small always-on-top strip.</summary>
    public MiniViewModel Mini { get; }

    /// <summary>The Hunt list alert bar is shown.</summary>
    [ObservableProperty]
    public partial bool HuntVisible { get; set; }

    /// <summary>"Alaska (KL7): KL7RA is on 40 m, heard 310 mi from you at -12 dB."</summary>
    [ObservableProperty]
    public partial string HuntText { get; set; } = string.Empty;

    /// <summary>"Go to 40 m", or empty when the station is on the band I am on.</summary>
    [ObservableProperty]
    public partial string HuntGoText { get; set; } = string.Empty;

    /// <summary>The Go to band button is shown.</summary>
    [ObservableProperty]
    public partial bool HuntCanGo { get; set; }

    private HuntSighting? _hunt;

    /// <summary>The "why is it quiet" line is shown: Operate view, two received slots with no decodes.</summary>
    [ObservableProperty]
    public partial bool QuietVisible { get; set; }

    /// <summary>"No decodes: the dial is on 14.090, not the usual FT8 frequency for 20 m."</summary>
    [ObservableProperty]
    public partial string QuietText { get; set; } = string.Empty;

    /// <summary>"Go to 14.074", or empty when the fix is not a frequency change.</summary>
    [ObservableProperty]
    public partial string QuietGoText { get; set; } = string.Empty;

    /// <summary>The Go to button is shown: the readout offers a frequency and nothing is on the air.</summary>
    [ObservableProperty]
    public partial bool QuietCanGo { get; set; }

    private QuietReadout? _quiet;

    /// <summary>Raised when the window should ask for the operator's attention (flash in the taskbar).</summary>
    public event Action? AttentionRequested;

    /// <summary>Raised when a dialog should open: "settings", "setup", "diagnostics", "about", "shortcuts", "feedback", "ranking", or "mini" for mini mode.</summary>
    public event Action<string>? OpenDialog;

    /// <summary>Applies a snapshot. UI thread.</summary>
    public void Apply(SessionSnapshot s)
    {
        var tonight = TonightRows(s);
        Operate.Units = SettingsMapper.Units(_host.Settings.Current);
        Operate.Ranking = SettingsMapper.ToRanking(_host.Settings.Current);
        Operate.ShowRepeats = _host.Settings.Current.Ranking.ShowRepeats;
        Operate.DoubleClickSwitches = _host.Settings.Current.Operating.DoubleClickSwitches;
        Operate.ShowCqModifier(_host.Settings.Current.Operating.CqModifier, SettingsMapper.ContestOf(_host.Settings.Current.Operating.Contest));
        Operate.Apply(s, tonight.Rows, tonight.Total);
        Wspr.Units = Operate.Units;
        Wspr.Apply(s);
        RefreshWsprVisibility(s.Mode);
        Contest.Apply(s.Contest, s.Band);
        // Ending the contest hides its tab: go back to Operate rather than show an empty view.
        if (!Contest.Visible && Tab == 5) Tab = 0;
        Reach.ApplyNeighbours(s.Neighbours, s.Band, _host.Settings.Current.PskReporter is { FeedEnabled: true, CompareNeighbours: true });
        BarShowsCqAndSlot = ShowCqAndSlotInBar(Tab);
        FillLookups(s);
        ApplyBandOpenings(s);
        if (_callers.Update(s.Waiting))
        {
            if (_host.Settings.Current.Operating.ChimeOnCaller) _host.Chime.Play(_host.Clock.UtcNow);
            var modeKey = Core.Logbook.LogModeKey.Of(s.Mode);
            foreach (var w in _callers.Fresh) _host.Notifications.Raise(NotificationText.Caller(w, s.Band, modeKey));
        }
        Raw.Units = Operate.Units;
        Raw.Apply(s.RawDecodes, s.Rank, s.Contact?.DxCall, keyboard: ModeInfo.IsKeyboard(s.Mode), band: s.Band);
        Logged.Apply(s.LastLogged);
        if (!ReferenceEquals(s.LastLogged, _lastLogged))
        {
            // A popped-out Log or Awards window stays current as contacts are logged.
            _lastLogged = s.LastLogged;
            if (s.LastLogged is not null && IsOut(3)) LogView.Refresh();
            if (s.LastLogged is not null && IsOut(4)) Awards.Refresh();
        }
        Frequency = FormatFrequency(s.DialHz);
        UpdateRemote(); // a sign-in notice on the remote indicator clears after a minute
        FollowBand(s.Band);
        Transmitting = s.Transmitting;
        OnAirText = s.TransmittingMessage is { Length: > 0 } msg ? Loc.F("ON AIR · {0}", msg) : Loc.T("ON AIR");
        var radio = s.Services.TryGetValue(ServiceNames.Radio, out var r) ? r : null;
        NoRadio = !s.Transmitting && radio is not null && radio.Health != ServiceHealth.Ok;
        NoRadioText = radio is null ? string.Empty : Loc.F("Radio not connected · {0}", radio.Message);
        CanChangeBand = !s.Transmitting;
        RefreshHuntGo(); // after CanChangeBand, so Go hides as soon as a transmission starts
        _quiet = s.Quiet;
        RefreshQuiet();
        CqText = s.CallingCq ? Loc.T("Stop CQ") : Loc.T("Call CQ");
        UpdateTune(s);
        UpdateAccessories();
        TxOffsetText = (s.TxOffsetAuto ? string.Empty : Loc.T("Manual · ")) + TxOffsetPicker.Describe(new TxOffsetChoice(s.TxOffsetHz, s.TxOffsetClear));
        TxOffsetShort = ShortOffset(s.TxOffsetHz, s.TxOffsetClear, s.TxOffsetAuto);
        // A line set by an operator action ("Added to your Hunt list", "not in the station list") stays for a few seconds;
        // the snapshot that the action itself publishes used to replace it before it could be read. A fault still shows.
        var (statusText, statusKind) = Status(s, SettingsMapper.Rtty(_host.Settings.Current));
        // Lost or unsaved settings outrank everything but a fault or a transmission.
        if (statusKind != TextKind.Critical && _host.Settings.Problem is { } settingsProblem) (statusText, statusKind) = (settingsProblem, TextKind.Caution);
        // After a first Esc in PSK or RTTY the bar keeps saying that the next Esc abandons, until the contact ends.
        if (s.Contact is not { Outcome: ContactOutcome.InProgress }) _escArmed = false;
        else if (_escArmed && s.Fault is null && !s.Transmitting) (statusText, statusKind) = (EscapeText(s.Contact, true), TextKind.Critical);
        if (DateTime.UtcNow >= _noteUntilUtc || statusKind == TextKind.Critical)
        {
            _applyingStatus = true;
            (StatusText, StatusKind) = (statusText, statusKind);
            _applyingStatus = false;
        }
        (MeterText, MeterWarningTip, MeterKind) = TxMeterText.Warning(s.TxMeters);
        ApplyMeters(TxMeterText.Strip(s.TxMetersLive, s.TxMeters, _host.RadioPower.Power?.MaxWatts, s.Wspr?.Beacon.EstimateWatts, _host.RadioPower.Power?.Watts));
        var lights = new List<IndicatorViewModel>();
        lights.Add(Indicator(Loc.N("Radio"), s, ServiceNames.Radio));
        lights.Add(Indicator(Loc.N("Audio"), s, ServiceNames.Audio));
        lights.Add(Indicator("QRZ", s, ServiceNames.Qrz));
        lights.Add(Indicator("eQSL", s, ServiceNames.Eqsl));
        // Shown only once set up: most operators have no Wavelog or Cloudlog site.
        if (s.Services.TryGetValue(ServiceNames.Cloudlog, out var logbook) && logbook.Health != ServiceHealth.Off)
            lights.Add(Indicator(Loc.N("Wavelog/Cloudlog"), s, ServiceNames.Cloudlog));
        if (s.Services.TryGetValue(ServiceNames.ClubLog, out var clubLog) && clubLog.Health != ServiceHealth.Off)
            lights.Add(Indicator("Club Log", s, ServiceNames.ClubLog));
        if (s.Services.TryGetValue(ServiceNames.HrdLog, out var hrdLog) && hrdLog.Health != ServiceHealth.Off)
            lights.Add(Indicator("HRDLog", s, ServiceNames.HrdLog));
        if (s.Services.TryGetValue(ServiceNames.Wsprnet, out var wsprnet) && wsprnet.Health != ServiceHealth.Off)
            lights.Add(Indicator("WSPRnet", s, ServiceNames.Wsprnet));
        if (s.Services.TryGetValue(ServiceNames.Mqtt, out var mqtt) && mqtt.Health != ServiceHealth.Off)
            lights.Add(Indicator("MQTT", s, ServiceNames.Mqtt));
        // Shown only when a contact could not be sent to a logger (N3FJP not running, a bad address).
        if (s.Services.TryGetValue(ServiceNames.Loggers, out var loggers) && loggers.Health is ServiceHealth.Down or ServiceHealth.Degraded)
            lights.Add(Indicator(Loc.N("Loggers"), s, ServiceNames.Loggers));
        // Shown only when the ADIF log copy cannot be written (disk full, folder gone).
        if (s.Services.TryGetValue(ServiceNames.LogCopy, out var logCopy) && logCopy.Health is ServiceHealth.Down or ServiceHealth.Degraded)
            lights.Add(Indicator(Loc.N("Log copy"), s, ServiceNames.LogCopy));
        lights.Add(Indicator(Loc.N("PSK Reporter"), s, ServiceNames.Psk));
        lights.Add(Indicator("RBN", s, ServiceNames.Rbn));
        lights.Add(Indicator("POTA", s, ServiceNames.Pota));
        // Shown only once turned on: the cluster is off until the operator picks a node.
        if (s.Services.TryGetValue(ServiceNames.Cluster, out var cluster) && cluster.Health != ServiceHealth.Off)
            lights.Add(Indicator(Loc.N("DX cluster"), s, ServiceNames.Cluster));
        if (!HoldLightsForTests) ApplyLights(lights);
        // The band or mode changed (or a minute passed): the cluster list's Go to buttons and ages follow.
        if (s.Band != _clusterBand || s.Mode != _clusterMode || _host.Clock.UtcNow - _clusterFilled > TimeSpan.FromSeconds(30))
        {
            (_clusterBand, _clusterMode, _clusterFilled) = (s.Band, s.Mode, _host.Clock.UtcNow);
            if (Showing(4)) Awards.FillClusterSpots();
        }
        var offset = s.ClockOffsetSeconds;
        ClockKind = offset is { } o && Math.Abs(o) > _host.Settings.Current.Operating.ClockBlockSeconds ? TextKind.Critical
            : offset is { } o2 && Math.Abs(o2) > ClockEstimate.WarnSeconds ? TextKind.Caution : TextKind.Normal;
        ClockTip = ClockTipText(offset, _host.CorrectedClock.Correction);
        if (Showing(2)) Reach.Refresh();
        Mini.Refresh(SelectedBand, SelectedMode);
    }

    /// <summary>The clock tooltip: the offset left, and the correction Costas applies to the PC clock, if any.</summary>
    public static string ClockTipText(double? offsetSeconds, TimeSpan correction)
    {
        var left = offsetSeconds is { } o ? Loc.F("Clock offset {0:+0.00;-0.00} s.", o) : Loc.T("Clock offset not measured yet.");
        return correction == TimeSpan.Zero ? left
            : correction > TimeSpan.Zero
                ? Loc.F("{0} Your PC clock is {1:0.00} s slow; Costas corrects for it from internet time.", left, Math.Abs(correction.TotalSeconds))
                : Loc.F("{0} Your PC clock is {1:0.00} s fast; Costas corrects for it from internet time.", left, Math.Abs(correction.TotalSeconds));
    }

    /// <summary>Called every 200 ms: clock and slot progress.</summary>
    public void Tick()
    {
        var now = _host.Clock.UtcNow;
        ClockText = now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";
        var mode = _host.Session.Config.Mode;
        if (ModeInfo.HasSlots(mode))
        {
            var len = ModeInfo.SlotLength(mode);
            var start = SlotMath.SlotStart(now, mode);
            var into = now - start;
            SlotProgress = into / len;
            var left = (int)Math.Ceiling((len - into).TotalSeconds);
            SlotRemaining = Loc.F("{0} s to next slot", left);
            SlotLabel = _host.Session.Snapshot.InTransmitSlot(now) ? Loc.T("Transmitting") : Loc.T("Receiving");
        }
        else
        {
            SlotProgress = 0;
            SlotRemaining = Loc.T("Reading continuously");
            SlotLabel = Transmitting ? Loc.T("Transmitting") : Loc.T("Receiving");
        }
        UpdateTune(_host.Session.Snapshot);
        Operate.Tick();
        Wspr.Tick(now);
        Logged.Tick();
        _host.LogHold.Tick();
        Mini.Refresh(SelectedBand, SelectedMode);
    }

    partial void OnSelectedBandChoiceChanged(BandChoiceViewModel? value)
    {
        // The menu clears its selection while the rows are refilled; that is not a choice.
        if (value is not null) SelectedBand = value.Name;
    }

    partial void OnSelectedBandChanged(string? value)
    {
        SelectedBandChoice = Bands.FirstOrDefault(b => b.Name == value);
        if (_updatingBand || value is null) return;
        var band = value.Replace(" ", string.Empty, StringComparison.Ordinal);
        ModeInfo.TryParse(SelectedMode, out var mode);
        if (_host.Session.BeaconOn)
        {
            // A running beacon is not stopped by a click: ask, and keep the old band shown meanwhile.
            Wspr.AskLeave(band, mode);
            FollowBand(_host.Session.Config.Band);
            return;
        }
        _ = _host.SetBandAsync(band, mode);
    }

    // The band menu shows the band the session is on, whoever changed it (the operator turning the radio's band knob too).
    private void FollowBand(string band)
    {
        var shown = BandPlan.Display(band);
        if (shown == SelectedBand) return;
        _updatingBand = true;
        // A band the radio went to that has no FT8/FT4 frequency for this mode (2 m) still gets a row, so the menu says it;
        // the row goes again once the radio leaves that band.
        ModeInfo.TryParse(SelectedMode, out var mode);
        if (!Bands.Select(b => b.Band).SequenceEqual(BandPlan.WithBand(_host.Frequencies.Bands(mode), band).Select(b => b.ToLowerInvariant())))
            RefreshBands(mode, band);
        SelectedBand = shown;
        _updatingBand = false;
    }

    partial void OnSelectedModeChanged(string value)
    {
        if (_updatingBand) return;
        ModeInfo.TryParse(value, out var mode);
        if (_host.Session.BeaconOn)
        {
            // Leaving WSPR ends the beacon: ask first, and keep WSPR shown meanwhile.
            Wspr.AskLeave(SelectedBand?.Replace(" ", string.Empty, StringComparison.Ordinal) ?? _host.Session.Config.Band, mode);
            _updatingBand = true;
            SelectedMode = ModeInfo.Name(_host.Session.Config.Mode);
            _updatingBand = false;
            return;
        }
        RefreshBands(mode);
        var band = SelectedBand?.Replace(" ", string.Empty, StringComparison.Ordinal) ?? "20m";
        if (_host.Frequencies.Find(band, mode) is null) band = _host.Frequencies.Bands(mode).FirstOrDefault() ?? band;
        _ = _host.SetBandAsync(band, mode);
        _updatingBand = true;
        SelectedBand = BandPlan.Display(band);
        _updatingBand = false;
    }

    /// <summary>False on the Operate view, whose contact card always has Call CQ and the countdown.</summary>
    public static bool ShowCqAndSlotInBar(int tab) => tab != 0;

    private static readonly string[] TabNames = ["operate", "raw_decodes", "reach", "log", "awards", "contest"];

    partial void OnTabChanged(int value)
    {
        BarShowsCqAndSlot = ShowCqAndSlotInBar(value);
        RefreshQuiet();
        if (value >= 0 && value < TabNames.Length) _host.Usage.Count("view_opened", Prop("view", TabNames[value]));
        RefreshView(value);
        RefreshWsprVisibility(_host.Session.Config.Mode);
    }

    // In WSPR mode the Operate tab shows the WSPR screen: there are no contacts, no Next in line and no calling.
    private void RefreshWsprVisibility(Mode mode)
    {
        var wspr = ModeInfo.IsWspr(mode);
        Wspr.Visible = Tab == 0 && wspr;
        ShowOperate = Tab == 0 && !wspr;
    }

    // ---------------------------------------------------------------- WSPR (IWsprCommands)

    Task<string?> IWsprCommands.StartBeaconAsync() => _host.Session.StartBeaconAsync();

    void IWsprCommands.StopBeacon() => _host.Session.StopBeacon(null);

    void IWsprCommands.ImHere() => _host.Session.NoteWsprPresence();

    Data.Settings.WsprOptions IWsprCommands.Options => _host.Settings.Current.Profile.Wspr;

    void IWsprCommands.UpdateOptions(Action<Data.Settings.WsprOptions> change) => _host.Settings.Update(s => change(s.Profile.Wspr));

    void IWsprCommands.LeaveWspr(string band, Mode mode)
    {
        _host.Session.StopBeacon(Loc.T("Beacon stopped: you changed band or mode."));
        _ = _host.SetBandAsync(band, mode);
    }

    private LoggedContact? _lastLogged;

    private void RefreshView(int tab)
    {
        if (tab == 2)
        {
            Reach.Band = _host.Session.Config.Band;
            Reach.Mode = ModeInfo.Name(_host.Session.Config.Mode);
            Reach.Refresh();
        }
        if (tab == 3) LogView.Refresh();
        if (tab == 4) Awards.Refresh();
    }

    // ------------------------------------------------------------ commands

    /// <inheritdoc />
    public void Call(string call)
    {
        Activity();
        _host.Usage.Count("station_called", Prop("mode", SelectedMode));
        _ = CallAsync(call);
    }

    // Back on the UI thread after the session has ended any contact with another station and called this one.
    private async Task CallAsync(string call)
    {
        if (!await _host.Session.CallStationAsync(call)) StatusText = Loc.F("{0} is not in the station list.", call);
    }

    /// <inheritdoc />
    public void CallWhenFree(string call, bool on)
    {
        Activity();
        if (on) _host.Usage.Count("call_when_free", Prop("mode", SelectedMode));
        _host.Session.SetCallWhenFree(call, on);
    }

    /// <inheritdoc />
    public void SetAutoCall(bool on)
    {
        Activity();
        _escArmed = false;
        if (on) _host.Usage.Count("auto_call_started", Prop("mode", SelectedMode));
        _host.Session.SetAutoCall(on);
    }

    /// <inheritdoc />
    public void Answer(string call)
    {
        Activity();
        _host.Usage.Count("caller_answered", Prop("mode", SelectedMode));
        _host.Session.AnswerCaller(call);
    }

    /// <inheritdoc />
    public void AnswerAfter(string call)
    {
        Activity();
        _host.Session.AnswerAfterThisContact(call);
    }

    /// <inheritdoc />
    public void DismissCaller(string call)
    {
        Activity();
        _host.Usage.Count("caller_dismissed", Prop("mode", SelectedMode));
        _host.Session.DismissCaller(call);
    }

    /// <inheritdoc />
    [RelayCommand]
    public void Resend()
    {
        Activity();
        _host.Session.Resend();
    }

    /// <inheritdoc />
    [RelayCommand]
    public void LogNow()
    {
        Activity();
        if (_host.Session.Snapshot.Contact?.CanLogNow == true) _host.Session.LogNow();
    }

    /// <inheritdoc />
    public void RestartHoundCall()
    {
        Activity();
        _host.Session.RestartHoundCallLimit();
    }

    /// <inheritdoc />
    public void Abandon()
    {
        _ = _host.Session.AbandonAsync();
    }

    /// <inheritdoc />
    public void JumpTo(int step)
    {
        Activity();
        _host.Session.JumpTo(step);
    }

    // Stations newly heard get their place from earlier QRZ lookups kept in the local cache (a database read off the UI
    // thread, never the network). Then the stations on screen are queued for QRZ: the one in a contact and those calling
    // me first, then Next in line, Watching and Repeats. The queue asks QRZ about each call at most once per run, and the cache
    // keeps the answer across runs.
    private void FillLookups(SessionSnapshot s)
    {
        var fresh = s.Stations.Select(x => x.Call).Where(c => _cacheChecked.Add(c) && !_host.Session.HasLookup(c)).ToList();
        if (fresh.Count > 0) _ = Task.Run(() => _host.Qrz.FillFromCache(fresh));
        if (s.Contact?.DxCall is { } dx) _host.Qrz.RequestLookup(dx, urgent: true);
        foreach (var w in s.Waiting) _host.Qrz.RequestLookup(w.Call, urgent: true);
        foreach (var r in s.Rank.Line.Take(OperateViewModel.MaxLine)) _host.Qrz.RequestLookup(r.Station.Call, urgent: false);
        foreach (var r in s.Rank.Watching.Take(OperateViewModel.MaxWatching)) _host.Qrz.RequestLookup(r.Station.Call, urgent: false);
        foreach (var r in s.Rank.Worked.Take(OperateViewModel.MaxRepeats)) _host.Qrz.RequestLookup(r.Station.Call, urgent: false);
    }

    /// <inheritdoc />
    public void Lookup(string call) => _host.Qrz.RequestLookup(call, urgent: true);

    /// <inheritdoc />
    public void OpenReach() => SelectTab(2);

    /// <inheritdoc />
    public void OpenLog() => SelectTab(3);

    /// <inheritdoc />
    public void OpenRankingSettings() => OpenDialog?.Invoke("ranking");

    /// <inheritdoc />
    public void Hunt(HuntTarget target)
    {
        var countries = _host.Countries;
        if (_host.Hunt.Targets.Contains(target))
        {
            StatusText = Loc.F("{0} is already on your Hunt list.", target.Describe(countries));
            return;
        }
        _host.Settings.Update(s => s.Hunt.Targets.Add(HuntService.ToEntry(target)));
        _host.Usage.Count("hunt_added");
        StatusText = Loc.F("Added {0} to your Hunt list. Change it in Settings, Hunt list.", target.Describe(countries));
        StatusKind = TextKind.Normal;
    }

    /// <inheritdoc />
    public void Block(Core.Blocking.BlockedCall entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (SettingsMapper.BlockList(_host.Settings.Current).Entries.Contains(entry))
        {
            StatusText = Loc.F("{0} is already blocked.", entry.Describe());
            return;
        }
        _host.Settings.Update(s => s.Blocked.Add(SettingsMapper.ToEntry(entry)));
        _host.Usage.Count("call_blocked");
        StatusText = Loc.F("Blocked {0}: Costas hides it and never answers it there. Undo in Settings, Blocked calls.", entry.Describe());
        StatusKind = TextKind.Normal;
    }

    // A Hunt list entry was heard: the bar, mini mode and the phone say so; a desktop notification, the chime and the
    // taskbar flash when wanted.
    private void ShowHunt(HuntSighting s)
    {
        _hunt = s;
        HuntText = AlertText(s);
        RefreshHuntGo();
        HuntVisible = true;
        Mini.ShowHunt(HuntText);
        _host.Notifications.Raise(NotificationText.Hunt(s, _host.Countries, SettingsMapper.Units(_host.Settings.Current)));
        if (_host.Settings.Current.Hunt.Sound)
        {
            _host.Chime.Play(_host.Clock.UtcNow);
            AttentionRequested?.Invoke();
        }
    }

    /// <summary>
    /// A desktop notification was clicked: Operate, with the station selected when it is in Next in line. The window
    /// comes forward separately. Nothing is called, sent or retuned.
    /// </summary>
    public void ShowFromNotification(string call)
    {
        SelectTab(0);
        Operate.SelectCall(call);
    }

    private string AlertText(HuntSighting s) =>
        Core.Hunting.HuntText.Alert(s, _host.Countries, SettingsMapper.Units(_host.Settings.Current));

    private void RefreshHuntGo()
    {
        if (_hunt is not { } h) return;
        var here = string.Equals(h.Heard.Band, _host.Session.Config.Band, StringComparison.OrdinalIgnoreCase)
                   && h.Heard.ModeKey == ModeInfo.Name(_host.Session.Config.Mode);
        HuntCanGo = !here && CanChangeBand;
        HuntGoText = Loc.F("Go to {0}", BandPlan.Display(h.Heard.Band)) + (h.Heard.ModeKey == SelectedMode ? string.Empty : $" {h.Heard.ModeKey}");
    }

    /// <summary>Changes to the band (and mode) the hunted station was heard on. Nothing is sent.</summary>
    [RelayCommand]
    private void HuntGo()
    {
        if (_hunt is not { } h || !ModeInfo.TryParse(h.Heard.ModeKey, out var mode)) return;
        if (GoToBand(h.Heard.Band, mode, "hunt_go")) HuntCanGo = false;
    }

    // The explicit "Go to" buttons (a Hunt alert, a cluster spot) change band, and mode if needed, through the band
    // menu's path: never under a transmission, only to a band in the band list. Nothing is sent and nobody is called.
    private bool GoToBand(string band, Mode mode, string usage)
    {
        // The button can be a tick behind the radio: never change band under a transmission.
        if (!CanChangeBand || _host.Session.Snapshot.Transmitting)
        {
            StatusText = Loc.T("Wait until this transmission ends to change band.");
            return false;
        }
        Activity();
        var modeKey = ModeInfo.Name(mode);
        if (_host.Frequencies.Find(band, mode) is null)
        {
            StatusText = Loc.F("{0} {1} is not in the band list.", BandPlan.Display(band), modeKey);
            return false;
        }
        if (modeKey != SelectedMode)
        {
            _updatingBand = true;
            SelectedMode = modeKey;
            RefreshBands(mode);
            _updatingBand = false;
        }
        _ = _host.SetBandAsync(band, mode);
        _host.Usage.Count(usage);
        return true;
    }

    // The cluster is set up (on, with a node), so its list says what it found rather than how to turn it on.
    private bool ClusterOn => _host.Settings.Current.DxCluster is { Enabled: true } c && c.Host.Trim().Length > 0;

    private string _clusterBand = string.Empty;
    private Mode _clusterMode;
    private DateTime _clusterFilled;

    // The line belongs to the Operate view only; it follows the snapshot, so it goes the moment anything decodes.
    private void RefreshQuiet()
    {
        QuietVisible = _quiet is not null && Tab == 0;
        QuietText = _quiet?.Text ?? string.Empty;
        QuietGoText = _quiet?.GoToText ?? string.Empty;
        QuietCanGo = _quiet?.GoToDialHz is not null && CanChangeBand;
    }

    /// <summary>
    /// The readout's "Go to 14.074": tunes to the usual frequency (and USB data) through the same path as a frequency typed
    /// in the frequency menu. Only ever run from the operator's click; the readout itself never changes the radio.
    /// </summary>
    [RelayCommand]
    private async Task QuietGoAsync()
    {
        if (_quiet?.GoToDialHz is not { } hz || !CanChangeBand) return;
        Activity();
        if (await _host.TuneDialAsync(hz) is { } refused) StatusText = refused;
    }

    /// <summary>Hides the Hunt alert.</summary>
    [RelayCommand]
    private void HuntDismiss()
    {
        _hunt = null;
        HuntVisible = false;
        Mini.ShowHunt(null);
    }

    /// <inheritdoc />
    public void RetryUpload(long qsoId)
    {
        // Only a failed or waiting upload: re-queuing one already in QRZ uploads a duplicate, and one never meant for
        // QRZ (no logbook set up) would wait forever.
        var state = _host.Qsos.Get(qsoId)?.UploadState;
        if (state is not (Data.Log.UploadState.Failed or Data.Log.UploadState.Queued)) return;
        _host.Uploads.Enqueue(qsoId, "qrz", _host.Clock.UtcNow);
        _host.Qrz.RetryUploadsNow();
    }

    /// <inheritdoc />
    [RelayCommand]
    public void ToggleCq()
    {
        Activity();
        if (!_host.Session.Snapshot.CallingCq) _host.Usage.Count("cq_started", Prop("mode", SelectedMode));
        _host.Session.ToggleCq();
    }

    /// <inheritdoc />
    public void SendMacro(int key)
    {
        Activity();
        _escArmed = false;
        _host.Session.SendMacro(key);
        _host.Usage.Count("macro_sent", new Dictionary<string, object> { ["mode"] = SelectedMode, ["key"] = key });
    }

    /// <inheritdoc />
    public string? KeyboardEnter(string typed, bool onAir)
    {
        Activity();
        _escArmed = false;
        return _host.Session.KeyEnter(typed, onAir);
    }

    /// <inheritdoc />
    public bool KeyboardType(char c)
    {
        Activity();
        return _host.Session.TypeKey(c);
    }

    /// <inheritdoc />
    public void KeyboardListen(int hz)
    {
        if (ModeInfo.IsKeyboard(_host.Session.Config.Mode)) _host.Keyboard.Listen(hz);
    }

    /// <inheritdoc />
    public void KeyboardBackspace()
    {
        Activity();
        _host.Session.BackspaceKey();
    }

    /// <inheritdoc />
    public void Capture(Core.Keyboard.ExchangeField field, string word) => _host.Session.CaptureWord(field, word);

    /// <summary>How long a Tune tone lasts unless stopped sooner (the Tune watchdog).</summary>
    public const double TuneSeconds = 10;

    private bool Tuning(SessionSnapshot s) => TuneState.Tuning(s, _host.Clock.UtcNow);

    private void UpdateTune(SessionSnapshot s)
    {
        TuneText = Tuning(s) ? Loc.T("Stop tune") : Loc.T("Tune");
        CanTune = TuneState.CanTune(s, _host.Clock.UtcNow);
    }

    /// <summary>
    /// Tune: starts the radio's own tuner, or a steady tone when the radio has none; Stop tune while either is going.
    /// </summary>
    [RelayCommand]
    private async Task TuneAsync()
    {
        Activity();
        if (Tuning(_host.Session.Snapshot))
        {
            await _host.Session.HaltAsync();
            return;
        }
        _host.Usage.Count("tune");
        await _host.Session.TuneAsync(TuneSeconds);
    }

    /// <inheritdoc />
    public void SetCqModifier(string modifier)
    {
        Activity();
        var o = _host.Settings.Current.Operating;
        if (o.CqModifier == modifier && o.Contest.Length == 0) return;
        // Picking a plain modifier ends a contest: everything goes back to the standard exchange.
        _host.Settings.Update(s =>
        {
            s.Operating.CqModifier = modifier;
            s.Operating.Contest = string.Empty;
        });
    }

    /// <summary>Raised to ask for my exchange before a contest starts (the contest to start).</summary>
    public event Action<Core.Contests.ContestId>? ContestExchangeNeeded;

    /// <inheritdoc />
    public void SetContest(Core.Contests.ContestId contest)
    {
        Activity();
        if (Core.Contests.ContestInfo.Of(contest) is not { } info)
        {
            _host.Settings.Update(s => s.Operating.Contest = string.Empty);
            return;
        }
        var o = _host.Settings.Current;
        var saved = o.Profile.ContestExchanges.GetValueOrDefault(contest.ToString());
        // Asked once: a saved exchange that can still be sent starts the contest at once.
        if (info.Exchange != Core.Contests.ContestExchangeKind.Grid && (saved is null || Core.Contests.ContestExchange.Problem(info, saved, o.Profile.Grid) is not null))
        {
            ContestExchangeNeeded?.Invoke(contest);
            return;
        }
        StartContest(contest, saved ?? string.Empty);
    }

    /// <summary>Starts (or carries on) a contest with my exchange. Picking it again within four days carries on the same log.</summary>
    public void StartContest(Core.Contests.ContestId contest, string exchange)
    {
        var name = contest.ToString();
        var now = DateTime.UtcNow;
        _host.Usage.Track("contest_start", "contest", name);
        _host.Settings.Update(s =>
        {
            s.Operating.Contest = name;
            s.Profile.ContestExchanges[name] = Core.Contests.ContestExchange.Tidy(exchange);
            if (s.Operating.ContestSinceFor != name || s.Operating.ContestSinceUtc is not { } since || now - since > TimeSpan.FromDays(4))
            {
                s.Operating.ContestSinceUtc = now;
                s.Operating.ContestSinceFor = name;
            }
        });
    }

    private string? _profileShown;

    // A switch to another profile (another operator) during a contest sends that profile's exchange. One it has no
    // exchange for, or one it cannot send, would only be refused when transmitting, so it is asked for at once.
    private void AskExchangeAfterProfileSwitch(AppSettings s)
    {
        var changed = _profileShown is not null && _profileShown != s.Profile.Id;
        _profileShown = s.Profile.Id;
        if (changed && ExchangeMissing(s) is { } id) ContestExchangeNeeded?.Invoke(id);
    }

    /// <summary>The contest running when the active profile has no exchange for it that can be sent; else null.</summary>
    internal static Core.Contests.ContestId? ExchangeMissing(AppSettings s)
    {
        var id = SettingsMapper.ContestOf(s.Operating.Contest);
        if (id == Core.Contests.ContestId.None) return null;
        if (Core.Contests.ContestInfo.Of(id) is not { } info || info.Exchange == Core.Contests.ContestExchangeKind.Grid) return null;
        var saved = s.Profile.ContestExchanges.GetValueOrDefault(id.ToString());
        return saved is null || Core.Contests.ContestExchange.Problem(info, saved, s.Profile.Grid) is not null ? id : null;
    }

    /// <inheritdoc />
    public void ChangeContestExchange()
    {
        if (SettingsMapper.ContestOf(_host.Settings.Current.Operating.Contest) is var id && id != Core.Contests.ContestId.None)
            ContestExchangeNeeded?.Invoke(id);
    }

    /// <summary>Raised to save the Cabrillo text: suggested file name and the text.</summary>
    public event Action<string, string>? CabrilloReady;

    /// <inheritdoc />
    public void ExportCabrillo()
    {
        if (_host.Session.Snapshot.Contest is not { } c) return;
        var s = _host.Settings.Current;
        var text = Core.Contests.CabrilloLog.Write(c.Info, s.Profile.Callsign.Trim().ToUpperInvariant(), c.MyExchange, s.Profile.PowerWatts, c.Score,
            Loc.F("Costas {0}", Core.AppInfo.Version));
        CabrilloReady?.Invoke($"{s.Profile.Callsign.Trim().ToUpperInvariant().Replace('/', '-')}-{c.Info.CabrilloName}.log", text);
    }

    /// <summary>Halt Tx: always enabled.</summary>
    [RelayCommand]
    private void Halt()
    {
        _ = _host.Session.HaltAsync();
    }

    /// <summary>Automatic Tx offset.</summary>
    [RelayCommand]
    private void OffsetAuto()
    {
        _host.Session.SetTxOffset(null);
        _host.Settings.Update(s => s.Operating.TxOffset = "auto");
    }

    /// <summary>Manual Tx offset.</summary>
    [RelayCommand]
    private void OffsetManual()
    {
        if (!int.TryParse(ManualOffset, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hz) || hz < 200 || hz > 2900)
        {
            StatusText = Loc.T("The offset must be between 200 and 2900 Hz.");
            return;
        }
        _host.Session.SetTxOffset(hz);
        _host.Settings.Update(s => s.Operating.TxOffset = hz.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Sets the radio's power to what was typed.</summary>
    [RelayCommand]
    private Task PowerSet()
    {
        if (!int.TryParse(PowerEntry, NumberStyles.Integer, CultureInfo.InvariantCulture, out var w))
        {
            PowerMessage = Loc.T("Type the power in watts, such as 50.");
            return Task.CompletedTask;
        }
        return SetPowerAsync(w);
    }

    /// <summary>Steps the radio's power up or down by the watts given ("5" or "-5").</summary>
    [RelayCommand]
    private Task PowerStep(string step)
    {
        if (_host.RadioPower.Power is not { } p || !int.TryParse(step, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var d)) return Task.CompletedTask;
        return SetPowerAsync(Math.Clamp(p.Watts + d, p.MinWatts, p.MaxWatts));
    }

    private async Task SetPowerAsync(int watts)
    {
        PowerMessage = await _host.RadioPower.SetAsync(watts) ?? string.Empty;
        UpdatePower();
    }

    private void ApplyMeters(TxMeterStrip? m)
    {
        HasMeters = m is not null;
        if (m is null) return;
        MeterTip = m.Tip;
        HasPowerOut = m.Watts is not null;
        PowerOutText = m.Watts ?? string.Empty;
        PowerOutBar = m.WattsBar;
        HasAlc = m.Alc is not null;
        AlcText = m.Alc ?? string.Empty;
        AlcBar = m.AlcBar;
        AlcKind = m.AlcKind;
        HasSwr = m.Swr is not null;
        SwrText = m.Swr ?? string.Empty;
        SwrBar = m.SwrBar;
        SwrKind = m.SwrKind;
    }

    private void UpdateAccessories()
    {
        var next = AccessoryPanel.From(_host.Accessories.Current, _host.Accessories.CanChange);
        if (next != Accessory) Accessory = next;
    }

    /// <summary>Puts the FlexRadio's amplifier in operate.</summary>
    [RelayCommand]
    private Task AmpOperate() => ChangeAccessoryAsync(() => _host.Accessories.SetAmpOperateAsync(true));

    /// <summary>Puts the FlexRadio's amplifier in standby.</summary>
    [RelayCommand]
    private Task AmpStandby() => ChangeAccessoryAsync(() => _host.Accessories.SetAmpOperateAsync(false));

    /// <summary>Puts the FlexRadio's tuner in operate.</summary>
    [RelayCommand]
    private Task TunerOperate() => ChangeAccessoryAsync(() => _host.Accessories.SetTunerOperateAsync(true));

    /// <summary>Puts the FlexRadio's tuner in standby.</summary>
    [RelayCommand]
    private Task TunerStandby() => ChangeAccessoryAsync(() => _host.Accessories.SetTunerOperateAsync(false));

    /// <summary>Bypasses the FlexRadio's tuner.</summary>
    [RelayCommand]
    private Task TunerBypass() => ChangeAccessoryAsync(() => _host.Accessories.SetTunerBypassAsync(true));

    /// <summary>Puts the FlexRadio's tuner back in line.</summary>
    [RelayCommand]
    private Task TunerInLine() => ChangeAccessoryAsync(() => _host.Accessories.SetTunerBypassAsync(false));

    private async Task ChangeAccessoryAsync(Func<Task<string?>> change)
    {
        Activity();
        AccessoryMessage = await change() ?? string.Empty;
        UpdateAccessories();
    }

    private void UpdatePower()
    {
        var p = _host.RadioPower.Power;
        HasPower = p is not null;
        PowerText = p is null ? string.Empty : $"{p.Watts} W";
        PowerRange = p is null ? string.Empty : Loc.F("{0} to {1} W", p.MinWatts, p.MaxWatts);
        if (p is not null) PowerEntry = p.Watts.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Opens a dialog by name.</summary>
    [RelayCommand]
    private void Open(string name) => OpenDialog?.Invoke(name);

    // One usage property: counted per value (each view, window or mode is its own counted event).
    private static Dictionary<string, object> Prop(string key, string value) => new() { [key] = value };

    /// <summary>Counts a window being opened (Settings, Mini mode…) in the anonymous usage statistics.</summary>
    public void TrackWindow(string name) => _host.Usage.Count("window_opened", Prop("window", name));

    /// <summary>Switches view.</summary>
    [RelayCommand]
    private void ShowTab(string index) => SelectTab(int.Parse(index, CultureInfo.InvariantCulture));

    /// <summary>Selects a tab; for a view in its own window that also brings the window to the front.</summary>
    public void SelectTab(int tab)
    {
        Tab = tab;
        if (IsOut(tab)) PanelOutChanged?.Invoke(tab, true);
    }

    /// <summary>
    /// Esc: once both reports are exchanged, the first press stops transmitting but keeps the contact (the DX's RR73 is
    /// still logged) and a second press abandons it; otherwise it abandons at once. It also closes the station details
    /// strip; that never changes what it does to the radio.
    /// </summary>
    public void Escape()
    {
        Operate.CloseDetails();
        var s = _host.Session.Snapshot;
        if (ModeInfo.IsKeyboard(s.Mode))
        {
            // PSK and RTTY: the first Esc stops the over and keeps the contact, the second abandons.
            var action = EscapeDecision(s, _escArmed);
            if (action == EscapeAction.Abandon)
            {
                _escArmed = false;
                _ = _host.Session.AbandonAsync();
                return;
            }
            _escArmed = action == EscapeAction.HaltAndArm;
            _ = _host.Session.HaltAsync();
            (StatusText, StatusKind) = (EscapeText(s.Contact, _escArmed), TextKind.Critical);
            return;
        }
        var c = s.Contact;
        if (c is { Outcome: ContactOutcome.InProgress, Held: false } && c.ReportSent is not null && c.ReportReceived is not null)
        {
            _ = _host.Session.HoldAsync();
            StatusText = Loc.T("Transmitting stopped. Still listening to ") + c.DxCall + Loc.T(": its RR73 will be logged. Ctrl+R carries on, Esc again abandons.");
            StatusKind = TextKind.Critical;
            return;
        }
        _ = _host.Session.AbandonAsync();
    }

    /// <summary>What Esc does.</summary>
    internal enum EscapeAction
    {
        /// <summary>Stop transmitting; nothing else.</summary>
        Halt,

        /// <summary>Stop transmitting and keep the contact; the next Esc abandons it.</summary>
        HaltAndArm,

        /// <summary>Abandon the contact (which also stops transmitting).</summary>
        Abandon,
    }

    /// <summary>
    /// What Esc does now. PSK and RTTY: the first Esc stops the over on the air and keeps the contact; the second
    /// abandons it. A contact with both reports exchanged also asks for a second Esc. Otherwise Esc abandons.
    /// </summary>
    internal static EscapeAction EscapeDecision(SessionSnapshot s, bool armed)
    {
        var inContact = s.Contact is { Outcome: ContactOutcome.InProgress };
        if (s.KeyboardTx.Active) return inContact ? EscapeAction.HaltAndArm : EscapeAction.Halt;
        if (armed && inContact) return EscapeAction.Abandon;
        if (s.Contact is { Outcome: ContactOutcome.InProgress, ReportSent: not null, ReportReceived: not null }) return EscapeAction.HaltAndArm;
        return EscapeAction.Abandon;
    }

    // The bottom bar after an Esc that did not abandon.
    internal static string EscapeText(ContactView? contact, bool armed) => armed && contact is { } c
        ? Loc.F("Transmitting stopped. Press Esc again to abandon the contact with {0}.", c.DxCall)
        : Loc.T("Transmitting stopped.");

    /// <summary>Any key or click: resets the Tx watchdog, and makes the desk the control point again.</summary>
    public void Activity()
    {
        _host.Remote.Control.DeskActivity();
        _host.Session.Activity();
    }

    private void ApplySettings()
    {
        var s = _host.Settings.Current;
        UpdateProfile(s);
        LogView.RefreshWavelog();
        // Another profile may be another callsign, whose log the Log view then shows (Settings' Apply leaves it on screen).
        if (Tab == 3 || IsOut(3)) LogView.Refresh();
        AskExchangeAfterProfileSwitch(s);
        Operate.ShowRttyReverse(s.Operating.RttyReverse);
        Operate.ShowKeyboardAfc(s.Operating.KeyboardAfc);
        Operate.Layout = OperateViewModel.Layouts.Contains(s.Appearance.Layout) ? s.Appearance.Layout : "automatic";
        _updatingBand = true;
        SelectedMode = s.Operating.Mode;
        ModeInfo.TryParse(s.Operating.Mode, out var mode);
        RefreshBands(mode);
        SelectedBand = BandPlan.Display(s.Operating.Band);
        if (int.TryParse(s.Operating.TxOffset, out var hz)) ManualOffset = hz.ToString(CultureInfo.InvariantCulture);
        _updatingBand = false;
        RefreshSavedDials();
        Reach.MyCall = s.Profile.Callsign;
        Reach.MyGrid = s.Profile.Grid;
        Reach.Units = SettingsMapper.Units(s);
        var reachModeChanged = Reach.Mode != ModeInfo.Name(mode);
        Reach.Mode = ModeInfo.Name(mode);
        // Settings are written often (after every transmission with automatic Tx level): refill the band list only when
        // it changes, and keep the band shown. Clearing it made the drop-down write a null band into the Reach view.
        var bands = _host.Frequencies.Bands(mode);
        if (!Reach.Bands.SequenceEqual(bands))
        {
            var shown = Reach.Band;
            Reach.Bands.Clear();
            foreach (var b in bands) Reach.Bands.Add(b);
            Reach.Band = bands.Contains(shown) ? shown : bands.FirstOrDefault() ?? shown;
        }
        if (reachModeChanged) Reach.Refresh();
    }

    // The band menu's activity rows, from PSK Reporter reports of stations near me: followed all the time on every band,
    // or, when that is too busy, on the current band with the others estimated from samples. A band with nothing received
    // yet says why rather than "No spots", which would read as a closed band.
    private void ApplyBandOpenings(SessionSnapshot s)
    {
        var on = _host.Settings.Current.PskReporter is { FeedEnabled: true, BandActivity: true };
        var feed = on ? s.BandActivityFeed : BandActivityFeed.Off;
        var current = s.Band.ToLowerInvariant();
        bool Followed(string band) => BandOpenings.IsFollowed(feed, band, current);
        var openings = BandOpenings.Shown(s.BandOpenings, s.SampledBandOpenings, feed, current);
        var live = openings.Values.Any(o => o.Spots > 0);
        var max = live ? openings.Values.Max(o => o.Spots) : 0;
        var units = SettingsMapper.Units(_host.Settings.Current);
        var tip = BandOpeningText.NotFollowedTip(feed);
        foreach (var b in Bands)
        {
            var reason = BandOpeningText.NotFollowed(feed, Followed(b.Band) || openings.ContainsKey(b.Band));
            if (reason.Length > 0) b.ApplyNotFollowed(reason, tip);
            else b.Apply(openings.GetValueOrDefault(b.Band), max, live, units);
            b.IsCurrent = b.Band == current;
        }
        Reach.QuietBands = BandOpeningText.Quiet([.. Bands.Where(b => b.IsQuiet).Select(b => b.Name)]);
        Reach.HasBandActivityRows = Bands.Any(b => b.InGrid);
        Reach.BandActivityStatus = !on ? Loc.T("Turn on live reports and band activity in Settings, PSK Reporter.")
            : Bands.Any(b => b.HasActivity) ? string.Empty : Loc.T("Waiting for reports of nearby stations.");
        ApplyHuntToBands();
    }

    // The band menu names hunted stations heard in the last 15 minutes on each band.
    private void ApplyHuntToBands()
    {
        var recent = _host.Hunt.Recent();
        var units = SettingsMapper.Units(_host.Settings.Current);
        foreach (var b in Bands)
        {
            var here = recent.Where(r => string.Equals(r.Heard.Band, b.Band, StringComparison.OrdinalIgnoreCase)).ToList();
            b.ApplyHunt(here.Select(r => Core.Hunting.HuntText.Short(r, _host.Countries)).Distinct().ToList(),
                string.Join(Environment.NewLine, here.Select(r => Core.Hunting.HuntText.Alert(r, _host.Countries, units))));
        }
    }

    private void RefreshBands(Mode mode, string? extraBand = null)
    {
        var keep = _updatingBand;
        _updatingBand = true;
        Bands.Clear();
        foreach (var b in BandPlan.WithBand(_host.Frequencies.Bands(mode), extraBand))
            Bands.Add(new BandChoiceViewModel(b) { ReceiveOnly = _host.Frequencies.ReceiveOnly(b, mode) });
        SelectedBandChoice = Bands.FirstOrDefault(b => b.Name == SelectedBand);
        _updatingBand = keep;
        ApplyBandOpenings(_host.Session.Snapshot);
    }

    private (IReadOnlyList<TonightRowViewModel> Rows, int Total) TonightRows(SessionSnapshot s)
    {
        if (s.Tonight.Count == 0) return ([], 0);
        var since = s.Tonight.Min(t => t.TimeUtc).AddMinutes(-30);
        // Only this station's: after a switch to another operator's profile, their evening starts empty.
        var station = _host.Settings.Current.Profile.Callsign;
        var rows = _host.Qsos.Since(since)
            .Where(q => q.Source == QsoSource.Local && string.Equals(q.StationCallsign, station, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(q => q.QsoDateOn).ToList();
        var list = rows.Take(3).Select(q =>
        {
            var tag = q.NeedTier is { } t and >= 1 and <= 5 ? (Core.Logbook.NeedTag)(t - 1) : Core.Logbook.NeedTag.NewCall;
            var (upload, kind) = q.UploadState switch
            {
                UploadState.Uploaded => (Loc.T("Uploaded to QRZ"), TextKind.Secondary),
                UploadState.Queued => (q.UploadError is null ? Loc.T("Waiting to upload") : Loc.T("Waiting to upload · retrying"), TextKind.Caution),
                UploadState.Failed => (Loc.T("Upload failed · Retry"), TextKind.Critical),
                _ => (Loc.T("Logged locally"), TextKind.Secondary),
            };
            var where = StationText.Place(_host.Countries.Lookup(q.Call), q.State);
            return new TonightRowViewModel($"{q.Call} · {where}", upload, kind, StationText.Need(tag, string.IsNullOrEmpty(q.Band) ? null : q.Band), StationRowViewModel.KindOf(tag),
                TonightTime(q), q.Id);
        }).ToList();
        return (list, rows.Count);
    }

    /// <summary>A Worked tonight row's mode and time: "PSK31 · 02:49 UTC".</summary>
    internal static string TonightTime(QsoRecord q) => $"{Core.Logbook.LogModeKey.Of(q.Mode, q.Submode)} · {OperateViewModel.Hm(q.QsoDateOff ?? q.QsoDateOn)}";

    internal static (string, TextKind) Status(SessionSnapshot s, RttyFormat? rtty = null)
    {
        if (s.Fault is { } f) return (f, TextKind.Critical);
        if (s.RigTuningUntilUtc is not null) return (Loc.T("The radio's antenna tuner is tuning."), TextKind.Critical);
        // The band menu keeps the last band; the band-edge guard already refuses to transmit here.
        if (s.DialHz > 0 && BandPlan.BandOf(s.DialHz) is null)
            return (Loc.F("The radio is on {0} MHz, outside the amateur bands. Costas will not transmit there.", DialText.Mhz(s.DialHz)), TextKind.Caution);
        if (s.ReceiveLevelWarning is { } audio && !s.Transmitting) return (audio, TextKind.Caution);
        if (s.Contact is { Outcome: ContactOutcome.InProgress } c)
        {
            if (!s.Transmitting) return (Loc.F("Waiting for {0}.", c.DxCall), TextKind.Normal);
            if (ModeInfo.IsKeyboard(s.Mode)) return (Loc.F("Transmitting to {0}.", c.DxCall), TextKind.Critical);
            // An answer decoded after the slot began cannot change what is already on the air (usually still the CQ).
            var onAir = s.TransmittingMessage;
            var toDx = onAir is not null && Callsign.EqualsCall(onAir.Split(' ')[0].Trim('<', '>'), c.DxCall);
            return (onAir is null || toDx ? Loc.F("Transmitting to {0}.", c.DxCall) : Loc.F("Sending {0}; answering {1} next slot.", onAir, c.DxCall), TextKind.Critical);
        }
        // Shown while the ended contact stays in the top slot: "ZL2RPA answered K1ABC instead. Stopped calling."
        if (s.Contact is { Outcome: ContactOutcome.AnsweredOther } other) return (other.StatusText, TextKind.Caution);
        if (s.CallingCq)
        {
            // How many CQs in a row went unanswered (owner request 2026-11-22): "Calling CQ. 5 CQs with no answer."
            var none = s.UnansweredCqs switch { <= 0 => string.Empty, 1 => Loc.T(" 1 CQ with no answer."), var n => Loc.F(" {0} CQs with no answer.", n) };
            return ((s.Transmitting ? Loc.T("Transmitting CQ.") : Loc.T("Calling CQ.")) + none, s.Transmitting ? TextKind.Critical : TextKind.Normal);
        }
        if (s.KeyboardTx.Active) return ("Transmitting.", TextKind.Critical);
        if (s.CqListening) return (Loc.T("CQ sent. Listening for an answer."), TextKind.Normal);
        if (s.Contact is { Outcome: ContactOutcome.NoReply, Flow: ContactFlow.Hound } fox) return (fox.StatusText, TextKind.Caution);
        var top = s.Rank.Line.FirstOrDefault();
        if (ModeInfo.IsKeyboard(s.Mode))
        {
            var name = KeyboardModeName(s.Mode, rtty ?? RttyFormat.Standard);
            if (s.Transmitting) return (Loc.F("Transmitting {0}.", name), TextKind.Critical);
            return (top is null ? Loc.F("Reading {0}. Not in a contact.", name) : Loc.F("Reading {0}. Not in a contact. Call answers {1}, F1 calls CQ.", name, top.Station.Call), TextKind.Normal);
        }
        return (top is null ? Loc.T("Not in a contact.") : Loc.F("Not in a contact. Enter calls {0}, the top of the line.", top.Station.Call), TextKind.Normal);
    }

    // "PSK31", or for RTTY its speed and shift: "RTTY 45.45 Bd, 170 Hz shift, reversed".
    internal static string KeyboardModeName(Mode mode, RttyFormat rtty) => mode != Mode.Rtty
        ? ModeInfo.Name(mode)
        : rtty.Reverse
            ? Loc.F("RTTY {0} Bd, {1} Hz shift, reversed", rtty.Baud.ToString("0.##", CultureInfo.InvariantCulture), rtty.ShiftHz)
            : Loc.F("RTTY {0} Bd, {1} Hz shift", rtty.Baud.ToString("0.##", CultureInfo.InvariantCulture), rtty.ShiftHz);

    private static IndicatorViewModel Indicator(string label, SessionSnapshot s, string key)
    {
        var st = s.Services.TryGetValue(key, out var v) ? v : ServiceStatus.Off();
        var word = st.Health switch
        {
            ServiceHealth.Ok => Loc.T("ok"),
            ServiceHealth.Degraded => Loc.T("retrying"),
            ServiceHealth.Down => Loc.T("down"),
            _ => Loc.T("off"),
        };
        return new IndicatorViewModel(Loc.T(label), word, st.Health, st.Message);
    }

    /// <summary>Tunes to the frequency typed in the frequency menu.</summary>
    [RelayCommand]
    private async Task TuneDialAsync()
    {
        if (!DialText.TryParse(DialEntry, out var hz))
        {
            DialMessage = Loc.T("Type a frequency such as 14.090 (MHz) or 14090 (kHz).");
            return;
        }
        DialMessage = await _host.TuneDialAsync(hz) ?? string.Empty;
        if (DialMessage.Length == 0) DialEntry = string.Empty;
    }

    /// <summary>Tunes to a saved frequency.</summary>
    [RelayCommand]
    private async Task UseSavedDialAsync(SavedDialViewModel? dial)
    {
        if (dial is not null) DialMessage = await _host.TuneDialAsync(dial.Hz) ?? string.Empty;
    }

    /// <summary>Saves the frequency the radio is on to the frequency menu.</summary>
    [RelayCommand]
    private void SaveDial()
    {
        var hz = _host.Session.Snapshot.DialHz;
        if (_host.Frequencies.Entries.Any(e => e.DialHz == hz))
        {
            DialMessage = Loc.F("{0} MHz is a standard frequency; it is already in the band menu.", DialText.Mhz(hz));
            return;
        }
        if (_host.Settings.Current.Operating.SavedFrequencies.Contains(hz))
        {
            DialMessage = Loc.F("{0} MHz is already saved.", DialText.Mhz(hz));
            return;
        }
        _host.Settings.Update(s => s.Operating.SavedFrequencies.Add(hz));
        DialMessage = string.Empty;
    }

    /// <summary>Removes a saved frequency.</summary>
    [RelayCommand]
    private void RemoveSavedDial(SavedDialViewModel? dial)
    {
        if (dial is not null) _host.Settings.Update(s => s.Operating.SavedFrequencies.Remove(dial.Hz));
    }

    private void RefreshSavedDials()
    {
        var saved = _host.Settings.Current.Operating.SavedFrequencies.Distinct().Order().ToList();
        if (SavedDials.Select(d => d.Hz).SequenceEqual(saved)) return;
        SavedDials.Clear();
        foreach (var hz in saved) SavedDials.Add(new SavedDialViewModel(hz));
    }

    /// <summary>"14.074.000".</summary>
    public static string FormatFrequency(long hz)
    {
        var mhz = hz / 1_000_000;
        var khz = hz / 1000 % 1000;
        var h = hz % 1000;
        return $"{mhz}.{khz:000}.{h:000}";
    }

    private void LoadMapChoices(MapOptions m)
    {
        var map = Operate.Map;
        map.View = m.View == "world" ? "World" : "Around me";
        map.Show = m.Show switch { "needed" => "Needed only", "cq" => "Calling CQ", _ => "Everyone heard" };
        map.Colour = m.Colour switch { "signal" => "Signal", "age" => Loc.T("Last heard"), _ => "Need" };
        map.HearsMe = m.HearsMe;
        map.DayNight = m.DayNight;
    }

    private void SaveMapChoices()
    {
        var map = Operate.Map;
        _host.Settings.Update(s =>
        {
            s.Map.View = map.World ? "world" : "around";
            s.Map.Show = map.Show switch { "Needed only" => "needed", "Calling CQ" => "cq", _ => "all" };
            s.Map.Colour = map.Colour switch { "Signal" => "signal", "Last heard" => "age", _ => "need" };
            s.Map.HearsMe = map.HearsMe;
            s.Map.DayNight = map.DayNight;
        });
    }
}
