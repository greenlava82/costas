// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.App.Engine;

/// <summary>
/// What setting the beacon's power came to. <see cref="Refusal"/> set: the beacon does not start, because the radio
/// reports its power but did not confirm the one asked for (it may still be at a much higher setting, docs/10-wspr.md
/// section 6.3). Otherwise <see cref="Note"/> is a line for the operator, or null when the radio took it exactly.
/// </summary>
/// <param name="Note">A line for the operator ("Set the power on the radio; Costas cannot."), or null.</param>
/// <param name="Refusal">Why the beacon must not transmit, or null.</param>
public sealed record BeaconPowerResult(string? Note = null, string? Refusal = null)
{
    /// <summary>The radio took the power asked for.</summary>
    public static BeaconPowerResult Set { get; } = new();
}
