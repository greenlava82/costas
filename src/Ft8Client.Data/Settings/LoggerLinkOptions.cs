// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Data.Settings;

/// <summary>
/// Logged contacts sent straight to loggers that do not read WSJT-X UDP: plain ADIF over UDP (HRD Logbook, N1MM Logger+,
/// Log4OM; WSJT-X's "secondary UDP server") and N3FJP's TCP API. Both off until the operator turns them on.
/// </summary>
public sealed class LoggerLinkOptions
{
    /// <summary>Send each logged contact as one ADIF record in a UDP datagram.</summary>
    public bool AdifUdpEnabled { get; set; }

    /// <summary>The logger's address for ADIF over UDP.</summary>
    public string AdifUdpAddress { get; set; } = "127.0.0.1";

    /// <summary>The logger's port for ADIF over UDP: 2333, as WSJT-X and HRD Logbook use.</summary>
    public int AdifUdpPort { get; set; } = 2333;

    /// <summary>Add each logged contact to an N3FJP log through its TCP API.</summary>
    public bool N3fjpEnabled { get; set; }

    /// <summary>The computer N3FJP runs on.</summary>
    public string N3fjpHost { get; set; } = "127.0.0.1";

    /// <summary>N3FJP's API port (1100 unless changed in N3FJP).</summary>
    public int N3fjpPort { get; set; } = 1100;
}
