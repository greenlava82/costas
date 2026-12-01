// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Globalization;

namespace Ft8Client.Rig.Find;

/// <summary>A radio that answered <see cref="RadioFinder"/>: who it is and where.</summary>
/// <param name="Make">Manufacturer as Hamlib lists it, such as Icom.</param>
/// <param name="Name">Model, such as IC-7300.</param>
/// <param name="HamlibModel">Hamlib model number, or null when the radio named itself but Costas does not know which
/// Hamlib model it is (the operator chooses).</param>
/// <param name="Port">Serial port.</param>
/// <param name="Baud">Speed it answered at.</param>
/// <param name="CivAddress">An Icom radio's CI-V address as it answered, else null.</param>
/// <param name="DefaultCivAddress">The CI-V address the model ships with (Hamlib's default), else null.</param>
public sealed record RadioIdentity(string Make, string Name, int? HamlibModel, string Port, int Baud, int? CivAddress = null, int? DefaultCivAddress = null)
{
    /// <summary>Hamlib settings the radio needs: civaddr when an Icom's address was changed from the default, else empty.</summary>
    public string HamlibConfig => CivAddress is { } a && a != DefaultCivAddress
        ? "civaddr=0x" + a.ToString("X2", CultureInfo.InvariantCulture)
        : string.Empty;

    /// <summary>One line for the operator, such as "Icom IC-7300 on COM3 at 115200 baud".</summary>
    public string Label
    {
        get
        {
            var civ = CivAddress is { } a ? $", CI-V address {a:X2}h" : string.Empty;
            return $"{Make} {Name} on {Port} at {Baud.ToString(CultureInfo.InvariantCulture)} baud{civ}";
        }
    }
}
