// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Net;
using System.Net.Sockets;
using Ft8Client.App.Services;
using Ft8Client.Data.Settings;
using Ft8Client.Rig;

namespace Ft8Client.App.Tests;

/// <summary>Settings › Other programs › Share the radio: the port opens, moves and closes with the settings.</summary>
public sealed class CatShareServiceTests
{
    private static readonly IRig NoHamlib = new VoxRig(14_074_000);

    private static CatShareOptions On(int port = 0, bool lan = false) => new() { Enabled = true, Port = port, AllowLan = lan };

    [Fact]
    public async Task ApplyAsync_Off_NoPortAndStatusOff()
    {
        await using var share = new CatShareService(null, () => NoHamlib);

        await share.ApplyAsync(new CatShareOptions());

        share.Running.Should().BeFalse();
        share.Status.Should().Be("Off.");
    }

    [Fact]
    public async Task ApplyAsync_OnWithoutAHamlibRadio_PortOpenAndSaysNothingToShare()
    {
        await using var share = new CatShareService(null, () => NoHamlib);
        var changed = 0;
        share.StatusChanged += () => Interlocked.Increment(ref changed);

        await share.ApplyAsync(On());

        share.Running.Should().BeTrue();
        share.Port.Should().BeGreaterThan(0);
        share.Status.Should().Contain($"Port {share.Port} is open").And.Contain("this computer only").And.Contain("nothing to share");
        changed.Should().Be(1);
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, share.Port!.Value, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ApplyAsync_Lan_StatusSaysNetwork()
    {
        await using var share = new CatShareService(null, () => NoHamlib);

        await share.ApplyAsync(On(lan: true));

        share.Status.Should().Contain("local network");
    }

    [Fact]
    public async Task ApplyAsync_TurnedOff_PortClosed()
    {
        await using var share = new CatShareService(null, () => NoHamlib);
        await share.ApplyAsync(On());
        var port = share.Port!.Value;

        await share.ApplyAsync(new CatShareOptions { Enabled = false, Port = port });

        share.Running.Should().BeFalse();
        share.Status.Should().Be("Off.");
        using var again = new TcpListener(IPAddress.Loopback, port);
        again.Start();
        again.Stop();
    }

    [Fact]
    public async Task ApplyAsync_PortInUse_StatusSaysSoAndTurningOffClearsIt()
    {
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        var taken = ((IPEndPoint)other.LocalEndpoint).Port;
        await using var share = new CatShareService(null, () => NoHamlib);

        await share.ApplyAsync(On(taken));

        share.Running.Should().BeFalse();
        share.Status.Should().Contain($"Port {taken} is already in use");
        await share.ApplyAsync(new CatShareOptions());
        share.Status.Should().Be("Off.");
        other.Stop();
    }

    [Fact]
    public async Task ApplyAsync_PortInUseThenFreed_SameSettingsTryAgain()
    {
        var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        var taken = ((IPEndPoint)other.LocalEndpoint).Port;
        await using var share = new CatShareService(null, () => NoHamlib);
        await share.ApplyAsync(On(taken));
        other.Stop();

        await share.ApplyAsync(On(taken));

        share.Running.Should().BeTrue("saving again after closing the other program opens the port");
        share.Port.Should().Be(taken);
    }

    [Fact]
    public async Task ApplyAsync_SameSettingsAgain_KeepsTheSamePort()
    {
        await using var share = new CatShareService(null, () => NoHamlib);
        await share.ApplyAsync(On());
        var port = share.Port!.Value;
        await share.ApplyAsync(On(port));
        var changed = 0;
        share.StatusChanged += () => Interlocked.Increment(ref changed);

        await share.ApplyAsync(On(port));

        share.Port.Should().Be(port);
        changed.Should().Be(0, "nothing changed");
    }

    [Fact]
    public async Task ApplyAsync_PortChanged_MovesToTheNewPort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var free = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        await using var share = new CatShareService(null, () => NoHamlib);
        await share.ApplyAsync(On());
        var first = share.Port!.Value;

        await share.ApplyAsync(On(free));

        share.Port.Should().Be(free);
        using var again = new TcpListener(IPAddress.Loopback, first);
        again.Start();
        again.Stop();
    }

    [Fact]
    public async Task DisposeAsync_Running_ClosesPortAndLaterApplyDoesNothing()
    {
        var share = new CatShareService(null, () => NoHamlib);
        await share.ApplyAsync(On());
        var port = share.Port!.Value;

        await share.DisposeAsync();
        await share.ApplyAsync(On(port));

        share.Running.Should().BeFalse();
        using var again = new TcpListener(IPAddress.Loopback, port);
        again.Start();
        again.Stop();
    }

    [Fact]
    public void Start_NoSettings_Throws()
    {
        var share = new CatShareService(null, () => NoHamlib);

        share.Invoking(s => s.Start()).Should().Throw<InvalidOperationException>();
    }
}
