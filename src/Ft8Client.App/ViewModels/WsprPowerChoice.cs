// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core.Wspr;

namespace Ft8Client.App.ViewModels;

/// <summary>One legal WSPR power in the picker, shown as operators name it: "500 mW (27 dBm)".</summary>
/// <param name="Dbm">The power in dBm, as the message reports it.</param>
public sealed record WsprPowerChoice(int Dbm)
{
    /// <summary>Every legal power, lowest first.</summary>
    public static IReadOnlyList<WsprPowerChoice> All { get; } = [.. WsprPower.Legal.Select(d => new WsprPowerChoice(d))];

    /// <summary>"500 mW (27 dBm)".</summary>
    public string Label { get; } = WsprPowerPlan.Label(Dbm);

    /// <inheritdoc />
    public override string ToString() => Label;
}
