// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Data.Settings;

/// <summary>The contents of <c>settings.json</c>. Never holds secrets.</summary>
public sealed class AppSettings
{
    /// <summary>Current schema version.</summary>
    public const int CurrentSchema = 5;

    /// <summary>Schema version of the file.</summary>
    public int Schema { get; set; } = CurrentSchema;

    /// <summary>Active profile id.</summary>
    public string ActiveProfile { get; set; } = "home";

    /// <summary>Station profiles.</summary>
    public List<StationProfile> Profiles { get; set; } = [new()];

    /// <summary>Operating.</summary>
    public OperatingSettings Operating { get; set; } = new();

    /// <summary>Ranking.</summary>
    public RankingOptions Ranking { get; set; } = new();

    /// <summary>QRZ.</summary>
    public QrzOptions Qrz { get; set; } = new();

    /// <summary>LoTW.</summary>
    public LotwOptions Lotw { get; set; } = new();

    /// <summary>The Hunt list.</summary>
    public HuntOptions Hunt { get; set; } = new();

    /// <summary>Calls that are hidden and never answered, per band and mode.</summary>
    public List<BlockEntry> Blocked { get; set; } = [];

    /// <summary>Desktop notifications for Hunt list alerts and callers.</summary>
    public NotificationOptions Notifications { get; set; } = new();

    /// <summary>PSK Reporter.</summary>
    public PskReporterOptions PskReporter { get; set; } = new();

    /// <summary>Reverse Beacon Network.</summary>
    public ReverseBeaconOptions ReverseBeacon { get; set; } = new();

    /// <summary>DX cluster spots.</summary>
    public DxClusterOptions DxCluster { get; set; } = new();

    /// <summary>Parks on the Air spots.</summary>
    public PotaOptions Pota { get; set; } = new();

    /// <summary>Announced DXpeditions (NG3K).</summary>
    public DxpeditionOptions Dxpeditions { get; set; } = new();

    /// <summary>UDP.</summary>
    public UdpOptions Udp { get; set; } = new();

    /// <summary>Read-only rigctld port for other programs.</summary>
    public CatShareOptions CatShare { get; set; } = new();

    /// <summary>Remote control from a phone.</summary>
    public RemoteOptions Remote { get; set; } = new();

    /// <summary>Publishing station events to an MQTT broker.</summary>
    public MqttOptions Mqtt { get; set; } = new();

    /// <summary>Logged contacts sent to loggers as plain ADIF over UDP or through N3FJP's API.</summary>
    public LoggerLinkOptions Loggers { get; set; } = new();

    /// <summary>Files.</summary>
    public FilesOptions Files { get; set; } = new();

    /// <summary>Log view Export ADIF choices.</summary>
    public LogExportOptions LogExport { get; set; } = new();

    /// <summary>Appearance.</summary>
    public AppearanceOptions Appearance { get; set; } = new();

    /// <summary>The heard-here map on the Operate view.</summary>
    public MapOptions Map { get; set; } = new();

    /// <summary>Paths.</summary>
    public PathOptions Paths { get; set; } = new();

    /// <summary>Update checks.</summary>
    public UpdateOptions Updates { get; set; } = new();

    /// <summary>Anonymous usage statistics.</summary>
    public UsageOptions Usage { get; set; } = new();

    /// <summary>Developer mode (hidden).</summary>
    public DeveloperOptions Developer { get; set; } = new();

    /// <summary>Window.</summary>
    public WindowOptions Window { get; set; } = new();

    /// <summary>True once the first-run setup has been finished or skipped.</summary>
    public bool SetupComplete { get; set; }

    /// <summary>The active profile, created if missing.</summary>
    public StationProfile Profile
    {
        get
        {
            var p = Profiles.FirstOrDefault(x => x.Id == ActiveProfile);
            if (p is not null) return p;
            if (Profiles.Count == 0) Profiles.Add(new StationProfile());
            ActiveProfile = Profiles[0].Id;
            return Profiles[0];
        }
    }
}
