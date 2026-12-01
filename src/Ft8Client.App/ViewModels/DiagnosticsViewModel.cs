// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ft8Client.Core;
using Ft8Client.App.Services;
using Ft8Client.Data.Secrets;
using Ft8Client.Rig;
using Ft8Client.App.Localization;

namespace Ft8Client.App.ViewModels;

/// <summary>Diagnostics: the numbers behind the indicators, and the support bundle.</summary>
public sealed partial class DiagnosticsViewModel : ObservableObject
{
    private readonly AppHost _host;

    /// <summary>Creates the view model.</summary>
    public DiagnosticsViewModel(AppHost host)
    {
        _host = host;
        CatLog = new CatLogViewModel(() => _host.Rig.Trace);
        Refresh();
    }

    /// <summary>The CAT log tab.</summary>
    public CatLogViewModel CatLog { get; }

    /// <summary>Rows.</summary>
    public ObservableCollection<DiagRow> Rows { get; } = [];

    /// <summary>Message.</summary>
    [ObservableProperty]
    public partial string Message { get; set; } = string.Empty;

    /// <summary>Reloads values.</summary>
    [RelayCommand]
    public void Refresh()
    {
        var s = _host.Session.Snapshot;
        Rows.Clear();
        void Add(string k, string v) => Rows.Add(new DiagRow(k, v));
        Add("Version", $"{AppInfo.ProductName} {AppInfo.Version}");
        Add("Mode", _host.Simulating ? "Simulation" : "Live");
        Add(Loc.T("Data folder"), _host.Paths.Root);
        Add("jt9", _host.Jt9Path ?? Loc.T("not found"));
        if (_host.Decoder is { } dec)
        {
            Add(Loc.T("jt9 runs"), dec.Description);
            Add(Loc.T("jt9 starts"), dec.ProcessStarts.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        Add(Loc.T("Decode time, last slot"), $"{s.LastDecodeTime.TotalSeconds:0.00} s");
        Add(Loc.T("Median DT, last slot"), s.MedianDt is { } dt ? $"{dt:+0.00;-0.00} s" : "—");
        Add(Loc.T("Clock correction"), Core.Time.ClockCorrection.Text(_host.CorrectedClock.Correction));
        Add(Loc.T("PC clock offset (SNTP)"), _host.Sntp is { } n ? Loc.F("{0:+0.000;-0.000} s (round trip {1:0} ms)", n.Offset.TotalSeconds, n.RoundTrip.TotalMilliseconds) : Loc.T("not measured"));
        Add(Loc.T("Audio dropouts"), _host.Pump?.Dropouts.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "—");
        Add(Loc.T("Input level"), _host.Pump is { } p ? Loc.F("{0:0} dBFS", p.LevelDbfs) : "—");
        if (_host.Rig is RigctldRig r)
        {
            Add("rigctld", r.ProcessRunning ? "running" : "stopped");
            Add(Loc.T("rigctld restarts"), r.Restarts.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Add(Loc.T("CAT round trip"), Loc.F("{0:0} ms", r.LastRoundTrip.TotalMilliseconds));
        }
        else
        {
            Add("Radio", _host.Rig.Name);
        }
        Add(Loc.T("Transmit meters, last transmission"), TxMeterText.Summary(s.TxMeters));
        foreach (var (name, st) in s.Services) Add(Loc.F("Status: {0}", name), $"{st.Health} · {st.Message}");
        Add(Loc.T("Upload queue"), _host.Uploads.Count().ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add(Loc.T("Contacts in log"), _host.Qsos.Count().ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add(Loc.T("Country file"), _host.Countries.Version);
        Add(Loc.T("Credential store"), _host.Secrets.IsPersistent ? "system" : Loc.T("memory only"));
        CatLog.Refresh();
    }

    /// <summary>Writes a zip of logs and settings (no secrets) into the data folder. A file problem shows as a message, never a crash.</summary>
    [RelayCommand]
    private void SaveBundle()
    {
        IReadOnlyList<string> secrets;
        string? catLog;
        try
        {
            secrets = SecretNames.All(_host.Settings.Current.Profiles.Select(p => p.Id))
                .Select(_host.Secrets.Get).Where(v => v is not null).Select(v => v!).ToList();
            catLog = _host.Rig.Trace?.Text();
        }
        catch (Exception e)
        {
            // The secrets are needed to scrub the bundle, so without them nothing is written.
            Serilog.Log.Warning(e, "Diagnostics bundle not saved: could not read the values to remove");
            Message = Loc.F("Could not save the diagnostics bundle: {0}", e.Message);
            return;
        }
        if (DiagnosticsBundle.TrySave(_host.Paths.Root, DateTime.UtcNow, _host.Paths.Settings, _host.Paths.Logs, Rows.Select(r => (r.Key, r.Value)),
                                      secrets, catLog, out var path, out var error))
        {
            Message = Loc.F("Saved {0}", path);
        }
        else
        {
            Serilog.Log.Warning("Diagnostics bundle not saved: {Error}", error);
            Message = Loc.F("Could not save the diagnostics bundle: {0}", error);
        }
    }
}
