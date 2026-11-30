// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Integrations.HrdLog;

/// <summary>What one HRDLog.net upload came to.</summary>
public enum HrdLogOutcome
{
    /// <summary>Stored, or already in the log (<c>&lt;insert&gt;1</c> or <c>&lt;insert&gt;0</c>).</summary>
    Stored,

    /// <summary>The record was refused; sending it again cannot help.</summary>
    Rejected,

    /// <summary>The callsign or upload code was refused: wait until the operator changes them.</summary>
    Refused,

    /// <summary>A network or service fault: try again later.</summary>
    Retry,
}
