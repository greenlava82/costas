// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Text.Json;

namespace Ft8Client.Data.Settings;

/// <summary>A station profile: who and where I am, my radio and audio. Secrets are not stored here.</summary>
public sealed class StationProfile
{
    /// <summary>Stable id.</summary>
    public string Id { get; set; } = "home";

    /// <summary>Display name.</summary>
    public string Name { get; set; } = "Home";

    /// <summary>My callsign. Empty until setup step 1.</summary>
    public string Callsign { get; set; } = string.Empty;

    /// <summary>My grid, 4 or 6 characters.</summary>
    public string Grid { get; set; } = string.Empty;

    /// <summary>eQSL upload settings for this station.</summary>
    public EqslOptions Eqsl { get; set; } = new();

    /// <summary>Wavelog or Cloudlog uploads for this station.</summary>
    public CloudlogOptions Cloudlog { get; set; } = new();

    /// <summary>Club Log real-time uploads for this station.</summary>
    public ClubLogOptions ClubLog { get; set; } = new();

    /// <summary>HRDLog.net uploads for this station.</summary>
    public HrdLogOptions HrdLog { get; set; } = new();

    /// <summary>WSPR upload and beacon settings for this station.</summary>
    public WsprOptions Wspr { get; set; } = new();

    /// <summary>This station's LoTW account: confirmations and TQSL uploads.</summary>
    public LotwAccountOptions Lotw { get; set; } = new();

    /// <summary>
    /// My exchange for each contest (by <c>ContestId</c> name), as typed: <c>UT</c>, <c>DX</c>, <c>1D UT</c>. Per profile:
    /// the state, class and section belong to the operator and where they are.
    /// </summary>
    public Dictionary<string, string> ContestExchanges { get; set; } = [];

    /// <summary>Radio control.</summary>
    public RigSettings Rig { get; set; } = new();

    /// <summary>Audio devices.</summary>
    public AudioSettings Audio { get; set; } = new();

    /// <summary>
    /// The US licence class whose data segments the transmit guard keeps to: <c>extra</c>, <c>advanced</c>,
    /// <c>general</c>, <c>technician</c>, or <c>none</c> (not US, band limits only). Null until chosen: then the older
    /// <see cref="OperatingSettings.UsDataSegmentsOnly"/> switch decides (on, as in earlier builds' files: Extra segments; off, as on a new install: none).
    /// </summary>
    public string? LicenceClass { get; set; }

    /// <summary>Transmit power in watts, for the log.</summary>
    public int PowerWatts { get; set; } = 25;

    /// <summary>My first name, sent by PSK and RTTY macros as <c>{MYNAME}</c>.</summary>
    public string OperatorName { get; set; } = string.Empty;

    /// <summary>Where I am, in words, sent as <c>{MYQTH}</c>.</summary>
    public string Qth { get; set; } = string.Empty;

    /// <summary>My radio, sent as <c>{MYRIG}</c>.</summary>
    public string RigDescription { get; set; } = string.Empty;

    /// <summary>My antenna, sent as <c>{MYANT}</c>.</summary>
    public string Antenna { get; set; } = string.Empty;

    /// <summary>A deep copy under a new id and name: same call, grid, power, radio and audio.</summary>
    public StationProfile CopyAs(string id, string name)
    {
        var copy = JsonSerializer.Deserialize<StationProfile>(JsonSerializer.Serialize(this, SettingsStore.Json), SettingsStore.Json)!;
        copy.Id = id;
        copy.Name = name;
        return copy;
    }
}
