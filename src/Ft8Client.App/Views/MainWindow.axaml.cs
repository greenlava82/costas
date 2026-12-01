// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ft8Client.App.Services;
using Ft8Client.App.ViewModels;
using Ft8Client.App.Localization;

namespace Ft8Client.App.Views;

/// <summary>The main window: wires snapshots, timers and keyboard shortcuts to the view model.</summary>
public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private MiniWindow? _mini;
    private bool _closing;
    private bool _wired;
    private string? _waterfallBand;
    private Audio.Timing.CapturePump? _waterfallPump;
    private long _waterfallSlot = -1;
    private readonly WaterfallCallTagger _callTagger = new();
    private WaterfallWindow? _waterfallWindow;
    private readonly DispatcherTimer _levelsSave = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly Dictionary<int, PanelWindow> _panels = [];
    private const double CompactWaterfall = 52;

    // True while the waterfall strip has the PSK and RTTY height (a keyboard mode is selected).
    private bool _keyboardWaterfall;

    /// <summary>Creates the window.</summary>
    public MainWindow()
    {
        InitializeComponent();
        WindowZoom.Attach(this, scaleSize: false);
        ReceiveWaterfall.ChannelSelected += SelectChannel;
        WaterfallGrip.DragDelta += (_, e) => SetWaterfallHeight(WaterfallHeight - e.Vector.Y, save: false);
        WaterfallGrip.DragCompleted += (_, _) => SetWaterfallHeight(WaterfallHeight, save: true);
        WaterfallGrip.DoubleTapped += (_, e) =>
        {
            SetWaterfallHeight(CompactWaterfall, save: true);
            e.Handled = true;
        };
        WaterfallGrip.KeyDown += OnGripKey;
        PopOutButton.Click += (_, _) => PopOutWaterfall();
        LevelsPanel.LevelsChanged += (l, p) => ApplyLevels(l, p, save: true);
        _levelsSave.Tick += (_, _) => SaveLevels();
        AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button button && button.Classes.Contains("instrument-dial"))
            {
                DialFrequencyButton.Flyout?.ShowAt(button);
                e.Handled = true;
            }
        });
        SizeChanged += (_, _) => SetWaterfallHeight(WaterfallHeight, save: false);
        TopBar.SizeChanged += (_, e) => { if (e.WidthChanged) QueueFitStatusLights(); };
        TopLeft.SizeChanged += (_, e) => { if (e.WidthChanged) QueueFitStatusLights(); };
        TopRight.SizeChanged += (_, e) => { if (e.WidthChanged) QueueFitStatusLights(); };
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, OnText, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => _held.Reset();
        AddHandler(PointerPressedEvent, (_, _) => Vm?.Activity(), RoutingStrategies.Tunnel);
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    // A held function key repeats: its macro goes once per press.
    private readonly KeyRepeatFilter _held = new();

    /// <inheritdoc />
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        // Avalonia raises Opened again each time a hidden window is shown, which happens on every
        // return from mini mode; wiring twice would open every dialog twice and tick twice.
        if (_wired || Vm is not { } vm) return;
        _wired = true;
        var w = vm.Host.Settings.Current.Window;
        Width = Math.Max(MinWidth, w.Width);
        Height = Math.Max(MinHeight, w.Height);
        if (w.X is { } x && w.Y is { } y) Position = new Avalonia.PixelPoint(x, y);
        _keyboardWaterfall = !Core.ModeInfo.IsSlotted(vm.Host.Session.Config.Mode);
        SetWaterfallHeight(w.WaterfallHeightFor(_keyboardWaterfall), save: false);
        ApplyLevels(new Core.Spectrum.WaterfallLevels(w.WaterfallFloorDb, w.WaterfallRangeDb), w.WaterfallPalette, save: false);
        ShowCallTags(w.WaterfallCallsigns, save: false);
        CallsButton.IsCheckedChanged += (_, _) => ShowCallTags(CallsButton.IsChecked == true, save: true);
        OperatePage.LoadColumns(w.ColumnWidths);
        OperatePage.ColumnsSaved += (name, widths) => vm.Host.Settings.Update(s => s.Window.ColumnWidths[name] = [.. widths]);
        // The lights' words come and go without the top bar changing size while they are folded away.
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.StatusAttentionText)) QueueFitStatusLights();
        };
        vm.Operate.SideTab = Math.Clamp(w.SideTab, OperateViewModel.BandTab, OperateViewModel.SessionTab);
        vm.Operate.SideCollapsed = w.SideCollapsed;
        vm.Operate.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(OperateViewModel.SideTab) or nameof(OperateViewModel.SideCollapsed))
                vm.Host.Settings.Update(s =>
                {
                    s.Window.SideTab = vm.Operate.SideTab;
                    s.Window.SideCollapsed = vm.Operate.SideCollapsed;
                });
        };
        if (w.WaterfallOut) Dispatcher.UIThread.Post(PopOutWaterfall);
        vm.PanelOutChanged += (tab, isOut) =>
        {
            if (isOut) OpenPanel(vm, tab);
            else if (_panels.TryGetValue(tab, out var pw)) pw.Close();
        };
        for (var tab = 1; tab < MainViewModel.PanelNames.Length; tab++)
        {
            var t = tab;
            if (w.Panels.TryGetValue(MainViewModel.PanelNames[t], out var p) && p.Out) Dispatcher.UIThread.Post(() => vm.SetOut(t, true));
        }
        vm.Host.Session.Changed += s => Dispatcher.UIThread.Post(() => vm.Apply(s));
        vm.Apply(vm.Host.Session.Snapshot);
        vm.OpenDialog += OpenDialog;
        vm.ContestExchangeNeeded += id => Dispatcher.UIThread.Post(() => AskContestExchange(vm, id));
        vm.CabrilloReady += (name, text) => Dispatcher.UIThread.Post(() => SaveCabrillo(vm, name, text));
        vm.Mini.ExpandRequested += CloseMini;
        vm.AttentionRequested += () => TaskbarFlash.Flash(_mini is { } m ? m : this);
        // Background means minimized, in mini mode, or another program active. Read on the UI thread, when an event is raised.
        vm.Host.Notifications.InForeground = () => _mini is null && IsActive && WindowState != WindowState.Minimized;
        vm.Host.Notifications.Activated += call => Dispatcher.UIThread.Post(() => ComeForward(vm, call));
        _timer.Tick += (_, _) =>
        {
            vm.Tick();
            var snapshot = vm.Host.Session.Snapshot;
            var pump = vm.Host.Pump;
            if (_waterfallBand != $"{snapshot.Band}/{snapshot.Mode}" || _waterfallPump != pump)
            {
                ReceiveWaterfall.Clear();
                _waterfallWindow?.View.Clear();
                _waterfallBand = $"{snapshot.Band}/{snapshot.Mode}";
                _waterfallPump = pump;
                if (_waterfallWindow is { } ww) ww.Title = Loc.F("Costas waterfall · {0} {1}", snapshot.Band, snapshot.Mode.ToString().ToUpperInvariant());
                // PSK and RTTY keep a waterfall height of their own (owner pick 2026-11-27): switching between them and
                // FT8 or FT4 brings back that kind's height.
                var keyboard = !Core.ModeInfo.IsSlotted(snapshot.Mode);
                if (keyboard != _keyboardWaterfall)
                {
                    _keyboardWaterfall = keyboard;
                    SetWaterfallHeight(vm.Host.Settings.Current.Window.WaterfallHeightFor(keyboard), save: false);
                }
            }
            var row = snapshot.Transmitting ? null : pump?.Spectrum.TakeLatest();
            // Marks the first row of each receive slot, so a tall waterfall can draw the slot boundaries. PSK and RTTY
            // have no slots.
            var slotted = Core.ModeInfo.IsSlotted(snapshot.Mode);
            var slotStart = false;
            if (slotted)
            {
                var slot = vm.Host.Clock.UtcNow.Ticks / TimeSpan.TicksPerMillisecond / Core.ModeInfo.SlotMilliseconds(snapshot.Mode);
                slotStart = row is not null && slot != _waterfallSlot;
                if (row is not null) _waterfallSlot = slot;
            }
            // Both views are fed so the strip and the window each have full history when switching between them.
            ReceiveWaterfall.Update(row, snapshot.TxOffsetHz, slotStart);
            _waterfallWindow?.View.Update(row, snapshot.TxOffsetHz, slotStart);
            // FT8 and FT4 callsigns go on the newest row as their decodes arrive, kept even while hidden.
            var callTags = _callTagger.Take(snapshot, vm.Host.Clock.UtcNow);
            ReceiveWaterfall.AddCallTags(callTags);
            _waterfallWindow?.View.AddCallTags(callTags);
            var tags = slotted ? [] : Tags(snapshot);
            ReceiveWaterfall.SetTags(tags);
            _waterfallWindow?.View.SetTags(tags);
            ReceiveWaterfall.SetPassband(snapshot.PassbandHz);
            _waterfallWindow?.View.SetPassband(snapshot.PassbandHz);
        };
        _timer.Start();
        if (!vm.Host.Settings.Current.SetupComplete) Dispatcher.UIThread.Post(() => OpenDialog("setup"));
    }

    // Keyboard modes: a tag over each station being read, "?" over a signal with no callsign yet, the one in contact red.
    private static List<(int Hz, string Label, bool InContact)> Tags(Engine.SessionSnapshot s)
    {
        var partner = s.Contact is { Outcome: Core.Contacts.ContactOutcome.InProgress } c ? c.DxCall : null;
        var tags = s.Stations.Where(st => st.Parity is null && st.HeardInLastOwnSlot)
            .Select(st => (st.OffsetHz, st.Call, partner is not null && Core.Messages.Callsign.EqualsCall(st.Call, partner))).ToList();
        tags.AddRange(s.UnnamedSignals.Where(hz => tags.All(t => Math.Abs(t.Item1 - hz) > 20)).Select(hz => (hz, "?", false)));
        return tags;
    }

    /// <inheritdoc />
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        _closing = true;
        _timer.Stop();
        if (_levelsSave.IsEnabled) SaveLevels();
        _mini?.Close();
        if (Vm is { } vm)
        {
            if (_waterfallWindow is { } ww)
            {
                SaveWaterfallWindow(vm, ww, stillOut: true);
                ww.Close();
            }
            foreach (var pw in _panels.Values.ToList())
            {
                SavePanelWindow(vm, pw, stillOut: true);
                pw.Close();
            }
            var size = ClientSize;
            vm.Host.Settings.Update(s =>
            {
                s.Window.Width = size.Width;
                s.Window.Height = size.Height;
                s.Window.X = Position.X;
                s.Window.Y = Position.Y;
            });
        }
        base.OnClosing(e);
    }

    private void SelectChannel(int hz)
    {
        if (Vm is not { } vm) return;
        vm.ManualOffset = hz.ToString(System.Globalization.CultureInfo.InvariantCulture);
        vm.OffsetManualCommand.Execute(null);
        ReceiveWaterfall.Update(null, hz);
        _waterfallWindow?.View.Update(null, hz);
        // In a keyboard mode a click also reads the signal there, and keeps reading it while it is quiet.
        if (!Core.ModeInfo.IsSlotted(vm.Host.Session.Config.Mode)) vm.Host.Keyboard.Listen(hz);
    }

    private double WaterfallHeight => BottomGrid.RowDefinitions[2].Height.Value;

    // The strip grows up to half the window, so the panels above it always keep room; the panels scroll when short.
    private void SetWaterfallHeight(double height, bool save)
    {
        var max = Math.Max(CompactWaterfall, Math.Round(Bounds.Height / 2));
        height = Math.Round(Math.Clamp(height, CompactWaterfall, max));
        if (_waterfallWindow is null && height != WaterfallHeight) BottomGrid.RowDefinitions[2].Height = new GridLength(height);
        if (!save || Vm is not { } vm) return;
        var keyboard = _keyboardWaterfall;
        vm.Host.Settings.Update(s => s.Window.SetWaterfallHeight(keyboard, height));
    }

    // A choice in the callsign menu closes it; the command itself switches the profile or opens Settings.
    private void OnProfileChosen(object? sender, RoutedEventArgs e) => ProfileButton.Flyout?.Hide();

    private void OnStatusLightsChosen(object? sender, RoutedEventArgs e) => StatusLightsButton.Flyout?.Hide();

    private bool _fitQueued;

    private void QueueFitStatusLights()
    {
        if (_fitQueued) return;
        _fitQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _fitQueued = false;
            FitStatusLights();
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Keeps the top bar on one line: the status lights' words go first when the band, mode and dial on the left and the
    /// tabs, lights and clock on the right do not fit side by side, then the dots fold into one dot of the worst colour.
    /// The tooltip and the list behind the click always have them all. The widths it compares do not depend on the
    /// lights' own state, so a resize settles at once instead of flipping between two states.
    /// </summary>
    internal void FitStatusLights()
    {
        var room = TopBar.Bounds.Width;
        if (room <= 0) return;
        var left = RowWidth(TopLeft, null);
        var others = RowWidth(TopRight, StatusLightsButton);
        var b = StatusLightsButton;
        var chrome = b.Margin.Left + b.Margin.Right + b.Padding.Left + b.Padding.Right + b.BorderThickness.Left + b.BorderThickness.Right
                     + TopRight.Spacing;
        var count = Vm?.Indicators.Count ?? 0;
        var dots = count == 0 ? 0 : (count * StatusDotSize) + ((count - 1) * StatusDotSpacing);
        StatusAttention.Measure(Size.Infinity);
        var hasWords = StatusAttention.IsVisible && StatusAttention.DesiredSize.Width > 0;
        var words = hasWords ? StatusLightsSpacing + StatusAttention.DesiredSize.Width : 0;
        var fixedWidth = left + others + chrome + TopBarGap;
        var level = fixedWidth + dots + words <= room ? 0 : fixedWidth + dots <= room ? 1 : 2;
        SetIfChanged(StatusWordsRoom, level == 0 && hasWords);
        SetIfChanged(StatusDots, level < 2);
        SetIfChanged(StatusOneDot, level == 2);

        static void SetIfChanged(Control c, bool visible)
        {
            if (c.IsVisible != visible) c.IsVisible = visible;
        }
    }

    // The natural width of a row of controls, leaving one out: its children as measured (a horizontal stack measures them
    // without a width limit), plus the gaps between them.
    private static double RowWidth(StackPanel row, Control? except)
    {
        var width = 0.0;
        var shown = 0;
        foreach (var child in row.Children)
        {
            if (!child.IsVisible || ReferenceEquals(child, except)) continue;
            width += child.DesiredSize.Width;
            shown++;
        }

        return width + (Math.Max(0, shown - 1) * row.Spacing);
    }

    // Space kept between the dial and the tabs, so the two groups never touch; and the lights' sizes in the XAML.
    private const double TopBarGap = 12;
    private const double StatusDotSize = 8;
    private const double StatusDotSpacing = 4;
    private const double StatusLightsSpacing = 6;

    private void OnGripKey(object? sender, KeyEventArgs e)
    {
        var height = e.Key switch
        {
            Key.Up => WaterfallHeight + 20,
            Key.Down => WaterfallHeight - 20,
            Key.Home => CompactWaterfall,
            _ => (double?)null,
        };
        if (height is not { } h) return;
        SetWaterfallHeight(h, save: true);
        e.Handled = true;
    }

    // The colours are shared by the strip and the popped-out window. Dragging a slider applies at once; the setting is
    // saved once the slider has rested, not on every step.
    private void ApplyLevels(Core.Spectrum.WaterfallLevels levels, string? palette, bool save)
    {
        levels = levels.Clamped();
        ReceiveWaterfall.SetLevels(levels);
        ReceiveWaterfall.SetPalette(palette);
        LevelsPanel.Show(levels, palette);
        if (_waterfallWindow is { } ww)
        {
            ww.View.SetLevels(levels);
            ww.View.SetPalette(palette);
            ww.Levels.Show(levels, palette);
        }
        if (!save) return;
        _levelsSave.Stop();
        _levelsSave.Start();
    }

    // The Calls switch is shared by the strip and the popped-out window, and remembered.
    private void ShowCallTags(bool show, bool save)
    {
        ReceiveWaterfall.ShowCallTags = show;
        if (CallsButton.IsChecked != show) CallsButton.IsChecked = show;
        if (_waterfallWindow is { } ww)
        {
            ww.View.ShowCallTags = show;
            if (ww.Calls.IsChecked != show) ww.Calls.IsChecked = show;
        }
        if (save && Vm is { } vm && vm.Host.Settings.Current.Window.WaterfallCallsigns != show)
            vm.Host.Settings.Update(s => s.Window.WaterfallCallsigns = show);
    }

    private void SaveLevels()
    {
        _levelsSave.Stop();
        if (Vm is not { } vm) return;
        var levels = ReceiveWaterfall.Levels;
        var palette = ReceiveWaterfall.Palette;
        vm.Host.Settings.Update(s =>
        {
            s.Window.WaterfallFloorDb = levels.FloorDb;
            s.Window.WaterfallRangeDb = levels.RangeDb;
            s.Window.WaterfallPalette = palette;
        });
    }

    // The waterfall is shown in one place at a time: popping it out hides the strip and its grip, popping it in brings them back.
    private void PopOutWaterfall()
    {
        if (_waterfallWindow is not null || Vm is not { } vm) return;
        var w = vm.Host.Settings.Current.Window;
        var window = new WaterfallWindow
        {
            Escape = vm.Escape,
            Width = Math.Max(420, w.WaterfallWindowWidth),
            Height = Math.Max(120, w.WaterfallWindowHeight),
            Title = Loc.F("Costas waterfall · {0} {1}", vm.Host.Session.Snapshot.Band, vm.Host.Session.Snapshot.Mode.ToString().ToUpperInvariant()),
        };
        if (w is { WaterfallX: { } x, WaterfallY: { } y } && OnSomeScreen(new PixelPoint(x, y))) window.Position = new PixelPoint(x, y);
        else window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        window.View.CopyFrom(ReceiveWaterfall);
        window.Levels.Show(ReceiveWaterfall.Levels, ReceiveWaterfall.Palette);
        window.Levels.LevelsChanged += (l, p) => ApplyLevels(l, p, save: true);
        window.Calls.IsChecked = ReceiveWaterfall.ShowCallTags;
        window.Calls.IsCheckedChanged += (_, _) => ShowCallTags(window.Calls.IsChecked == true, save: true);
        window.View.ChannelSelected += SelectChannel;
        window.Closing += (_, _) =>
        {
            // Closing the main window closes this one too, and it should open again next time.
            if (!_closing) SaveWaterfallWindow(vm, window, stillOut: false);
        };
        window.Closed += (_, _) =>
        {
            _waterfallWindow = null;
            if (_closing) return;
            ReceiveWaterfall.CopyFrom(window.View);
            ShowStrip(true);
        };
        _waterfallWindow = window;
        ShowStrip(false);
        window.Show(this);
        vm.Host.Settings.Update(s => s.Window.WaterfallOut = true);
    }

    private void ShowStrip(bool show)
    {
        WaterfallStrip.IsVisible = show;
        WaterfallGrip.IsVisible = show;
        BottomGrid.RowDefinitions[2].Height = new GridLength(show ? Math.Max(CompactWaterfall, Vm?.Host.Settings.Current.Window.WaterfallHeightFor(_keyboardWaterfall) ?? CompactWaterfall) : 0);
        if (show) SetWaterfallHeight(WaterfallHeight, save: false);
    }

    // A view popped out of its tab: a new view on the same view model, in a window remembered by the view's name.
    private void OpenPanel(MainViewModel vm, int tab)
    {
        // Picking the tab of a view that is already out brings its window to the front.
        if (_panels.TryGetValue(tab, out var open))
        {
            open.Activate();
            return;
        }
        Control? view = tab switch
        {
            1 => new RawDecodesView { DataContext = vm.Raw },
            2 => new ReachView { DataContext = vm.Reach },
            3 => new LogView { DataContext = vm.LogView },
            4 => new AwardsView { DataContext = vm.Awards },
            _ => null,
        };
        if (view is null) return;
        var name = MainViewModel.PanelNames[tab];
        var placed = vm.Host.Settings.Current.Window.Panels.TryGetValue(name, out var p) ? p : new Ft8Client.Data.Settings.PanelWindowOptions();
        var window = new PanelWindow
        {
            DataContext = vm,
            Escape = vm.Escape,
            Width = Math.Max(480, placed.Width),
            Height = Math.Max(320, placed.Height),
        };
        window.Fill(tab, name, view);
        if (placed is { X: { } x, Y: { } y } && OnSomeScreen(new PixelPoint(x, y))) window.Position = new PixelPoint(x, y);
        else window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        window.Closing += (_, _) =>
        {
            if (!_closing) SavePanelWindow(vm, window, stillOut: false);
        };
        window.Closed += (_, _) =>
        {
            _panels.Remove(tab);
            if (!_closing) vm.SetOut(tab, false);
        };
        _panels[tab] = window;
        window.Show(this);
        SavePanelWindow(vm, window, stillOut: true);
    }

    private static void SavePanelWindow(MainViewModel vm, PanelWindow window, bool stillOut) =>
        vm.Host.Settings.Update(s =>
        {
            var name = MainViewModel.PanelNames[window.Tab];
            if (!s.Window.Panels.TryGetValue(name, out var p)) s.Window.Panels[name] = p = new Ft8Client.Data.Settings.PanelWindowOptions();
            p.Out = stillOut;
            // Before the window has been laid out its position is 0,0; keep what was remembered instead.
            if (window.IsVisible)
            {
                p.X = window.Position.X;
                p.Y = window.Position.Y;
                p.Width = window.Width;
                p.Height = window.Height;
            }
        });

    private static void SaveWaterfallWindow(MainViewModel vm, WaterfallWindow window, bool stillOut) =>
        vm.Host.Settings.Update(s =>
        {
            s.Window.WaterfallOut = stillOut;
            s.Window.WaterfallX = window.Position.X;
            s.Window.WaterfallY = window.Position.Y;
            s.Window.WaterfallWindowWidth = window.Width;
            s.Window.WaterfallWindowHeight = window.Height;
        });

    // A window remembered on a monitor that is no longer connected opens centred over Costas instead.
    private bool OnSomeScreen(PixelPoint point) => Screens.All.Any(s => s.WorkingArea.Contains(point + new PixelPoint(40, 20)));

    private void OpenDialog(string name)
    {
        if (Vm is not { } vm) return;
        vm.TrackWindow(name);
        if (name == "mini")
        {
            OpenMini(vm);
            return;
        }
        Window w = name switch
        {
            "setup" => new SetupWindow { DataContext = new SetupViewModel(vm.Host) },
            "settings" or "ranking" => new SettingsWindow { DataContext = new SettingsViewModel(vm.Host, name == "ranking") },
            "diagnostics" => new DiagnosticsWindow { DataContext = new DiagnosticsViewModel(vm.Host) },
            "shortcuts" => new ShortcutsWindow(),
            "feedback" => NewFeedbackWindow(vm.Host),
            _ => new AboutWindow(vm.Host.Settings, vm.Host.Updates, vm.Update),
        };
        w.ShowDialog(this);
    }

    // Asks for my exchange; the contest starts only when the operator presses Start. Cancel leaves things as they were,
    // and the picker shows what is really running again.
    private async void AskContestExchange(MainViewModel vm, Core.Contests.ContestId id)
    {
        if (Core.Contests.ContestInfo.Of(id) is not { } info) return;
        var s = vm.Host.Settings.Current;
        var w = new ContestExchangeWindow
        {
            DataContext = new ContestExchangeViewModel(info, s.Profile.Callsign, s.Profile.Grid, s.Profile.ContestExchanges.GetValueOrDefault(id.ToString())),
        };
        var exchange = await w.ShowDialog<string?>(this);
        if (exchange is not null) vm.StartContest(id, exchange);
        else vm.Operate.ShowCqModifier(vm.Host.Settings.Current.Operating.CqModifier, Services.SettingsMapper.ContestOf(vm.Host.Settings.Current.Operating.Contest));
    }

    private async void SaveCabrillo(MainViewModel vm, string name, string text)
    {
        if (StorageProvider is not { } sp) return;
        var file = await sp.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = Loc.T("Export Cabrillo"),
            SuggestedFileName = name,
            FileTypeChoices = [new Avalonia.Platform.Storage.FilePickerFileType(Loc.T("Cabrillo log")) { Patterns = ["*.log", "*.cbr"] }],
        });
        if (file is null) return;
        // A file that cannot be written (read-only, full disk, removed drive) is reported on the status line. Left to the
        // unexpected-error handler it would also halt the transmission in progress.
        try
        {
            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            await using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false));
            await writer.WriteAsync(text);
        }
        catch (Exception e) when (LogViewModel.IsFileError(e))
        {
            Serilog.Log.Warning(e, "Cabrillo export to {File} failed", file.Name);
            vm.StatusText = Loc.F("Could not save the Cabrillo log {0}: {1}", file.Name, e.Message);
            vm.StatusKind = TextKind.Caution;
            return;
        }
        vm.Host.Usage.Track("contest_export", "contest", vm.Host.Session.Snapshot.Contest?.Info.Id.ToString() ?? string.Empty);
    }

    // The feedback HTTP client leaves the callsign out of its User-Agent: a report identifies the station only if the
    // operator types their callsign or ticks the log.
    private static FeedbackWindow NewFeedbackWindow(AppHost host)
    {
        var http = AppHost.FeedbackEndpoint is null ? null : Ft8Client.Integrations.Net.HttpFactory.Create(string.Empty, timeout: TimeSpan.FromSeconds(20));
        var client = http is null ? null : new Ft8Client.Integrations.Feedback.FeedbackClient(http, AppHost.FeedbackEndpoint!);
        var secrets = Ft8Client.Data.Secrets.SecretNames.All(host.Settings.Current.Profiles.Select(p => p.Id))
            .Select(host.Secrets.Get).Where(v => v is not null).Select(v => v!).ToList();
        var w = new FeedbackWindow
        {
            DataContext = new FeedbackViewModel(client, AppHost.FeedbackEmail, () => LogTail.Read(host.Paths.Logs, secrets), Browser.OpenMail),
        };
        w.Closed += (_, _) => http?.Dispose();
        return w;
    }

    // Mini mode replaces the main window until the operator expands it or closes the strip.
    private void OpenMini(MainViewModel vm)
    {
        if (_mini is not null) return;
        _mini = new MiniWindow { DataContext = vm.Mini, Escape = vm.Escape };
        if (vm.Host.Settings.Current.Window is { MiniX: { } x, MiniY: { } y }) _mini.Position = new Avalonia.PixelPoint(x, y);
        else _mini.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _mini.Closing += (_, _) => SaveMiniPosition(vm);
        _mini.Closed += (_, _) =>
        {
            _mini = null;
            if (_closing) return;
            Show();
            _waterfallWindow?.Show(this);
            foreach (var pw in _panels.Values) pw.Show(this);
            Activate();
        };
        _mini.Show();
        _waterfallWindow?.Hide();
        foreach (var pw in _panels.Values) pw.Hide();
        Hide();
    }

    private void SaveMiniPosition(MainViewModel vm)
    {
        if (_mini is not { } m) return;
        vm.Host.Settings.Update(s =>
        {
            s.Window.MiniX = m.Position.X;
            s.Window.MiniY = m.Position.Y;
        });
    }

    private void CloseMini() => _mini?.Close();

    // A desktop notification was clicked: out of mini mode, restored, in front, with the station selected. Nothing is sent.
    private void ComeForward(MainViewModel vm, string call)
    {
        if (_closing) return;
        CloseMini();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        vm.ShowFromNotification(call);
    }

    // True for a key aimed at an open dropdown, menu or flyout, which handles it itself (Esc closes it).
    private bool InPopup(object? source) => source switch
    {
        ComboBox { IsDropDownOpen: true } or MenuItem => true,
        Visual v => TopLevel.GetTopLevel(v) != this || v.FindAncestorOfType<OverlayPopupHost>(includeSelf: true) is not null,
        _ => false,
    };

    // PSK and RTTY on Operate: typing belongs to the type-ahead line wherever the keyboard is.
    private bool KeyboardTyping(MainViewModel vm, object? source) =>
        vm.Tab == 0 && vm.Operate.Keyboard.Visible && source is not TextBox && !InPopup(source);

    private void OnText(object? sender, TextInputEventArgs e)
    {
        if (Vm is not { } vm || string.IsNullOrEmpty(e.Text) || !KeyboardTyping(vm, e.Source)) return;
        if (OperatePage.TakeText(e.Text)) e.Handled = true;
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        _held.Release(e.Key);
        if (Vm is { } vm && vm.Operate.Keyboard.Visible) OperatePage.TakeKeyUp(e);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        var fresh = _held.Press(e.Key);
        if (Vm is not { } vm) return;
        vm.Activity();
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var typing = e.Source is TextBox;
        // A drop-down, menu or flyout is open: its keys are its own (Esc closes it; it must not abandon the contact).
        var inPopup = InPopup(e.Source);
        // Enter and the arrows belong to the control that has focus (a button, a drop-down); only on the station list or
        // nothing in particular do they move through Next in line and call. Enter on Halt Tx must never call a station.
        var listKeys = vm.Tab == 0 && !typing && !inPopup
                       && e.Source is not (Button or ComboBox or ComboBoxItem or MenuItem or Slider or NumericUpDown);
        // Ctrl+1 to Ctrl+5 and Ctrl+Tab switch views, even from a text box or the typing line (they type nothing). An open
        // drop-down or menu keeps its keys.
        if (!inPopup && TabKeys.Target(e.Key, e.KeyModifiers, vm.Tab, vm.TabCount) is { } tab)
        {
            vm.Tab = tab;
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            // Esc aimed at an open dropdown or menu closes it, and halts only when something is on the air.
            case Key.Escape when inPopup:
                if (vm.Host.Session.Snapshot.Transmitting) vm.HaltCommand.Execute(null);
                break;
            case Key.Escape:
                vm.Escape();
                e.Handled = true;
                break;
            case Key.Q when ctrl:
                vm.ToggleCqCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.R when ctrl:
                vm.Resend();
                e.Handled = true;
                break;
            case Key.L when ctrl:
                vm.LogNow();
                e.Handled = true;
                break;
            case Key.M when ctrl:
                OpenDialog("mini");
                e.Handled = true;
                break;
            // PSK and RTTY: the function keys send their macros.
            case >= Key.F1 and <= Key.F12 when vm.Operate.Keyboard.Visible:
                if (fresh) vm.Operate.Keyboard.SendMacro(e.Key - Key.F1 + 1);
                e.Handled = true;
                break;
            case Key.F1:
                OpenDialog("shortcuts");
                e.Handled = true;
                break;
            // PSK and RTTY: Enter does what it does in the type-ahead line (sends what is typed, or the next step's
            // macro, which the hint names) wherever the keyboard is.
            case Key.Enter when KeyboardTyping(vm, e.Source):
                vm.Operate.Keyboard.Enter();
                e.Handled = true;
                break;
            case Key.Enter when listKeys && !vm.Operate.Keyboard.Visible:
                vm.Operate.CallSelected();
                e.Handled = true;
                break;
            // I opens or closes the details card of the picked station (a click on its call does too).
            case Key.I when listKeys && e.KeyModifiers == KeyModifiers.None && !vm.Operate.Keyboard.Visible:
                vm.Operate.ToggleDetails();
                e.Handled = true;
                break;
            case Key.Up when listKeys:
                vm.Operate.MoveSelection(-1);
                e.Handled = true;
                break;
            case Key.Down when listKeys:
                vm.Operate.MoveSelection(1);
                e.Handled = true;
                break;
            // PSK and RTTY: Space and Backspace go to the type-ahead line, not to the button that has the keyboard.
            case Key.Space or Key.Back when !ctrl && !e.KeyModifiers.HasFlag(KeyModifiers.Alt) && KeyboardTyping(vm, e.Source):
                e.Handled = OperatePage.TakeKey(e);
                break;
        }
    }
}
