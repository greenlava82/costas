// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Globalization;

namespace Ft8Client.Core.Wspr;

/// <summary>
/// The radio power and audio attenuation that give a chosen WSPR power (docs/10-wspr.md section 6.3, owner decision
/// 2026-11-30): the radio at the whole watts at or just above the target, never under its lowest setting, and the rest
/// taken off the audio. 27 dBm (500 mW) on a radio whose lowest setting is 5 W is 5 W and -9.99 dB. Worked out from the
/// settings, not measured: it holds only if the transmit audio does not overdrive the radio at 0 dB.
/// </summary>
/// <param name="TargetDbm">The power asked for, as the message reports it.</param>
/// <param name="RadioWatts">The radio's power setting.</param>
/// <param name="AttenuationDb">The audio attenuation, zero or negative, to two decimals.</param>
public sealed record WsprPowerPlan(int TargetDbm, int RadioWatts, double AttenuationDb)
{
    /// <summary>
    /// The plan for <paramref name="targetDbm"/> on a radio set from <paramref name="minWatts"/> to
    /// <paramref name="maxWatts"/>, or null with the reason when the radio cannot reach it.
    /// </summary>
    public static WsprPowerPlan? For(int targetDbm, int maxWatts, int minWatts, out string? refusal)
    {
        refusal = null;
        var target = WsprPower.Watts(targetDbm);
        if (maxWatts < 1 || minWatts < 1 || minWatts > maxWatts)
        {
            refusal = "The radio's power range is not known.";
            return null;
        }
        var radio = Math.Max(minWatts, (int)Math.Ceiling(target - 1e-9));
        if (radio > maxWatts)
        {
            refusal = string.Create(CultureInfo.InvariantCulture, $"{Label(targetDbm)} is more than this radio's {maxWatts} W.");
            return null;
        }
        var attenuation = Math.Min(0, Math.Round(targetDbm - WsprPower.EstimateDbm(radio, 0), 2));
        if (attenuation < WsprPower.MinAttenuationDb)
        {
            refusal = string.Create(CultureInfo.InvariantCulture,
                $"{Label(targetDbm)} is under this radio's reach: its lowest setting, {minWatts} W, less {-WsprPower.MinAttenuationDb} dB, is about {Label(Lowest(minWatts))}.");
            return null;
        }
        return new WsprPowerPlan(targetDbm, radio, attenuation);
    }

    /// <summary>The lowest legal dBm a radio whose lowest setting is <paramref name="minWatts"/> can reach.</summary>
    public static int Lowest(int minWatts)
    {
        var floor = WsprPower.EstimateDbm(minWatts, WsprPower.MinAttenuationDb);
        foreach (var v in WsprPower.Legal)
            if (v >= floor - 0.005) return v; // the plan rounds attenuation to two decimals
        return WsprPower.Legal[^1];
    }

    /// <summary>"500 mW (27 dBm)": a legal power as the operator picks it.</summary>
    public static string Label(int dbm)
    {
        var w = WsprPower.Watts(dbm);
        // The legal values are nominal (27 dBm is 501 mW); two significant figures name them as operators do.
        var (value, unit) = w >= 1 ? (w, "W") : (w * 1000, "mW");
        var scale = Math.Pow(10, Math.Floor(Math.Log10(value)) - 1);
        var shown = Math.Round(value / scale) * scale;
        return string.Create(CultureInfo.InvariantCulture, $"{shown:0.##} {unit} ({dbm} dBm)");
    }
}
