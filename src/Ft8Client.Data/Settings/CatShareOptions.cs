// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Data.Settings;

/// <summary>Settings › Other programs › Share the radio: a read-only rigctld port for loggers and other programs.</summary>
public sealed class CatShareOptions
{
    /// <summary>Offer the port. Off until the operator turns it on.</summary>
    public bool Enabled { get; set; }

    /// <summary>TCP port; 4532 is rigctld's own default, which loggers expect.</summary>
    public int Port { get; set; } = 4532;

    /// <summary>Also accept programs on other computers on the local network (else this computer only).</summary>
    public bool AllowLan { get; set; }
}
