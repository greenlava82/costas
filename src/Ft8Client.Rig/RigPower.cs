// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.


namespace Ft8Client.Rig;

/// <summary>The radio's transmit power setting and the range it can be set to, in whole watts.</summary>
/// <param name="Watts">The power setting.</param>
/// <param name="MaxWatts">The most the radio can be set to on this band and mode.</param>
/// <param name="MinWatts">
/// The least it can be set to: from the Hamlib driver's RFPOWER range (5 W on a 100 W FT-710), or 1 W when the driver
/// does not say. A lower request is refused by the radio or raised to this.
/// </param>
public sealed record RigPower(int Watts, int MaxWatts, int MinWatts = TxPower.MinWatts);
