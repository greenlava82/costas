// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.App.Engine;
using Ft8Client.Rig;

using Ft8Client.App.Localization;

namespace Ft8Client.App.Services;

/// <summary>
/// Sets the radio's power for the WSPR beacon (a share of its maximum) and puts the old setting back when the beacon stops,
/// only while nothing is being transmitted (<see cref="RadioPowerService.CanChange"/>). A share under the radio's lowest
/// setting, or a setting the radio does not confirm, refuses the beacon (owner decision 2026-11-30). A radio that does not
/// report its power is left alone and the operator is told to set it. Nothing here keys the radio.
/// </summary>
public sealed class BeaconPowerService(RadioPowerService power, TimeSpan? restoreWait = null) : IBeaconPower
{
    /// <summary>What the operator is told when the radio's power cannot be changed from here.</summary>
    public static string SetItYourself => Loc.T("Set the power on the radio; Costas cannot.");

    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly TimeSpan _restoreWait = restoreWait ?? TimeSpan.FromMinutes(3);
    private int? _previousWatts;

    /// <summary>The watts <paramref name="percent"/> of the radio's maximum asks for.</summary>
    public static int WattsFor(RigPower p, int percent) => (int)Math.Round(p.MaxWatts * percent / 100.0, MidpointRounding.AwayFromZero);

    /// <summary>The lowest percent that asks for at least the radio's lowest setting (5 on a 100 W FT-710).</summary>
    public static int FloorPercent(RigPower p)
    {
        for (var pct = 1; pct < 100; pct++)
            if (WattsFor(p, pct) >= p.MinWatts) return pct;
        return 100;
    }

    /// <inheritdoc />
    public Task<BeaconPowerResult> ApplyAsync(int percent) => ApplyAsync(now =>
    {
        var watts = WattsFor(now, percent);
        return watts >= now.MinWatts ? (watts, null)
            : (watts, Loc.F("Beacon not started: {0}% of {1} W is {2} W, under the radio's lowest setting of {3} W. Use at least {4}% and lower the output with attenuation.",
                percent, now.MaxWatts, watts, now.MinWatts, FloorPercent(now)));
    });

    /// <inheritdoc />
    public Task<BeaconPowerResult> ApplyWattsAsync(int watts) => ApplyAsync(now =>
        watts >= now.MinWatts && watts <= now.MaxWatts ? (watts, null)
            : (watts, Loc.F("Beacon not started: {0} W is outside the radio's {1} to {2} W.", watts, now.MinWatts, now.MaxWatts)));

    // Reads the radio's power, picks the watts (or a refusal) from it, and sets them; a radio that does not report its power
    // is left to the operator.
    private async Task<BeaconPowerResult> ApplyAsync(Func<RigPower, (int Watts, string? Refusal)> pick)
    {
        await _busy.WaitAsync().ConfigureAwait(false);
        try
        {
            await power.RefreshAsync().ConfigureAwait(false);
            if (power.Power is not { } now) return new BeaconPowerResult(Note: SetItYourself);
            var (watts, refusal) = pick(now);
            if (refusal is not null) return new BeaconPowerResult(Refusal: refusal);
            // Only the first Apply of a run remembers: the setting before the beacon is what comes back.
            _previousWatts ??= now.Watts;
            var note = await power.SetAsync(watts).ConfigureAwait(false);
            if (note is null) return BeaconPowerResult.Set;
            // The radio may still be at its old setting (50 W for an FT-8 contact): nothing is sent at a power not confirmed.
            var at = power.Power is { } p ? Loc.F(" It last read {0} W.", p.Watts) : string.Empty;
            return new BeaconPowerResult(Refusal: Loc.F("Beacon not started: the radio did not confirm {0} W ({1}{2}).{3}", watts, char.ToLowerInvariant(note[0]), note[1..].TrimEnd('.'), at));
        }
        finally
        {
            _busy.Release();
        }
    }

    /// <inheritdoc />
    public async Task RestoreAsync()
    {
        await _busy.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_previousWatts is not { } watts) return;
            // A transmission in progress when the beacon stopped finishes first; its power is not changed under it.
            var until = DateTime.UtcNow + _restoreWait;
            while (!power.CanChange && DateTime.UtcNow < until) await Task.Delay(250).ConfigureAwait(false);
            if (!power.CanChange) return; // left as it is; the operator sees the setting on the screen
            await power.SetAsync(watts).ConfigureAwait(false);
            _previousWatts = null;
        }
        finally
        {
            _busy.Release();
        }
    }
}
