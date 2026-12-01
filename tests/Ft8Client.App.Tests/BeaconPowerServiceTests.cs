// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.App.Services;
using Ft8Client.Core.Time;
using Ft8Client.Rig;

namespace Ft8Client.App.Tests;

/// <summary>
/// The beacon's power on a simulated radio: a share under the radio's lowest setting, or a setting the radio does not
/// confirm, refuses the beacon (owner decision 2026-11-30), and a radio that raises a request teaches its floor.
/// </summary>
public class BeaconPowerServiceTests
{
    private readonly SimulatedRig _rig = new(new ManualClock(new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc))) { PowerWatts = 50 };

    private async Task<RadioPowerService> PowerAsync()
    {
        var p = new RadioPowerService(() => _rig, () => false);
        await p.RefreshAsync();
        return p;
    }

    [Fact]
    public async Task ApplyAsync_AtTheFloor_SetsIt()
    {
        var b = new BeaconPowerService(await PowerAsync());

        (await b.ApplyAsync(5)).Should().Be(Engine.BeaconPowerResult.Set);

        _rig.PowerWatts.Should().Be(5);
    }

    [Fact]
    public async Task ApplyAsync_UnderTheDriversFloor_RefusedWithoutTouchingTheRadio()
    {
        var b = new BeaconPowerService(await PowerAsync());

        var r = await b.ApplyAsync(4);

        r.Refusal.Should().Be("Beacon not started: 4% of 100 W is 4 W, under the radio's lowest setting of 5 W. Use at least 5% and lower the output with attenuation.");
        _rig.PowerWatts.Should().Be(50, "nothing was sent to the radio");
    }

    // The case seen on air, with a driver that does not know the floor: the radio ignores 4 W and stays at 50 W.
    [Fact]
    public async Task ApplyAsync_RadioDoesNotConfirm_RefusedSayingWhereItIs()
    {
        _rig.DriverMinWatts = 1;
        _rig.RefusesUnderMin = true;
        var b = new BeaconPowerService(await PowerAsync());

        var r = await b.ApplyAsync(4);

        r.Refusal.Should().Be("Beacon not started: the radio did not confirm 4 W (the radio did not take the power change). It last read 50 W.");
        _rig.PowerWatts.Should().Be(50);
    }

    [Fact]
    public async Task ApplyAsync_RadioRaisesTheRequest_RefusedAndTheFloorIsLearned()
    {
        _rig.DriverMinWatts = 1;
        var power = await PowerAsync();
        var b = new BeaconPowerService(power);

        (await b.ApplyAsync(3)).Refusal.Should().Be("Beacon not started: the radio did not confirm 3 W (the radio set 5 W, its lowest setting). It last read 5 W.");

        power.Power!.MinWatts.Should().Be(5, "the radio raised 3 W to 5 W");
        (await b.ApplyAsync(4)).Refusal.Should().StartWith("Beacon not started: 4% of 100 W is 4 W, under the radio's lowest setting of 5 W.");
        (await power.SetAsync(2)).Should().Be("Power must be between 5 and 100 W.");
    }

    [Fact]
    public async Task ApplyAsync_RadioDoesNotReportPower_NoteOnly()
    {
        _rig.PowerWatts = null;
        var b = new BeaconPowerService(await PowerAsync());

        (await b.ApplyAsync(4)).Should().Be(new Engine.BeaconPowerResult(Note: BeaconPowerService.SetItYourself));
    }

    [Theory]
    [InlineData(100, 5, 5)]
    [InlineData(200, 5, 3)] // 3% of 200 W is 6 W; 2% is 4 W
    [InlineData(10, 1, 5)]  // 5% of 10 W is 0.5 W, rounded up to 1 W
    [InlineData(100, 1, 1)]
    public void FloorPercent_Radio_IsTheLeastShareReachingItsLowestSetting(int max, int min, int expected) =>
        BeaconPowerService.FloorPercent(new RigPower(50, max, min)).Should().Be(expected);
}
