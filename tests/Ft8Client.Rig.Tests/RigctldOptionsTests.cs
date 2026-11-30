// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Rig.Tests;

public sealed class RigctldOptionsTests
{
    private const int Ft710 = 1049;

    private static string? ConfigArg(RigctldOptions o)
    {
        var a = o.Arguments(4532);
        var i = a.ToList().IndexOf("-C");
        return i < 0 ? null : a[i + 1];
    }

    [Fact]
    public void Arguments_PowerOnOff_NoConfigArgument()
    {
        ConfigArg(new RigctldOptions("rigctld", Ft710, "COM3", 38400)).Should().BeNull();
    }

    [Fact]
    public void Arguments_PowerOn_AsksHamlibToSwitchTheRadioOn()
    {
        var o = new RigctldOptions("rigctld", Ft710, "COM3", 38400, PowerOnAtStart: true);
        o.PowersOn.Should().BeTrue();
        ConfigArg(o).Should().Be("auto_power_on=1");
    }

    [Fact]
    public void Arguments_PowerOnWithOtherSettings_KeepsThemAndAddsIt()
    {
        var o = new RigctldOptions("rigctld", 3073, "COM4", 19200, Config: " civaddr=0x94 , retry=3", PowerOnAtStart: true);
        ConfigArg(o).Should().Be("civaddr=0x94,retry=3,auto_power_on=1");
    }

    [Fact]
    public void Arguments_OperatorTypedAutoPowerOn_NotRepeated()
    {
        var o = new RigctldOptions("rigctld", Ft710, "COM3", 38400, Config: "AUTO_POWER_ON=0", PowerOnAtStart: true);
        ConfigArg(o).Should().Be("AUTO_POWER_ON=0", "what the operator typed in Hamlib settings wins");
    }

    [Fact]
    public void Arguments_NetworkModel_NeverPowersOn()
    {
        var o = new RigctldOptions("rigctld", 2, "127.0.0.1:4532", null, PowerOnAtStart: true);
        o.PowersOn.Should().BeFalse("the radio belongs to the program at the other end");
        ConfigArg(o).Should().BeNull();
    }

    [Fact]
    public void Arguments_ConfigOnly_PassedTrimmed()
    {
        ConfigArg(new RigctldOptions("rigctld", 3073, "COM4", 19200, Config: "civaddr=0x94 ")).Should().Be("civaddr=0x94");
    }
}
