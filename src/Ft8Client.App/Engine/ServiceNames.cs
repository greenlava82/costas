// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.App.Engine;

/// <summary>Keys of <see cref="SessionSnapshot.Services"/>.</summary>
public static class ServiceNames
{
    /// <summary>Rig control.</summary>
    public const string Radio = "radio";

    /// <summary>Audio devices.</summary>
    public const string Audio = "audio";

    /// <summary>The jt9 decoder.</summary>
    public const string Decoder = "decoder";

    /// <summary>QRZ.</summary>
    public const string Qrz = "qrz";

    /// <summary>LoTW.</summary>
    public const string Lotw = "lotw";

    /// <summary>eQSL uploads.</summary>
    public const string Eqsl = "eqsl";

    /// <summary>PSK Reporter.</summary>
    public const string Psk = "psk";

    /// <summary>The Reverse Beacon Network.</summary>
    public const string Rbn = "rbn";

    /// <summary>The DX cluster node.</summary>
    public const string Cluster = "cluster";

    /// <summary>The POTA spot feed.</summary>
    public const string Pota = "pota";

    /// <summary>NG3K's announced DXpeditions (ADXO) feed.</summary>
    public const string Dxpeditions = "dxpeditions";

    /// <summary>Uploads to the operator's Wavelog or Cloudlog logbook.</summary>
    public const string Cloudlog = "cloudlog";

    /// <summary>Real-time uploads to Club Log.</summary>
    public const string ClubLog = "clublog";

    /// <summary>Uploads to HRDLog.net.</summary>
    public const string HrdLog = "hrdlog";

    /// <summary>Uploads of the WSPR signals heard to WSPRnet; shown once turned on.</summary>
    public const string Wsprnet = "wsprnet";

    /// <summary>The connection to a FlexRadio's API for its paired amplifier and tuner.</summary>
    public const string Accessories = "accessories";

    /// <summary>Publishing station events to the operator's MQTT broker; shown only once turned on.</summary>
    public const string Mqtt = "mqtt";

    /// <summary>The ADIF log copy in the backups folder; shown in the bottom bar only when it cannot be written.</summary>
    public const string LogCopy = "logcopy";

    /// <summary>
    /// Logged contacts sent to loggers as ADIF over UDP or through N3FJP's API; shown in the bottom bar only when a send
    /// failed.
    /// </summary>
    public const string Loggers = "loggers";
}
