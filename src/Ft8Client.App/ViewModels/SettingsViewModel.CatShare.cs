// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Ft8Client.Data.Settings;
using Ft8Client.Rig.Share;

namespace Ft8Client.App.ViewModels;

/// <summary>Settings › Other programs › Share the radio: the read-only CAT port for other programs.</summary>
public sealed partial class SettingsViewModel
{
    /// <summary>Offer the read-only CAT port.</summary>
    [ObservableProperty]
    public partial bool CatShareEnabled { get; set; }

    /// <summary>Its TCP port.</summary>
    [ObservableProperty]
    public partial string CatSharePort { get; set; } = "4532";

    /// <summary>Also accept programs on other computers on the local network.</summary>
    [ObservableProperty]
    public partial bool CatShareLan { get; set; }

    /// <summary>What the port is doing now, as saved (changes apply on Save).</summary>
    [ObservableProperty]
    public partial string CatShareStatus { get; set; } = string.Empty;

    private void LoadCatShare(AppSettings s)
    {
        CatShareEnabled = s.CatShare.Enabled;
        CatSharePort = s.CatShare.Port.ToString(CultureInfo.InvariantCulture);
        CatShareLan = s.CatShare.AllowLan;
        CatShareStatus = _host.CatShare?.Status ?? string.Empty;
        if (_host.CatShare is { } share) share.StatusChanged += OnCatShareChanged;
    }

    private void StoreCatShare(AppSettings s)
    {
        s.CatShare.Enabled = CatShareEnabled;
        s.CatShare.Port = CatSharePortNumber(CatSharePort, s.CatShare.Port);
        s.CatShare.AllowLan = CatShareLan;
    }

    /// <summary>The port typed, or <paramref name="fallback"/> when it is not a whole number from 1 to 65535.</summary>
    internal static int CatSharePortNumber(string text, int fallback) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) && p is >= 1 and <= 65535
            ? p
            : fallback is >= 1 and <= 65535 ? fallback : CatShareServer.DefaultPort;

    private void DetachCatShare()
    {
        if (_host.CatShare is { } share) share.StatusChanged -= OnCatShareChanged;
    }

    private void OnCatShareChanged() => MainViewModel.Dispatch(() => CatShareStatus = _host.CatShare?.Status ?? string.Empty);
}
