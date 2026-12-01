// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Ft8Client.App.ViewModels;
using Ft8Client.App.Localization;
using Ft8Client.App.Services;

namespace Ft8Client.App.Views;

/// <summary>Diagnostics.</summary>
public partial class DiagnosticsWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>Creates the window.</summary>
    public DiagnosticsWindow()
    {
        InitializeComponent();
        WindowZoom.Attach(this);
        // The CAT log follows the radio while its tab is open, scrolled to the newest line.
        _timer.Tick += (_, _) =>
        {
            if (Tabs.SelectedItem == CatTab && DataContext is DiagnosticsViewModel vm && vm.CatLog.Refresh()) ScrollCatToEnd();
        };
        Tabs.SelectionChanged += (_, _) =>
        {
            if (Tabs.SelectedItem == CatTab && DataContext is DiagnosticsViewModel vm)
            {
                vm.CatLog.Refresh();
                ScrollCatToEnd();
            }
        };
        Opened += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    private void ScrollCatToEnd() => Dispatcher.UIThread.Post(() => CatText.CaretIndex = CatText.Text?.Length ?? 0, DispatcherPriority.Background);

    private async void OnCopyCatLog(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DiagnosticsViewModel vm || Clipboard is not { } clipboard) return;
        // Another program holding the clipboard makes this throw; left to the unexpected-error handler, that would also
        // halt a transmission in progress.
        try
        {
            await clipboard.SetTextAsync(vm.CatLog.Text);
            vm.Message = Loc.T("CAT log copied.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Serilog.Log.Warning(ex, "Copying the CAT log to the clipboard failed");
            vm.Message = Loc.F("Could not copy: {0} Try again in a moment.", ex.Message);
        }
    }
}
