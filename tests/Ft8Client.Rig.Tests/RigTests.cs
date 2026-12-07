// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core.Processes;
using Ft8Client.Core.Time;
using Ft8Client.Rig;
using Ft8Client.Rig.Find;
using Ft8Client.Tests.Shared;

namespace Ft8Client.Rig.Tests;

public class RigTests
{
    [Fact]
    public void Reply_ExtendedProtocol_Parses()
    {
        var r = RigctldReply.Parse(["get_mode:", "Mode: PKTUSB", "Passband: 3000", "RPRT 0"]);
        r.Ok.Should().BeTrue();
        r["Mode"].Should().Be("PKTUSB");
        r["Passband"].Should().Be("3000");
        RigctldReply.Parse(["set_freq: nonsense", "RPRT -1"]).Code.Should().Be(-1);
        RigctldReply.Parse(["get_split_vfo:", "Split: 0", "TX VFO: VFOA", "RPRT 0"])["TX VFO"].Should().Be("VFOA");
    }

    [Theory]
    [InlineData("2400", 2400)]
    [InlineData("0", null)]
    [InlineData("-1", null)]
    [InlineData("wide", null)]
    [InlineData(null, null)]
    public void ParsePassband_HamlibReply_WidthOrNull(string? value, int? hz)
    {
        RigState.ParsePassband(value).Should().Be(hz);
    }

