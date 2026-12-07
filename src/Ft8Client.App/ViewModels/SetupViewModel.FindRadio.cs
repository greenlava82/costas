// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Globalization;
using Ft8Client.App.Localization;
using CommunityToolkit.Mvvm.Input;
using Ft8Client.Rig;
using Ft8Client.Rig.Find;

namespace Ft8Client.App.ViewModels;

/// <summary>Station setup, radio step: Find my radio (make, model, port, speed and CI-V address without choosing first).</summary>
public sealed partial class SetupViewModel
{
    /// <summary>Opens a serial port for Find my radio; tests put a stand-in here.</summary>
    internal Func<string, int, ISerialLink> OpenSerial { get; set; } = (port, baud) => new SerialLink(port, baud);

    /// <summary>Lists the serial ports for Find my radio; tests put a fixed list here.</summary>
    internal Func<IReadOnlyList<string>> ListSerialPorts { get; set; } = RigctldRig.SerialPorts;

    /// <summary>How long each question waits for an answer; tests shorten it.</summary>
    internal TimeSpan FindWait { get; set; } = RadioFinder.Wait;

    /// <summary>Test the connection through Hamlib after a radio is found (off in tests, which have no rigctld).</summary>
    internal bool TestAfterFind { get; set; } = true;

    /// <summary>
    /// Asks every serial port, at the common speeds, which radio is there, then chooses its make and model, port, speed
    /// and (for an Icom whose address was changed) its CI-V address, and tests the connection. Only questions are sent;
    /// the radio is never tuned or keyed.
    /// </summary>
    [RelayCommand]
    private async Task FindRadioAsync()
    {
        if (Busy) return;
        RadioChecks.Clear();
        Message = string.Empty;
        Busy = true;
        Readback = string.Empty;
        var scan = new CancellationTokenSource();
        _scan = scan;
        RadioIdentity? found = null;
        try
        {
            await _host.ReleaseRigAsync(); // Costas's own radio connection would hold the port
            var ports = ListSerialPorts().ToList();
            foreach (var p in ports.Where(p => !Ports.Contains(p))) Ports.Add(p);
            RefreshPttPortChoices();
            if (ports.Count == 0)
            {
                Check(false, Loc.T("No serial ports were found. Check the radio's USB cable and its driver, and that the radio is switched on."));
                Track("setup_find_radio", FindProps("no_ports", null));
                return;
            }
            var skipped = new List<(string Port, string Why)>();
            var progress = new Progress<(string Port, int Baud)>(t => Message = Loc.F("Asking {0} at {1} baud…", t.Port, t.Baud.ToString(CultureInfo.InvariantCulture)));
            found = await RadioFinder.FindAsync(ports, RadioFinder.Bauds, OpenSerial, progress, skipped, scan.Token, FindWait);
            Message = string.Empty;
            if (found is null)
            {
                var busy = skipped.Select(s => s.Port).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (busy.Count > 0)
                    Check(false, busy.Count == 1
                        ? Loc.F("{0} could not be opened (another program may have it). Close WSJT-X, JTDX, flrig, OmniRig or the radio's own software, then try again.", busy[0])
                        : Loc.F("{0} could not be opened (another program may have them). Close WSJT-X, JTDX, flrig, OmniRig or the radio's own software, then try again.", string.Join(", ", busy)));
                Check(false, busy.Count == ports.Count
                    ? Loc.T("No radio said which model it is.")
                    : Loc.T("No radio said which model it is. Older radios, and some that need hardware handshaking, do not answer this question: choose the manufacturer and model above, then press Test connection."));
                Track("setup_find_radio", FindProps(busy.Count > 0 ? "port_busy" : "not_found", null));
                return;
            }
            Use(found);
            Track("setup_find_radio", FindProps(found.HamlibModel is null ? "unknown_model" : "found", found));
        }
        catch (OperationCanceledException)
        {
            Message = string.Empty;
            Check(false, Loc.T("Search stopped."));
            Track("setup_find_radio", FindProps("stopped", null));
        }
        finally
        {
            if (ReferenceEquals(_scan, scan)) _scan = null;
            scan.Dispose();
            Busy = false;
        }
        if (found is { HamlibModel: not null } && Model?.Number == found.HamlibModel && TestAfterFind)
        {
            // The test starts a fresh list; keep what was found at its top.
            var line = RadioChecks.FirstOrDefault();
            await ScanAsync();
            if (line is not null && !RadioChecks.Contains(line)) RadioChecks.Insert(0, line);
        }
        else if (found is not null)
        {
            await ApplyDevicesAsync();
        }
    }

    // Fills in what the radio said. A model Costas's Hamlib does not list keeps the port and speed and asks the
    // operator to choose the model.
    private void Use(RadioIdentity found)
    {
        Port = found.Port;
        Baud = found.Baud.ToString(CultureInfo.InvariantCulture);
        var model = found.HamlibModel is { } n ? _allModels.FirstOrDefault(m => m.Number == n) : null;
        if (model is null)
        {
            var maker = _allModels.Select(m => m.Manufacturer).FirstOrDefault(m => string.Equals(m, found.Make, StringComparison.OrdinalIgnoreCase));
            if (maker is not null) Manufacturer = maker;
            Model = null; // never leave another model of that make picked in its place
            Check(true, Loc.F("Found {0}.", found.Label));
            Check(false, found.HamlibModel switch
            {
                null => Loc.T("Costas does not know which Hamlib model that is. Choose the model above, then press Test connection."),
                // No other Yaesu model drives the FTX-1 (its own CAT commands for power, meters and memories), so no
                // "closest model" is offered.
                RadioIds.FtxOneModel => Loc.T("The FTX-1 needs Hamlib 4.7 or newer, and this copy of Hamlib is older. Install a newer Hamlib and choose its folder under Settings › Advanced › Hamlib folder."),
                _ => Loc.T("This copy of Hamlib does not list that model. Choose the closest model above, then press Test connection."),
            });
            return;
        }
        Manufacturer = model.Manufacturer;
        Model = model;
        // Only an empty box, or one holding nothing but a CI-V address, is changed: other settings the operator typed stay.
        var onlyCivAddress = string.IsNullOrWhiteSpace(HamlibConfig)
                             || (HamlibConfig.Trim().StartsWith("civaddr=", StringComparison.OrdinalIgnoreCase) && !HamlibConfig.Contains(','));
        if (found.CivAddress is not null && onlyCivAddress) HamlibConfig = found.HamlibConfig;
        Check(true, Loc.F("Found {0}.", found.Label));
    }

    private Dictionary<string, object> FindProps(string result, RadioIdentity? found)
    {
        var p = new Dictionary<string, object> { ["result"] = result };
        if (found?.HamlibModel is { } n) p["rig_model"] = n.ToString(CultureInfo.InvariantCulture);
        if (found is not null) p["make"] = found.Make;
        return p;
    }
}
