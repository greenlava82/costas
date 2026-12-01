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
using Ft8Client.App.ViewModels;
using Ft8Client.App.Localization;

namespace Ft8Client.App.Views;

/// <summary>Raw decodes.</summary>
public partial class RawDecodesView : UserControl
{
    /// <summary>Creates the view.</summary>
    public RawDecodesView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is RawDecodesViewModel vm) vm.ScrollToNewest += () =>
            {
                if (vm.Lines.Count > 0) List.ScrollIntoView(0);
            };
        };
        LineMenu.Opening += (_, e) =>
        {
            // Right-click selects the line under the pointer; a separator or an empty list has nothing to offer.
            if (List.SelectedItem is not RawLineViewModel { IsBlank: false } line)
            {
                e.Cancel = true;
                return;
            }
            CallItem.Header = line.Sender is null ? Loc.T("Call") : Loc.F("Call {0}", line.Sender);
            OnlyItem.Header = line.Sender is null ? Loc.T("Show only") : Loc.F("Show only {0}", line.Sender);
            CallItem.IsVisible = OnlyItem.IsVisible = line.Sender is not null;
        };
        List.DoubleTapped += (_, _) =>
        {
            if (DataContext is RawDecodesViewModel vm && List.SelectedItem is RawLineViewModel line) vm.Activate(line);
        };
        List.AddHandler(ScrollViewer.ScrollChangedEvent, (_, e) =>
        {
            if (DataContext is not RawDecodesViewModel vm || e.Source is not ScrollViewer sv) return;
            // Newest lines are at the top. New slots grow the list above the operator's place, so while they are
            // scrolled away, shift the offset by the growth to keep the lines they were reading where they were.
            if (vm.ScrolledAway && e.ExtentDelta.Y > 0)
            {
                sv.Offset = sv.Offset.WithY(sv.Offset.Y + e.ExtentDelta.Y);
                return;
            }
            var atTop = sv.Offset.Y <= 4;
            // Only the operator scrolling down (offset moving down, extent unchanged) pauses following the newest line.
            if (e.OffsetDelta.Y > 0 && e.ExtentDelta.Y == 0 && !atTop) vm.ScrolledAway = true;
            else if (atTop) vm.ScrolledAway = false;
        });
    }

    private void OnCall(object? sender, RoutedEventArgs e)
    {
        if (DataContext is RawDecodesViewModel vm && List.SelectedItem is RawLineViewModel line) vm.Activate(line);
    }

    private void OnShowOnly(object? sender, RoutedEventArgs e)
    {
        if (DataContext is RawDecodesViewModel vm && List.SelectedItem is RawLineViewModel line) vm.ShowOnly(line);
    }

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not RawLineViewModel { IsBlank: false } line || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        // Another program holding the clipboard makes this throw. Left to the unexpected-error handler, that would also
        // halt a transmission in progress; a copy that did not happen is only logged.
        try
        {
            await clipboard.SetTextAsync(line.Copy);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Serilog.Log.Warning(ex, "Copying a decode line to the clipboard failed");
        }
    }
}
