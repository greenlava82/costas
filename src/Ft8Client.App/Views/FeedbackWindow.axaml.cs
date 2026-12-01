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
using Ft8Client.App.Services;

namespace Ft8Client.App.Views;

/// <summary>Report a problem or send feedback.</summary>
public partial class FeedbackWindow : Window
{
    /// <summary>Creates the window.</summary>
    public FeedbackWindow()
    {
        InitializeComponent();
        WindowZoom.Attach(this);
    }

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not FeedbackViewModel vm || Clipboard is not { } clipboard) return;
        // Another program holding the clipboard makes this throw. Left to the unexpected-error handler, that would also
        // halt a transmission in progress.
        try
        {
            await clipboard.SetTextAsync(vm.CopyText());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Serilog.Log.Warning(ex, "Copying the report to the clipboard failed");
            vm.Status = Loc.F("Could not copy: {0} Try again in a moment.", ex.Message);
            return;
        }
        vm.Status = Loc.T("Copied. Paste it into an email or a GitHub issue.");
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
