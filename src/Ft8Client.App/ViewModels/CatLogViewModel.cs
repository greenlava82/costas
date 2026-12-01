// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ft8Client.Rig;
using Ft8Client.App.Localization;

namespace Ft8Client.App.ViewModels;

/// <summary>
/// The CAT log tab in Diagnostics: what Costas sent to the radio and what came back, newest at the bottom. The radio is
/// read through <paramref name="trace"/> on every refresh, so a radio set up again while the window is open is followed.
/// </summary>
public sealed partial class CatLogViewModel(Func<CatTrace?> trace) : ObservableObject
{
    private CatTrace? _shown;
    private long _version = -1;

    /// <summary>The log as text, one exchange per line.</summary>
    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    /// <summary>False when the radio has no CAT link to log (none set up, simulated, VOX).</summary>
    [ObservableProperty]
    public partial bool Available { get; set; }

    /// <summary>How many lines the log holds and its limit.</summary>
    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    /// <summary>When true, refreshes leave the text as it is so it can be read and selected.</summary>
    [ObservableProperty]
    public partial bool Paused { get; set; }

    /// <summary>Reads the log again; does nothing when paused or when nothing has changed since the last refresh.</summary>
    /// <returns>True when the text changed.</returns>
    public bool Refresh()
    {
        if (Paused) return false;
        var t = trace();
        if (ReferenceEquals(t, _shown) && t is not null && t.Version == _version) return false;
        _shown = t;
        Available = t is not null;
        if (t is null)
        {
            _version = -1;
            Text = Loc.T("The CAT log is kept for a radio controlled over CAT (Hamlib, FLRig, DXLab Commander and the like). No such radio is in use: set one up in Station setup.");
            Summary = string.Empty;
            return true;
        }
        _version = t.Version;
        var entries = t.Snapshot();
        Text = entries.Count == 0 ? Loc.T("Nothing has been sent to the radio yet.") : string.Join(Environment.NewLine, entries.Select(e => e.Text()));
        Summary = Loc.F("{0:N0} of the last {1:N0} lines, times in UTC", entries.Count, t.Capacity);
        return true;
    }

    /// <summary>Empties the log.</summary>
    [RelayCommand]
    private void Clear()
    {
        trace()?.Clear();
        var paused = Paused;
        Paused = false;
        Refresh();
        Paused = paused;
    }

    partial void OnPausedChanged(bool value)
    {
        if (!value) Refresh();
    }
}