    [Fact]
    public async Task SendAsync_CallerCancelsMidReply_NextCommandGetsItsOwnReply()
    {
        // A slow radio: the first reply is held until the caller has given up on it, so the cancel always lands mid-reply
        // (a fixed 300 ms reply let a busy runner see the reply before its 100 ms cancel). Accepts new connections like
        // rigctld.
        var hold = new TaskCompletionSource();
        var first = 0;
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                System.Net.Sockets.TcpClient c;
                try { c = await l.AcceptTcpClientAsync(TestContext.Current.CancellationToken); }
                catch (Exception) { return; }
                _ = Task.Run(async () =>
                {
                    using (c)
                    {
                        var s = c.GetStream();
                        var r = new StreamReader(s);
                        try
                        {
                            while (await r.ReadLineAsync(TestContext.Current.CancellationToken) is { } line)
                            {
                                var name = line[3..];
                                if (Interlocked.Exchange(ref first, 1) == 0) await hold.Task.WaitAsync(TestContext.Current.CancellationToken);
                                var val = name == "SWR" ? "1.500000" : "0.100000";
                                await s.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"get_level: {name}\n{val}\nRPRT 0\n"), TestContext.Current.CancellationToken);
                            }
                        }
                        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
                        {
                        }
                    }
                }, TestContext.Current.CancellationToken);
            }
        }, TestContext.Current.CancellationToken);
        try
        {
            await using var client = new RigctldClient("127.0.0.1", port, TimeSpan.FromSeconds(2));
            using (var cts = new CancellationTokenSource(100))
            {
                var cancelled = () => client.GetLevelAsync("SWR", cts.Token);
                await cancelled.Should().ThrowAsync<OperationCanceledException>();
            }
            // The late reply now goes out, after the caller gave up.
            hold.SetResult();

            (await client.GetLevelAsync("ALC", TestContext.Current.CancellationToken)).Should().Be(0.1);
            (await client.GetLevelAsync("SWR", TestContext.Current.CancellationToken)).Should().Be(1.5);
        }
        finally
        {
            l.Stop();
        }
    }

    [Fact]
    public void Reply_GetLevel_ValueOnItsOwnLine()
    {
        // Captured from rigctld 4.5.5 (-m 1): "+l SWR" answers with the echo, the bare value, then RPRT.
        var r = RigctldReply.Parse(["get_level: SWR", "1.662162", "RPRT 0"]);
        r.Ok.Should().BeTrue();
        r.BareValues.Should().Equal("1.662162");
        RigctldReply.Parse(["get_level: BOGUS", "RPRT -1"]).BareValues.Should().BeEmpty();
    }

    [Fact]
    public void Reply_Power2mW_MilliwattsByKey()
    {
        // Captured from rigctld 4.5.5 (-m 1): "+\power2mW 0.5 14074000 PKTUSB".
        var r = RigctldReply.Parse(["power2mW: 0.5 14074000 PKTUSB", "Power mW: 50000", "RPRT 0"]);
        r.Ok.Should().BeTrue();
        r["Power mW"].Should().Be("50000");
    }

    [Theory]
    [InlineData(50000L, 50)]
    [InlineData(24600L, 25)]
    [InlineData(500L, 1)]
    [InlineData(400L, null)]
    [InlineData(0L, null)]
    [InlineData(2_500_000L, null)]
    [InlineData(null, null)]
    public void Watts_Milliwatts_RoundedOrNullOutsideRange(long? milliwatts, int? watts)
    {
        TxPower.Watts(milliwatts).Should().Be(watts);
    }

    [Fact]
    public async Task PowerToMilliwatts_DummyRig_ConvertsTheRfPowerLevel()
    {
        var exe = HamlibModels.Find("rigctld", null);
        Assert.SkipWhen(exe is null, "rigctld is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var (p, port) = await StartDummyRigctld(exe!, ct);
        try
        {
            await using var c = new RigctldClient("127.0.0.1", port);
            await c.SetAsync("L RFPOWER 0.25", ct);
            (await c.GetLevelAsync("RFPOWER", ct)).Should().Be(0.25);
            // The dummy rig takes 100 W as full power.
            (await c.PowerToMilliwattsAsync(0.25, 14_074_000, "PKTUSB", ct)).Should().Be(25_000);
        }
        finally
        {
            p.Kill();
            await p.WaitForExitAsync(ct);
            p.Dispose();
        }
    }

    // A dummy-radio rigctld of the test's own on a free port, answering. The port is free when picked, but another test's
    // rigctld can take it first; ours then exits at once, and another port is tried.
    private static async Task<(System.Diagnostics.Process Process, int Port)> StartDummyRigctld(string exe, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var port = RigctldRig.FreePort();
            var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe,
                ["-m", "1", "-P", "RIG", "-T", "127.0.0.1", "-t", port.ToString(System.Globalization.CultureInfo.InvariantCulture)]))!;
            await using (var c = new RigctldClient("127.0.0.1", port))
            {
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15); // a busy runner can be slow to start it
                while (true)
                {
                    try
                    {
                        await c.GetFrequencyAsync(ct);
                        // An answer while ours has exited came from whatever holds the port.
                        if (!p.HasExited) return (p, port);
                        break;
                    }
                    catch (RigException) when (DateTime.UtcNow < deadline && !p.HasExited)
                    {
                        await Task.Delay(100, ct);
                    }
                    catch (RigException) when (p.HasExited)
                    {
                        break;
                    }
                }
            }
            await p.WaitForExitAsync(ct);
            p.Dispose();
            if (attempt == 5) throw new InvalidOperationException("rigctld could not open a TCP port after 5 tries.");
        }
    }

    [Fact]
    public async Task ReadPowerWatts_SimulatedAndAudioOnly_WhatTheyReport()
    {
        var ct = TestContext.Current.CancellationToken;
        (await new SimulatedRig(SystemClock.Instance) { PowerWatts = 40 }.ReadPowerWattsAsync(ct)).Should().Be(40);
        (await new SimulatedRig(SystemClock.Instance).ReadPowerWattsAsync(ct)).Should().BeNull();
        (await new VoxRig(14_074_000).ReadPowerWattsAsync(ct)).Should().BeNull();
    }

    [Fact]
    public async Task SetPowerWatts_Simulated_ClampsToItsRangeAndReadsBack()
    {
        var ct = TestContext.Current.CancellationToken;
        var rig = new SimulatedRig(SystemClock.Instance) { PowerWatts = 40 };
        (await rig.ReadPowerAsync(ct)).Should().Be(new RigPower(40, 100, 5));
        (await rig.SetPowerWattsAsync(2, ct)).Should().Be(new RigPower(5, 100, 5), "the radio's minimum is 5 W");
        (await rig.SetPowerWattsAsync(150, ct)).Should().Be(new RigPower(100, 100, 5));
        rig.Ptt.Should().BeFalse();
    }

    [Theory]
    [InlineData("rigctl Hamlib 4.5.5 Apr 05 11:43:08Z 2023 SHA=6eecd3", "4.5.5")]
    [InlineData("rigctld Hamlib 4.6.5 2025-09-01T00:00:00Z SHA=abcdef", "4.6.5")]
    [InlineData("rigctld, Hamlib 4.7", "4.7")]
    public void Parse_VersionLine_HamlibRelease(string line, string expected) =>
        HamlibVersion.Parse(line).Should().Be(Version.Parse(expected));

    [Fact]
    public void Parse_NoVersion_Null() => HamlibVersion.Parse("command not found").Should().BeNull();

    [Theory]
    [InlineData(1049, "4.5.5", false)]
    [InlineData(1049, null, false)]
    [InlineData(1049, "4.6.5", true)]
    [InlineData(1049, "4.6", true)]
    [InlineData(3073, "4.5.5", true)]
    [InlineData(1, null, true)]
    public void PowerScaleTrusted_Ft710NeedsHamlib46(int model, string? version, bool trusted) =>
        RigctldRig.PowerScaleTrusted(model, version is null ? null : Version.Parse(version)).Should().Be(trusted);

    [Fact]
    public async Task SetPowerWatts_AudioOnly_Null()
    {
        var ct = TestContext.Current.CancellationToken;
        (await new VoxRig(14_074_000).ReadPowerAsync(ct)).Should().BeNull();
        (await new VoxRig(14_074_000).SetPowerWattsAsync(50, ct)).Should().BeNull();
    }

    [Fact]
    public async Task SimulatedRig_TxMeters_ReadOnlyWhileKeyed()
    {
        var rig = new SimulatedRig(new ManualClock(new DateTime(2026, 1, 4, 2, 54, 0, DateTimeKind.Utc)))
        {
            TxMeters = new Core.Transmit.TxMeterReading(0.3, 1.4),
        };
        var ct = TestContext.Current.CancellationToken;
        (await rig.ReadTxMetersAsync(ct)).Should().Be(Core.Transmit.TxMeterReading.None);
        await rig.SetPttAsync(true, ct);
        (await rig.ReadTxMetersAsync(ct)).Should().Be(new Core.Transmit.TxMeterReading(0.3, 1.4));
    }

    [Fact]
    public void Options_Arguments_BindLocalhostAndMapPtt()
    {
        var a = new RigctldOptions("rigctld", 3073, "COM4", 115200, "rts", "COM5").Arguments(4532);
        string.Join(' ', a).Should().Be("-m 3073 -r COM4 -s 115200 -P RTS -p COM5 -T 127.0.0.1 -t 4532");
        string.Join(' ', new RigctldOptions("rigctld", 1, null, null).Arguments(1)).Should().Be("-m 1 -P RIG -T 127.0.0.1 -t 1");
    }

    [Fact]
    public void Options_NetRigctl_UsesServerAddressWithoutBaud()
    {
        string.Join(' ', new RigctldOptions("rigctld", 2, "127.0.0.1:4532", 19200).Arguments(5000))
            .Should().Be("-m 2 -r 127.0.0.1:4532 -P RIG -T 127.0.0.1 -t 5000");
        new HamlibModel(2, "Hamlib", "NET rigctl", "Stable").IsNetwork.Should().BeTrue();
        new HamlibModel(3073, "Icom", "IC-7300", "Stable").IsNetwork.Should().BeFalse();
    }

    [Fact]
    public void Options_Flrig_UsesServerAddressWithoutBaud()
    {
        string.Join(' ', new RigctldOptions("rigctld", 4, "192.168.1.20:12345", 38400).Arguments(4532))
            .Should().Be("-m 4 -r 192.168.1.20:12345 -P RIG -T 127.0.0.1 -t 4532");
    }

    [Theory]
    [InlineData(2, "127.0.0.1:4532", "rigctld")]
    [InlineData(4, "127.0.0.1:12345", "flrig")]
    [InlineData(5, "127.0.0.1:1003", "TRXManager")]
    public void HamlibModel_NetworkModel_HasHamlibDefaultAddress(int number, string address, string server)
    {
        var model = new HamlibModel(number, "Hamlib", "Network", "Stable");
        model.IsNetwork.Should().BeTrue();
        model.DefaultAddress.Should().Be(address);
        model.ServerName.Should().Be(server);
    }

    // Issue #138: a Flex 8600 with SmartSDR CAT COM ports never answered. Hamlib's FlexRadio 6xxx driver (2036) is
    // network only (port_type RIG_PORT_NETWORK in 4.5.5 and 4.6.5), so "-r COM5" is read as a host name.
    [Theory]
    [InlineData(HamlibModel.Flex6xxxModel, "SmartSDR CAT")]
    [InlineData(23005, "SmartSDR")]
    [InlineData(23012, "SmartSDR")]
    public void HamlibModel_FlexNetworkDriver_IsNetworkWithoutDefaultAddress(int number, string server)
    {
        var model = new HamlibModel(number, "FlexRadio", "6xxx", "Stable");
        model.IsNetwork.Should().BeTrue();
        model.DefaultAddress.Should().BeNull();
        model.ServerName.Should().Be(server);
        model.SetupNote.Should().Contain("TS-2000");
    }

    [Fact]
    public void HamlibModel_SmartSdrSlice_ExampleUsesRadioApiPort()
    {
        HamlibModel.ExampleAddressFor(23005).Should().Be("192.168.1.20:4992");
        HamlibModel.ExampleAddressFor(HamlibModel.Flex6xxxModel).Should().BeNull();
        HamlibModel.ExampleAddressFor(4).Should().Be("127.0.0.1:12345");
    }

    [Fact]
    public void Options_Flex6xxx_UsesServerAddressWithoutBaud()
    {
        string.Join(' ', new RigctldOptions("rigctld", HamlibModel.Flex6xxxModel, "127.0.0.1:5002", 115200).Arguments(4532))
            .Should().Be("-m 2036 -r 127.0.0.1:5002 -P RIG -T 127.0.0.1 -t 4532");
    }

    [Theory]
    [InlineData(HamlibModel.Flex6xxxModel, "COM5", true)]
    [InlineData(HamlibModel.Flex6xxxModel, "com12", true)]
    [InlineData(HamlibModel.Flex6xxxModel, "/dev/ttyUSB0", true)]
    [InlineData(23005, "COM5", true)]
    [InlineData(HamlibModel.Flex6xxxModel, "127.0.0.1:5002", false)]
    [InlineData(HamlibModel.Flex6xxxModel, null, false)]
    [InlineData(HamlibModel.KenwoodTs2000Model, "COM5", false)]
    [InlineData(3073, "COM5", false)]
    [InlineData(4, "127.0.0.1:12345", false)]
    public void SerialPortProblem_NetworkOnlyModelWithComPort_Explains(int number, string? port, bool problem)
    {
        var why = HamlibModel.SerialPortProblem(number, port);
        if (problem) why.Should().Contain(port!.Trim()).And.Contain("network");
        else why.Should().BeNull();
    }

    [Fact]
    public void SerialPortProblem_Flex6xxxComPort_PointsToTs2000()
    {
        HamlibModel.SerialPortProblem(HamlibModel.Flex6xxxModel, "COM5").Should().Contain("Kenwood TS-2000");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3073)]
    [InlineData(HamlibModel.KenwoodTs2000Model)]
    [InlineData(2048)]
    public void HamlibModel_SerialModel_IsNotNetwork(int number)
    {
        var model = new HamlibModel(number, "Icom", "IC-7300", "Stable");
        model.IsNetwork.Should().BeFalse();
        model.DefaultAddress.Should().BeNull();
    }

    [Fact]
    public async Task NetRigctl_ExistingDummyServer_ReadsRadioAndLeavesServerRunning()
    {
        var exe = HamlibModels.Find("rigctld", null);
        Assert.SkipWhen(exe is null, "rigctld is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var (started, port) = await StartDummyRigctld(exe!, ct);
        using var server = started;
        try
        {
            await using var direct = new RigctldClient("127.0.0.1", port);
            await direct.SetAsync("F 14074000", ct);
            await using (var proxy = await RigctldRig.StartAsync(
                new RigctldOptions(exe!, 2, $"127.0.0.1:{port}", null), NullProcessGuard.Instance, SystemClock.Instance, ct))
            {
                (await proxy.GetStateAsync(ct)).FrequencyHz.Should().Be(14_074_000);
            }
            server.HasExited.Should().BeFalse();
            (await direct.GetFrequencyAsync(ct)).Should().Be(14_074_000);
        }
        finally
        {
            if (!server.HasExited) server.Kill();
            await server.WaitForExitAsync(ct);
        }
    }

    [Fact]
    public void SerialPorts_WindowsDriverGarbage_ReturnsCleanDistinctComNames()
    {
        RigctldRig.CleanSerialPorts(["COM3\0垃圾", "com3", "COM12garbage", "not a port", "COM"], true)
            .Should().Equal("COM12", "COM3");
        RigctldRig.CleanSerialPorts(["/dev/ttyUSB0", "/dev/ttyUSB0", "/dev/ttyACM0"], false)
            .Should().Equal("/dev/ttyACM0", "/dev/ttyUSB0");
    }

    [Theory]
    [InlineData("COM3\0垃圾", true, "COM3")]
    [InlineData("COM7", true, "COM7")]
    [InlineData("127.0.0.1:12345", true, "127.0.0.1:12345")]
    [InlineData("/dev/ttyUSB0", false, "/dev/ttyUSB0")]
    [InlineData(null, true, null)]
    public void CleanSerialPort_SavedPort_KeepsOnlyThePortName(string? saved, bool windows, string? expected)
    {
        RigctldRig.CleanSerialPort(saved, windows).Should().Be(expected);
    }

    [Fact]
    public void Models_ParseRigctlList()
    {
        const string text = """
             Rig #  Mfg                    Model                   Version         Status      Macro
                 1  Hamlib                 Dummy                   20221128.0      Stable      RIG_MODEL_DUMMY
                 5  TRXManager             TRXManager 5.7.630+     20210613.0      Stable      RIG_MODEL_TRXMANAGER_RIG
              3073  Icom                   IC-7300                 20230109.17     Stable      RIG_MODEL_IC7300
             25003  Coding Technologies    Digital World Traveller 20200112.0      Alpha       RIG_MODEL_DWT
            """;
        var m = HamlibModels.Parse(text);
        m.Should().HaveCount(4);
        m[3].Should().Be(new HamlibModel(25003, "Coding Technologies", "Digital World Traveller", "Alpha"));
        m[2].Should().Be(new HamlibModel(3073, "Icom", "IC-7300", "Stable"));
        m[1].Model.Should().Be("TRXManager 5.7.630+");
    }

    [Fact]
    public async Task SimulatedRig_LogsPtt_AndFaultStillReleases()
    {
        var clock = new ManualClock(new DateTime(2026, 1, 4, 2, 54, 0, DateTimeKind.Utc));
        var rig = new SimulatedRig(clock);
        await rig.SetPttAsync(true, TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromSeconds(13));
        rig.FailNext = "cable unplugged";
        var faults = new List<RigFault>();
        rig.Faulted += (_, f) => faults.Add(f);
        await rig.Invoking(r => r.SetFrequencyAsync(7_074_000, default)).Should().ThrowAsync<RigException>();
        await rig.SetPttAsync(false, TestContext.Current.CancellationToken);
        rig.Ptt.Should().BeFalse();
        faults.Should().ContainSingle();
        rig.PttLog.Select(p => p.On).Should().Equal(true, false);
    }

    [Fact]
    public async Task ReadPtt_SimulatedRig_FollowsPtt()
    {
        var rig = new SimulatedRig(new ManualClock(new DateTime(2026, 1, 4, 2, 54, 0, DateTimeKind.Utc)));
        var ct = TestContext.Current.CancellationToken;
        (await rig.ReadPttAsync(ct)).Should().BeFalse();
        await rig.SetPttAsync(true, ct);
        (await rig.ReadPttAsync(ct)).Should().BeTrue();
    }

    [Fact]
    public async Task ReadPtt_AudioOnly_Unknown()
    {
        (await new VoxRig(14_074_000).ReadPttAsync(TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public async Task StartAsync_PortTakenBeforeRigctldOpensIt_StartsOnAnotherPort()
    {
        var exe = HamlibModels.Find("rigctld", null);
        Assert.SkipWhen(exe is null, "rigctld is not installed.");
        var ct = TestContext.Current.CancellationToken;
        // Another program (or another test's rigctld) holds the first port picked, as happens when it takes a port
        // between our check and rigctld opening it. rigctld exits at once, silently; the rig must try another port.
        var taken = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        taken.Start();
        try
        {
            var takenPort = ((System.Net.IPEndPoint)taken.LocalEndpoint).Port;
            var picks = 0;
            int Pick() => ++picks == 1 ? takenPort : RigctldRig.FreePort();
            await using var rig = await RigctldRig.StartAsync(new RigctldOptions(exe!, 1, "COM-TEST", 38400), NullProcessGuard.Instance,
                SystemClock.Instance, ct, Pick);
            picks.Should().Be(2);
            (await rig.GetFrequencyAsync(ct)).Should().BePositive();
        }
        finally
        {
            taken.Stop();
        }
    }

    [Fact]
    public async Task Scan_DummyRig_ReportsEachTryAndFindsTheRadio()
    {
        var exe = HamlibModels.Find("rigctld", null);
        Assert.SkipWhen(exe is null, "rigctld is not installed.");
        var tried = new List<(string Port, int Baud)>();
        var hit = await RigctldRig.ScanAsync(exe!, 1, ["COM-TEST"], [38400], NullProcessGuard.Instance, SystemClock.Instance,
            TestContext.Current.CancellationToken, new SyncProgress<(string, int)>(tried.Add));
        tried.Should().Equal(("COM-TEST", 38400));
        hit.Should().NotBeNull();
        hit!.Value.Port.Should().Be("COM-TEST");
    }

    [Fact]
    public async Task Scan_SeveralPorts_SearchesThemTogetherAndFindsTheRadio()
    {
        var exe = HamlibModels.Find("rigctld", null);
        Assert.SkipWhen(exe is null, "rigctld is not installed.");
        var hit = await RigctldRig.ScanAsync(exe!, 1, ["COM-A", "COM-B", "COM-C"], [115200, 38400], NullProcessGuard.Instance, SystemClock.Instance,
            TestContext.Current.CancellationToken);
        hit.Should().NotBeNull();
        hit!.Value.Port.Should().BeOneOf("COM-A", "COM-B", "COM-C");
        hit.Value.Baud.Should().Be(115200, "the dummy radio answers at the first rate tried");
    }

    [Fact]
    public async Task Start_CancelledWhileRigctldIsNotAnsweringYet_StopsIt()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in rigctld is a shell script.");
        // A rigctld that never opens its TCP port, as a slow one does for its first moments: Costas retries until the
        // scan that started it is cancelled, and must not leave it running.
        var dir = Directory.CreateTempSubdirectory("costas-rigctld-").FullName;
        try
        {
            var exe = Path.Combine(dir, "rigctld");
            ExecutableScript.Write(exe, "#!/bin/sh\nexec sleep 30\n");
            // Cancelled once rigctld has started (a fixed 500 ms could pass before a busy runner had even started it).
            using var cts = new CancellationTokenSource();
            var guard = new RecordingGuard(() => cts.CancelAfter(TimeSpan.FromMilliseconds(200)));

            var act = () => RigctldRig.StartAsync(new RigctldOptions(exe, 1, "/dev/ttyCostasNoSuchPort", 38400), guard, SystemClock.Instance, cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
            var pid = guard.Adopted.Should().ContainSingle().Subject;
            var stillRunning = () => System.Diagnostics.Process.GetProcessById(pid);
            stillRunning.Should().Throw<ArgumentException>("the rigctld it started was stopped");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class RecordingGuard(Action? adopted = null) : IProcessGuard
    {
        public List<int> Adopted { get; } = [];

        public void Adopt(System.Diagnostics.Process process)
        {
            Adopted.Add(process.Id);
            adopted?.Invoke();
        }
    }

    [Fact]
    public void Options_ExtraConfig_PassedAsDashC()
    {
        string.Join(' ', new RigctldOptions("rigctld", 3073, "COM4", 115200, Config: " civaddr=0x94 ").Arguments(4532))
            .Should().Be("-m 3073 -r COM4 -s 115200 -P RIG -C civaddr=0x94 -T 127.0.0.1 -t 4532");
        string.Join(' ', new RigctldOptions("rigctld", 3073, "COM4", 115200, "rts", "COM5").Arguments(4532))
            .Should().Be("-m 3073 -r COM4 -s 115200 -P RTS -p COM5 -T 127.0.0.1 -t 4532");
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    [Fact]
    public async Task SetPtt_RigctldLostThePort_RestartsItAndReleasesThroughTheNewOne()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in rigctld is a Python script run directly.");
        var dir = Directory.CreateTempSubdirectory("costas-lostport-").FullName;
        var log = Path.Combine(dir, "log");
        File.WriteAllText(log, string.Empty);
        var exe = Path.Combine(dir, "rigctld");
        ExecutableScript.Copy(Path.Combine(AppContext.BaseDirectory, "Emulators", "lost_port_rigctld.py"), exe);
        Environment.SetEnvironmentVariable("COSTAS_FAKE_LOG", log);
        try
        {
            var ct = TestContext.Current.CancellationToken;
            await using var rig = await RigctldRig.StartAsync(new RigctldOptions(exe, 1035, "/dev/ttyCostasFake", 38400), NullProcessGuard.Instance, SystemClock.Instance, ct);
            var faults = new List<string>();
            rig.Faulted += (_, f) => { lock (faults) faults.Add(f.Message); };

            // The first rigctld answers PTT with RPRT -1, as Hamlib does once it has lost the radio's port.
            var key = () => rig.SetPttAsync(true, ct);
            (await key.Should().ThrowAsync<RigException>()).Which.Message.Should().Contain("lost its connection");
            await rig.SetPttAsync(false, ct);

            var lines = File.ReadAllLines(log);
            lines.Count(l => l == "start").Should().BeGreaterThanOrEqualTo(2, "a refused PTT restarts rigctld");
            lines.SkipWhile(l => l != "start").Skip(1).SkipWhile(l => l != "start").Should().Contain("T 0", "the new rigctld unkeys the radio");
            lock (faults) faults.Should().Contain(f => f.Contains("lost its connection"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("COSTAS_FAKE_LOG", null);
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Rigctld_DummyRig_SetsAndReadsBackAndRecoversFromCrash()
    {
        var exe = HamlibModels.Find("rigctld", null);
        Assert.SkipWhen(exe is null, "rigctld is not installed.");
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigctldRig.StartAsync(new RigctldOptions(exe!, 1, null, null), NullProcessGuard.Instance, SystemClock.Instance, ct);

        await rig.SetFrequencyAsync(14_074_000, ct);
        await rig.SetModeAsync(RigMode.PktUsb, ct);
        await rig.SetPttAsync(true, ct);
        var s = await rig.GetStateAsync(ct);
        s.Should().Be(new RigState(14_074_000, "PKTUSB", true, false, s.PassbandHz));
        (await rig.ReadPttAsync(ct)).Should().BeTrue();
        await rig.SetPttAsync(false, ct);
        (await rig.GetStateAsync(ct)).Ptt.Should().BeFalse();
        (await rig.ReadPttAsync(ct)).Should().BeFalse();
        await rig.SetSplitAsync(true, 14_075_000, ct);
        (await rig.GetStateAsync(ct)).Split.Should().BeTrue();

        // The dummy rig reports ALC and SWR (as 0); reading them never faults.
        var meterFaults = new List<RigFault>();
        rig.Faulted += (_, f) => meterFaults.Add(f);
        var dummyMeters = await rig.ReadTxMetersAsync(ct);
        (dummyMeters.Alc, dummyMeters.Swr).Should().Be((0.0, 0.0));
        // The dummy rig's power setting starts at 0, which is no reading; still no fault.
        (await rig.ReadPowerWattsAsync(ct)).Should().BeNull();
        meterFaults.Should().BeEmpty();

        // Kill rigctld behind the client's back: the next command faults, then the supervisor restarts it.
        var faults = new List<RigFault>();
        rig.Faulted += (_, f) =>
        {
            lock (faults) faults.Add(f);
        };
        // The restart waits until the test has seen commands fail: on a slow runner its 1 s back-off could otherwise end
        // before the test looks, and the command meant to fail would succeed.
        var restartMayGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.RestartWaitForTests = async (delay, token) =>
        {
            await restartMayGo.Task.WaitAsync(token);
            await Task.Delay(delay, token);
        };
        // Only this rig's rigctld: other test classes run alongside this one with their own, and killing those failed
        // their commands with "rigctld closed the connection".
        // The test kills and waits through its own Process object: the rig disposes its object as soon as it sees the
        // exit and restarts, and waiting on that one failed with "No process is associated with this object".
        using (var own = System.Diagnostics.Process.GetProcessById(rig.ProcessIdForTests!.Value))
        {
            own.Kill();
            await own.WaitForExitAsync(ct);
        }
        // The exit is reported with no command pending, and commands fail (rather than quietly restarting) until it is back.
        var faultDeadline = DateTime.UtcNow.AddSeconds(15);
        int FaultCount()
        {
            lock (faults) return faults.Count;
        }
        while (FaultCount() == 0 && DateTime.UtcNow < faultDeadline) await Task.Delay(20, ct);
        FaultCount().Should().BePositive();
        await rig.Invoking(r => r.SetFrequencyAsync(7_074_000, ct)).Should().ThrowAsync<RigException>();
        restartMayGo.SetResult();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                await rig.SetFrequencyAsync(7_074_000, ct);
                break;
            }
            catch (RigException)
            {
                await Task.Delay(250, ct);
            }
        }
        (await rig.GetStateAsync(ct)).FrequencyHz.Should().Be(7_074_000);
        rig.Restarts.Should().BeGreaterThan(0);
    }

    // Hamlib's real FT-710 backend (model 1049) against a CAT emulator on a pseudo-terminal: checks the commands the
    // radio would receive. Linux only (needs python3 and rigctld); kept in this class so the crash test above, which
    // kills every rigctld, never runs at the same time.
    [Fact]
    public async Task Rigctld_Ft710Emulator_SendsDataUsbAndCatPttWithoutTouchingFilter()
    {
        var exe = HamlibModels.Find("rigctld", null);
        var python = HamlibModels.Find("python3", null);
        Assert.SkipWhen(exe is null || python is null || !OperatingSystem.IsLinux(), "Needs Linux with rigctld and python3.");
        var ct = TestContext.Current.CancellationToken;
        var log = Path.Combine(Path.GetTempPath(), $"ft710-{Guid.NewGuid():N}.log");
        using var emu = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(python!,
            [Path.Combine(AppContext.BaseDirectory, "Emulators", "ft710.py"), log]) { RedirectStandardOutput = true })!;
        try
        {
            var pty = (await emu.StandardOutput.ReadLineAsync(ct))!.Trim();
            await using (var rig = await RigctldRig.StartAsync(new RigctldOptions(exe!, 1049, pty, 38400), NullProcessGuard.Instance, SystemClock.Instance, ct))
            {
                await rig.SetFrequencyAsync(14_074_000, ct);
                await rig.SetModeAsync(RigMode.PktUsb, ct);
                await rig.SetPttAsync(true, ct);
                (await rig.GetStateAsync(ct)).Should().Match<RigState>(s => s.FrequencyHz == 14_074_000 && s.Mode == "PKTUSB" && s.Ptt);
                var meters = await rig.ReadTxMetersAsync(ct);
                meters.Alc.Should().BeInRange(0.01, 1.0, "the emulator's ALC meter reads 32 of 255");
                meters.Swr.Should().BeGreaterThan(1.0, "the emulator's SWR meter reads 32 of 255");
                // Hamlib releases without RFPOWER_METER_WATTS report no power; 4.6's FT-710 table reads raw 94 as 25 W.
                if (meters.Watts is { } watts) watts.Should().BeApproximately(25, 1);
                await rig.SetPttAsync(false, ct);
                (await rig.GetStateAsync(ct)).Ptt.Should().BeFalse();
            }
            var sent = File.ReadAllLines(log);
            sent.Should().Contain("FA014074000;", "VFO A set to the dial frequency");
            sent.Should().Contain("MD0C;", "DATA-U is the FT-710's data mode");
            sent.Should().ContainInOrder("TX1;", "RM4;", "RM6;", "TX0;");
            sent.Should().NotContain(l => l.StartsWith("SH0", StringComparison.Ordinal) && l.Length > 4, "the operator's receive filter is left alone");
        }
        finally
        {
            emu.Kill();
            File.Delete(log);
        }
    }

    // Issue #138: SmartSDR CAT COM ports with Hamlib's FlexRadio 6xxx driver never answered. That driver is network
    // only, so rigctld looks for a host named after the COM port and nothing reaches the serial port at all.
    [Fact]
    public async Task StartAsync_Flex6xxxOnSmartSdrCatComPort_NothingReachesThePort()
    {
        var exe = HamlibModels.Find("rigctld", null);
        var python = HamlibModels.Find("python3", null);
        Assert.SkipWhen(exe is null || python is null || !OperatingSystem.IsLinux(), "Needs Linux with rigctld and python3.");
        var ct = TestContext.Current.CancellationToken;
        var log = Path.Combine(Path.GetTempPath(), $"smartsdr-{Guid.NewGuid():N}.log");
        using var emu = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(python!,
            [Path.Combine(AppContext.BaseDirectory, "Emulators", "smartsdr_cat.py"), log]) { RedirectStandardOutput = true })!;
        try
        {
            var pty = (await emu.StandardOutput.ReadLineAsync(ct))!.Trim();
            HamlibModel.SerialPortProblem(HamlibModel.Flex6xxxModel, pty).Should().Contain("Kenwood TS-2000");
            var start = async () =>
            {
                await using var rig = await RigctldRig.StartAsync(new RigctldOptions(exe!, HamlibModel.Flex6xxxModel, pty, 115200),
                    NullProcessGuard.Instance, SystemClock.Instance, ct);
            };
            await start.Should().ThrowAsync<RigException>();
            File.ReadAllLines(log).Should().BeEmpty("Hamlib's FlexRadio 6xxx driver never opens a serial port");
        }
        finally
        {
            emu.Kill();
            File.Delete(log);
        }
    }

    // The setting Setup now points SmartSDR CAT COM port owners to: Kenwood TS-2000 on the CAT port reads the slice and
    // keys and unkeys it.
    [Fact]
    public async Task Ts2000_SmartSdrCatComPort_ReadsAndKeys()
    {
        var exe = HamlibModels.Find("rigctld", null);
        var python = HamlibModels.Find("python3", null);
        Assert.SkipWhen(exe is null || python is null || !OperatingSystem.IsLinux(), "Needs Linux with rigctld and python3.");
        var ct = TestContext.Current.CancellationToken;
        var log = Path.Combine(Path.GetTempPath(), $"smartsdr-{Guid.NewGuid():N}.log");
        using var emu = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(python!,
            [Path.Combine(AppContext.BaseDirectory, "Emulators", "smartsdr_cat.py"), log]) { RedirectStandardOutput = true })!;
        try
        {
            var pty = (await emu.StandardOutput.ReadLineAsync(ct))!.Trim();
            HamlibModel.SerialPortProblem(HamlibModel.KenwoodTs2000Model, pty).Should().BeNull();
            await using (var rig = await RigctldRig.StartAsync(new RigctldOptions(exe!, HamlibModel.KenwoodTs2000Model, pty, 115200),
                             NullProcessGuard.Instance, SystemClock.Instance, ct))
            {
                (await rig.GetStateAsync(ct)).Should().Match<RigState>(s => s.FrequencyHz == 14_074_000 && s.Mode == "USB" && !s.Ptt);
                await rig.SetPttAsync(true, ct);
                (await rig.GetStateAsync(ct)).Ptt.Should().BeTrue();
                await rig.SetPttAsync(false, ct);
                (await rig.GetStateAsync(ct)).Ptt.Should().BeFalse();
            }
            File.ReadAllLines(log).Should().Contain("ID;").And.Contain("RX;");
        }
        finally
        {
            emu.Kill();
            File.Delete(log);
        }
    }

    // The operator's top power stands in for Hamlib's power2mW table: the RFPOWER share is read and set against it.
    [Fact]
    public async Task SetPowerWatts_TopPowerOverride_ScalesAgainstIt()
    {
        var exe = HamlibModels.Find("rigctld", null);
        Assert.SkipWhen(exe is null, "rigctld is not installed.");
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigctldRig.StartAsync(new RigctldOptions(exe!, 1, null, null), NullProcessGuard.Instance, SystemClock.Instance, ct);
        await rig.SetFrequencyAsync(14_074_000, ct);
        await rig.SetModeAsync(RigMode.PktUsb, ct);
        rig.MaxPowerOverride = () => 200;

        var set = await rig.SetPowerWattsAsync(50, ct);
        (set!.Watts, set.MaxWatts).Should().Be((50, 200));
        // The floor is the driver's: Hamlib 4.6.5's dummy lists RFPOWER from 0.05 (10 W of 200); 4.5.5's (Ubuntu, CI) from 0 (1 W).
        set.MinWatts.Should().BeOneOf(10, 1);
        (await rig.ReadPowerLevelAsync(ct)).Should().BeApproximately(0.25, 0.01);
        (await rig.ReadPowerWattsAsync(ct)).Should().Be(50);

        rig.MaxPowerOverride = () => null;
        (await rig.ReadPowerAsync(ct))!.MaxWatts.Should().NotBe(200, "without the figure Hamlib's table is used again");
    }

    // The power setting through Hamlib's FT-710 backend: PC reads and sets it in watts (5 to 100), and power2mW of 1.0
    // gives the 100 W maximum that the RFPOWER fraction is scaled against. Hamlib before 4.6 scales PC by 255 (25 W
    // would go out as PC064), so with that rigctld (Ubuntu's 4.5.5) power control must stay off and send nothing.
    [Fact]
    public async Task SetPowerWatts_Ft710Emulator_SendsPcAndReadsBack()
    {
        var exe = HamlibModels.Find("rigctld", null);
        var python = HamlibModels.Find("python3", null);
        Assert.SkipWhen(exe is null || python is null || !OperatingSystem.IsLinux(), "Needs Linux with rigctld and python3.");
        var ct = TestContext.Current.CancellationToken;
        var trusted = RigctldRig.PowerScaleTrusted(RigctldRig.Ft710Model, HamlibVersion.Of(exe!));
        var log = Path.Combine(Path.GetTempPath(), $"ft710-{Guid.NewGuid():N}.log");
        using var emu = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(python!,
            [Path.Combine(AppContext.BaseDirectory, "Emulators", "ft710.py"), log]) { RedirectStandardOutput = true })!;
        try
        {
            var pty = (await emu.StandardOutput.ReadLineAsync(ct))!.Trim();
            await using (var rig = await RigctldRig.StartAsync(new RigctldOptions(exe!, 1049, pty, 38400), NullProcessGuard.Instance, SystemClock.Instance, ct))
            {
                var faults = new List<RigFault>();
                rig.Faulted += (_, f) => faults.Add(f);
                await rig.SetFrequencyAsync(14_074_000, ct);
                await rig.SetModeAsync(RigMode.PktUsb, ct);
                if (trusted)
                {
                    (await rig.ReadPowerAsync(ct)).Should().Be(new RigPower(50, 100, 5), "the emulator starts at PC050; Hamlib's FT-710 RFPOWER starts at 0.05");
                    (await rig.SetPowerWattsAsync(25, ct)).Should().Be(new RigPower(25, 100, 5));
                    (await rig.ReadPowerWattsAsync(ct)).Should().Be(25);
                }
                else
                {
                    (await rig.ReadPowerAsync(ct)).Should().BeNull();
                    (await rig.SetPowerWattsAsync(25, ct)).Should().BeNull();
                }
                (await rig.GetStateAsync(ct)).Ptt.Should().BeFalse();
                faults.Should().BeEmpty();
            }
            var sent = File.ReadAllLines(log);
            if (trusted) sent.Should().Contain("PC025;");
            else sent.Should().NotContain(l => l.StartsWith("PC", StringComparison.Ordinal) && l.Length > 3, "a wrongly scaled power is never sent");
            sent.Should().NotContain("TX1;", "changing the power never keys the radio");
        }
        finally
        {
            emu.Kill();
            File.Delete(log);
        }
    }

    // A rigctld that knows the Yaesu FTX-1 (Hamlib 4.7 or newer): COSTAS_TEST_HAMLIB47_DIR when set (Linux CI builds
    // Hamlib 4.7.2 there, as Ubuntu ships 4.5.5), else the one on the PATH. Null when neither is new enough.
    private static string? Hamlib47Rigctld()
    {
        var exe = HamlibModels.Find("rigctld", Environment.GetEnvironmentVariable("COSTAS_TEST_HAMLIB47_DIR"));
        return exe is not null && HamlibVersion.Of(exe) >= new Version(4, 7) ? exe : null;
    }

    private static async Task WithFtxOneEmulator(string head, Func<string, string, string, Task> test)
    {
        var exe = Hamlib47Rigctld();
        var python = HamlibModels.Find("python3", null);
        // Linux CI builds Hamlib 4.7.2 and sets COSTAS_REQUIRE_HAMLIB47, so there these tests fail rather than skip.
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("COSTAS_REQUIRE_HAMLIB47") == "1")
            (exe, python).Should().Match<(string?, string?)>(t => t.Item1 != null && t.Item2 != null, "CI provides Hamlib 4.7 and python3");
        Assert.SkipWhen(exe is null || python is null || !OperatingSystem.IsLinux(), "Needs Linux with python3 and Hamlib 4.7 or newer.");
        var ct = TestContext.Current.CancellationToken;
        var log = Path.Combine(Path.GetTempPath(), $"ftx1-{Guid.NewGuid():N}.log");
        using var emu = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(python!,
            [Path.Combine(AppContext.BaseDirectory, "Emulators", "ftx1.py"), log, head]) { RedirectStandardOutput = true })!;
        try
        {
            var pty = (await emu.StandardOutput.ReadLineAsync(ct))!.Trim();
            await test(exe!, pty, log);
        }
        finally
        {
            emu.Kill();
            File.Delete(log);
        }
    }

    // What Costas sends after rigctld has opened the radio: Hamlib's FTX-1 driver itself sets PC1008 then puts the old
    // power back while it opens the radio, to tell a battery field head (6 W) from a 12 V one (10 W).
    private static string[] SentSince(string log, int from) => File.ReadAllLines(log)[from..];

    // Issue #252: Hamlib's FTX-1 backend (model 1051) against an emulator of Yaesu's CAT manual: the dial, DATA-U, CAT
    // PTT and the meters work as for the FT-710.
    [Fact]
    public Task Rigctld_FtxOneEmulator_SendsDataUsbAndCatPtt() => WithFtxOneEmulator("field", async (exe, pty, log) =>
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var rig = await RigctldRig.StartAsync(new RigctldOptions(exe, RadioIds.FtxOneModel, pty, 38400), NullProcessGuard.Instance, SystemClock.Instance, ct))
        {
            var faults = new List<RigFault>();
            rig.Faulted += (_, f) => faults.Add(f);
            var opened = File.ReadAllLines(log).Length;
            await rig.SetFrequencyAsync(7_074_000, ct);
            await rig.SetModeAsync(RigMode.PktUsb, ct);
            await rig.SetPttAsync(true, ct);
            (await rig.GetStateAsync(ct)).Should().Match<RigState>(s => s.FrequencyHz == 7_074_000 && s.Mode == "PKTUSB" && s.Ptt);
            (await rig.ReadPttAsync(ct)).Should().BeTrue();
            var meters = await rig.ReadTxMetersAsync(ct);
            meters.Alc.Should().BeInRange(0.01, 1.0, "the emulator's ALC meter reads 30 of 255");
            meters.Swr.Should().BeGreaterThanOrEqualTo(1.0);
            await rig.SetPttAsync(false, ct);
            (await rig.GetStateAsync(ct)).Ptt.Should().BeFalse();
            faults.Should().BeEmpty();

            var sent = SentSince(log, opened);
            sent.Should().Contain("FA007074000;", "VFO A set to the dial frequency");
            sent.Should().Contain("MD0C;", "C is DATA-U in the FTX-1's MD command");
            sent.Should().ContainInOrder("TX1;", "RM4;", "RM6;", "TX0;");
            sent.Should().NotContain("TX2;");
        }
        File.ReadAllLines(log).Should().Contain("ID;", "Hamlib checks the radio's ID on open");
    });

    // Hamlib 4.7.2's FTX-1 power2mW and PO meter tables are 100 W ones, but RFPOWER is a share of the field head's own
    // 6 or 10 W: 5 W asked would set 0.5 W and 10 W out would read 100 W. Without the Optima amplifier, power in watts
    // is therefore neither shown nor set, and nothing is sent, unless the operator gives the radio's top power.
    [Fact]
    public Task SetPowerWatts_FtxOneFieldHead_OffUnlessTopPowerGiven() => WithFtxOneEmulator("field", async (exe, pty, log) =>
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigctldRig.StartAsync(new RigctldOptions(exe, RadioIds.FtxOneModel, pty, 38400), NullProcessGuard.Instance, SystemClock.Instance, ct);
        await rig.SetModeAsync(RigMode.PktUsb, ct);
        var opened = File.ReadAllLines(log).Length;

        (await rig.ReadPowerAsync(ct)).Should().BeNull();
        (await rig.ReadPowerWattsAsync(ct)).Should().BeNull();
        (await rig.SetPowerWattsAsync(5, ct)).Should().BeNull();
        await rig.SetPttAsync(true, ct);
        (await rig.ReadTxMetersAsync(ct)).Watts.Should().BeNull("the PO table is a 100 W one");
        await rig.SetPttAsync(false, ct);
        var sent = SentSince(log, opened);
        sent.Should().NotContain(l => l.StartsWith("PC", StringComparison.Ordinal) && l.Length > 3, "a wrongly scaled power is never sent");

        rig.MaxPowerOverride = () => 10;
        (await rig.ReadPowerAsync(ct)).Should().Be(new RigPower(5, 10, 1), "the field head starts at PC1005");
        (await rig.SetPowerWattsAsync(8, ct)).Should().Be(new RigPower(8, 10, 1));
        (await rig.ReadPowerWattsAsync(ct)).Should().Be(8);
        SentSince(log, opened).Should().Contain("PC1008;");
    });

    // With the Optima/SPA-1 amplifier (5 to 100 W) Hamlib's 100 W tables fit, so power works as on the FT-710.
    [Fact]
    public Task SetPowerWatts_FtxOneOptima_SendsPcAndReadsBack() => WithFtxOneEmulator("optima", async (exe, pty, log) =>
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigctldRig.StartAsync(new RigctldOptions(exe, RadioIds.FtxOneModel, pty, 38400), NullProcessGuard.Instance, SystemClock.Instance, ct);
        await rig.SetModeAsync(RigMode.PktUsb, ct);
        var opened = File.ReadAllLines(log).Length;

        (await rig.ReadPowerAsync(ct)).Should().Be(new RigPower(50, 100, 5), "the emulator starts at PC2050");
        (await rig.SetPowerWattsAsync(25, ct)).Should().Be(new RigPower(25, 100, 5));
        (await rig.ReadPowerWattsAsync(ct)).Should().Be(25);
        await rig.SetPttAsync(true, ct);
        (await rig.ReadTxMetersAsync(ct)).Watts.Should().BeGreaterThan(0, "the emulator's PO meter reads 100 of 255 while transmitting");
        await rig.SetPttAsync(false, ct);
        var sent = SentSince(log, opened);
        sent.Should().Contain("PC2025;");
        sent.Should().ContainInOrder("PC2025;", "TX1;", "TX0;");
    });

    [Fact]
    public void ForPicker_RigctlList_SortedAndTestRadiosOnlyInDeveloperMode()
    {
        var all = HamlibModels.Parse("""
             Rig #  Mfg                    Model                   Version         Status      Macro
                 1  Hamlib                 Dummy                   20221128.0      Stable      RIG_MODEL_DUMMY
                 2  Hamlib                 NET rigctl              20221111.0      Stable      RIG_MODEL_NETRIGCTL
                 6  Hamlib                 Dummy No VFO            20221128.0      Stable      RIG_MODEL_DUMMY_NOVFO
              3073  Icom                   IC-7300                 20230109.6      Stable      RIG_MODEL_IC7300
              1049  Yaesu                  FT-710                  20230328.3      Stable      RIG_MODEL_FT710
              1035  Yaesu                  FT-991                  20230328.15     Stable      RIG_MODEL_FT991
            """);
        HamlibModels.ForPicker(all, false).Select(m => m.Display).Should().Equal("DXLab Commander (DX Lab Suite)", "Hamlib NET rigctl", "Icom IC-7300", "Yaesu FT-710", "Yaesu FT-991");
        HamlibModels.ForPicker(all, true).Select(m => m.Number).Should().Contain([1, 6]);
        all.Single(m => m.Number == 1049).Display.Should().Be("Yaesu FT-710");
    }
}
