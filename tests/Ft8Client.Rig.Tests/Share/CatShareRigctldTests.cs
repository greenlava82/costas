// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Net;
using System.Net.Sockets;
using System.Text;
using Ft8Client.Core.Processes;
using Ft8Client.Core.Time;
using Ft8Client.Rig.Share;
using Ft8Client.Tests.Shared;

namespace Ft8Client.Rig.Tests.Share;

/// <summary>The shared CAT port in front of a real <see cref="RigctldRig"/> (with the stand-in rigctld script).</summary>
public sealed class CatShareRigctldTests
{
    [Fact]
    public async Task SharedPort_OverRunningRig_ReadsPassAndPttNeverReachesRigctld()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in rigctld is a Python script run directly.");
        var dir = Directory.CreateTempSubdirectory("costas-share-").FullName;
        try
        {
            var log = Path.Combine(dir, "log");
            File.WriteAllText(log, string.Empty);
            var exe = Path.Combine(dir, "rigctld");
            ExecutableScript.Copy(Path.Combine(AppContext.BaseDirectory, "Emulators", "flaky_rigctld.py"), exe);
            var ct = TestContext.Current.CancellationToken;
            var rig = await RigctldRig.StartAsync(new RigctldOptions(exe, 3073, "/dev/ttyCostasFake", 19200, Config: $"log={log}"),
                NullProcessGuard.Instance, SystemClock.Instance, ct);
            rig.ListenPort.Should().NotBeNull();
            await using (var server = new CatShareServer(() => rig.ListenPort, () => rig.Trace))
            {
                server.Start(false, 0);
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, server.Port, ct);
                var stream = tcp.GetStream();
                var reader = new CatLineReader(stream, 4096);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(10));

                await stream.WriteAsync(Encoding.ASCII.GetBytes("+f\nT 1\n+f\n"), ct);

                (await reader.ReadLineAsync(deadline.Token)).Should().Be("\\get_freq");
                (await reader.ReadLineAsync(deadline.Token)).Should().Be("RPRT 0");
                (await reader.ReadLineAsync(deadline.Token)).Should().Be(CatShareRequest.Rejected);
                (await reader.ReadLineAsync(deadline.Token)).Should().Be("\\get_freq");
                (await reader.ReadLineAsync(deadline.Token)).Should().Be("RPRT 0");
            }
            await rig.DisposeAsync();

            rig.ListenPort.Should().BeNull("a closed radio has nothing to share");
            var sent = File.ReadAllLines(log);
            sent.Should().Contain("\\get_freq");
            sent.Should().NotContain(l => l.StartsWith("T 1", StringComparison.Ordinal) || l.Contains("set_ptt 1", StringComparison.Ordinal),
                "the other program's PTT never reached rigctld");
            rig.Trace.Snapshot().Should().Contain(e => e.Channel == "shared" && e.Sent == "T 1");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }
}
