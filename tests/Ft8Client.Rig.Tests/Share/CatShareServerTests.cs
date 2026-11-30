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
using Ft8Client.Rig.Share;

namespace Ft8Client.Rig.Tests.Share;

/// <summary>The shared CAT port end to end: a program on one side, a stand-in for Costas's rigctld on the other.</summary>
public sealed class CatShareServerTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    // A program on the shared port: sends lines and reads answers, each read with a deadline.
    private sealed class Program : IDisposable
    {
        private readonly TcpClient _tcp = new();
        private CatLineReader _reader = null!;
        private NetworkStream _stream = null!;

        public static async Task<Program> ConnectAsync(int port)
        {
            var p = new Program();
            await p._tcp.ConnectAsync(IPAddress.Loopback, port);
            p._stream = p._tcp.GetStream();
            p._reader = new CatLineReader(p._stream, 64 * 1024);
            return p;
        }

        public async Task SendAsync(string line) => await _stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\n"));

        public async Task<string?> ReadAsync()
        {
            using var cts = new CancellationTokenSource(Deadline);
            return await _reader.ReadLineAsync(cts.Token);
        }

        // Null when the connection ended: closed, or (as Windows reports a connection the server shut at once) reset.
        public async Task<string?> ReadOrEndAsync()
        {
            try
            {
                return await ReadAsync();
            }
            catch (IOException)
            {
                return null;
            }
        }

        public async Task<List<string>> AskAsync(string line, int answerLines)
        {
            await SendAsync(line);
            var lines = new List<string>();
            for (var i = 0; i < answerLines; i++) lines.Add(await ReadAsync() ?? "<closed>");
            return lines;
        }

        public void Dispose() => _tcp.Dispose();
    }

    private static CatShareServer Start(FakeShareRigctld? rigctld, CatTrace? trace = null, TimeSpan? timeout = null)
    {
        var server = new CatShareServer(() => rigctld?.Port, () => trace, timeout);
        server.Start(lan: false, port: 0);
        return server;
    }

    [Fact]
    public async Task Read_DefaultFormat_RelayedWithItsValueLines()
    {
        await using var rigctld = new FakeShareRigctld();
        await using var server = Start(rigctld);
        using var p = await Program.ConnectAsync(server.Port);

        (await p.AskAsync("f", 1)).Should().Equal("14074000");
        (await p.AskAsync("m", 2)).Should().Equal("PKTUSB", "3000");
        (await p.AskAsync("l STRENGTH", 1)).Should().Equal("-54");
        rigctld.Received.Should().Equal("\\get_freq", "\\get_mode", "\\get_level STRENGTH");
    }

    [Fact]
    public async Task Read_ExtendedFormat_RelayedUpToRprt()
    {
        await using var rigctld = new FakeShareRigctld();
        await using var server = Start(rigctld);
        using var p = await Program.ConnectAsync(server.Port);

        (await p.AskAsync("+f", 3)).Should().Equal("get_freq:", "Frequency: 14074000", "RPRT 0");
        (await p.AskAsync("|m", 1)).Should().Equal("get_mode:|Mode: PKTUSB|Passband: 3000|RPRT 0");
        (await p.AskAsync("t", 1)).Should().Equal(new[] { "0" }, "the next answer is in step");
    }

    [Fact]
    public async Task Read_RigctldError_RelayedAndNextAnswerInStep()
    {
        await using var rigctld = new FakeShareRigctld();
        await using var server = Start(rigctld);
        using var p = await Program.ConnectAsync(server.Port);

        (await p.AskAsync("l BOGUS", 1)).Should().Equal("RPRT -1");
        (await p.AskAsync("f", 1)).Should().Equal("14074000");
    }

    [Fact]
    public async Task DumpState_RelayedUpToDone()
    {
        await using var rigctld = new FakeShareRigctld();
        await using var server = Start(rigctld);
        using var p = await Program.ConnectAsync(server.Port);

        (await p.AskAsync("\\chk_vfo", 1)).Should().Equal("0");
        (await p.AskAsync("\\dump_state", 5)).Should().Equal("1", "1049", "1", "0x0", "done");
        (await p.AskAsync("f", 1)).Should().Equal("14074000");
        rigctld.Received.Should().NotContain(l => l.Contains("chk_vfo"), "chk_vfo is answered by the shared port");
    }

    [Theory]
    [InlineData("T 1")]
    [InlineData("\\set_ptt 1")]
    [InlineData("+T 1")]
    [InlineData("F 7074000")]
    [InlineData("\\set_vfo_opt 1")]
    [InlineData("w FE FE 94 E0 1C 00 01 FD")]
    public async Task Change_Refused_NothingReachesRigctld(string line)
    {
        await using var rigctld = new FakeShareRigctld();
        var trace = new CatTrace();
        await using var server = Start(rigctld, trace);
        using var p = await Program.ConnectAsync(server.Port);

        var answer = (await p.AskAsync(line, 1)).Single();

        answer.Should().BeOneOf(CatShareRequest.Rejected, CatShareRequest.NotAvailable);
        (await p.AskAsync("f", 1)).Should().Equal(new[] { "14074000" }, "the connection stays open for reads");
        rigctld.Received.Should().Equal(["\\get_freq"], "only the read reached rigctld");
        trace.Snapshot().Should().Contain(e => e.Channel == "shared" && e.Sent == line);
    }

    [Fact]
    public async Task TwoCommandsOnOneLine_BothAnsweredInOrder()
    {
        await using var rigctld = new FakeShareRigctld();
        await using var server = Start(rigctld);
        using var p = await Program.ConnectAsync(server.Port);

        (await p.AskAsync("f m", 3)).Should().Equal("14074000", "PKTUSB", "3000");
    }

    [Fact]
    public async Task Quit_ClosesTheConnection()
    {
        await using var rigctld = new FakeShareRigctld();
        await using var server = Start(rigctld);
        using var p = await Program.ConnectAsync(server.Port);

        await p.SendAsync("q");

        (await p.ReadOrEndAsync()).Should().BeNull();
    }

    [Fact]
    public async Task OverlongLine_ClosesTheConnection()
    {
        await using var rigctld = new FakeShareRigctld();
        await using var server = Start(rigctld);
        using var p = await Program.ConnectAsync(server.Port);

        await p.SendAsync(new string('f', CatShareServer.MaxLineLength + 10));

        (await p.ReadOrEndAsync()).Should().BeNull();
        rigctld.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task NoRigctld_ReadAnswersIoError()
    {
        await using var server = Start(null);
        using var p = await Program.ConnectAsync(server.Port);

        (await p.AskAsync("f", 1)).Should().Equal("RPRT -6");
        (await p.AskAsync("\\chk_vfo", 1)).Should().Equal(new[] { "0" }, "the connection stays open");
    }

    [Fact]
    public async Task SilentRigctld_ReadAnswersTimeoutThenRecoversOnANewConnection()
    {
        await using var rigctld = new FakeShareRigctld { Silent = true };
        await using var server = Start(rigctld, timeout: TimeSpan.FromMilliseconds(300));
        using var p = await Program.ConnectAsync(server.Port);

        (await p.AskAsync("f", 1)).Should().Equal("RPRT -5");
        rigctld.Silent = false;
        (await p.AskAsync("f", 1)).Should().Equal("14074000");
        rigctld.Accepted.Should().Be(2, "a half-answered connection is never reused");
    }

    [Fact]
    public async Task RigctldDropsFreshConnection_ReconnectsAndAnswers()
    {
        await using var rigctld = new FakeShareRigctld();
        rigctld.DropFreshConnections(2);
        await using var server = Start(rigctld);
        using var p = await Program.ConnectAsync(server.Port);

        (await p.AskAsync("f", 1)).Should().Equal("14074000");
        rigctld.Accepted.Should().Be(3);
    }

    [Fact]
    public async Task RigctldKeepsClosing_GivesUpWithIoError()
    {
        await using var rigctld = new FakeShareRigctld { CloseOnDumpState = true };
        await using var server = Start(rigctld);
        using var p = await Program.ConnectAsync(server.Port);

        (await p.AskAsync("\\dump_state", 1)).Should().Equal("RPRT -6");
        (await p.AskAsync("f", 1)).Should().Equal("14074000");
    }

    [Fact]
    public async Task RigctldRestarted_NextReadReachesTheNewOne()
    {
        await using var first = new FakeShareRigctld();
        await using var second = new FakeShareRigctld();
        var current = first;
        await using var server = new CatShareServer(() => current.Port);
        server.Start(false, 0);
        using var p = await Program.ConnectAsync(server.Port);
        (await p.AskAsync("f", 1)).Should().Equal("14074000");

        current = second;
        first.CloseAll();
        (await p.AskAsync("f", 1)).Should().Equal(new[] { "14074000" }, "the dead connection is replaced and the read sent again");

        second.Received.Should().Contain("\\get_freq");
    }

    [Fact]
    public async Task ManyPrograms_EachAnsweredOnItsOwn()
    {
        await using var rigctld = new FakeShareRigctld();
        await using var server = Start(rigctld);
        using var a = await Program.ConnectAsync(server.Port);
        using var b = await Program.ConnectAsync(server.Port);

        var fa = a.AskAsync("m", 2);
        var fb = b.AskAsync("f", 1);

        (await fa).Should().Equal("PKTUSB", "3000");
        (await fb).Should().Equal("14074000");
    }

    [Fact]
    public async Task TooManyPrograms_ExtraConnectionClosed()
    {
        await using var rigctld = new FakeShareRigctld();
        await using var server = Start(rigctld);
        var programs = new List<Program>();
        try
        {
            for (var i = 0; i < CatShareServer.MaxClients; i++)
            {
                var p = await Program.ConnectAsync(server.Port);
                programs.Add(p);
                (await p.AskAsync("t", 1)).Should().Equal("0");
            }
            server.Clients.Should().Be(CatShareServer.MaxClients);

            using var extra = await Program.ConnectAsync(server.Port);
            try { await extra.SendAsync("f"); } catch (IOException) { }

            (await extra.ReadOrEndAsync()).Should().BeNull();
        }
        finally
        {
            foreach (var p in programs) p.Dispose();
        }
    }

    [Fact]
    public async Task ProgramLeaves_ClientCountFallsAndEventRaised()
    {
        await using var rigctld = new FakeShareRigctld();
        await using var server = Start(rigctld);
        var changed = new SemaphoreSlim(0);
        server.ClientsChanged += (_, _) => changed.Release();
        var p = await Program.ConnectAsync(server.Port);
        (await p.AskAsync("t", 1)).Should().Equal("0");
        server.Clients.Should().Be(1);

        p.Dispose();

        using var cts = new CancellationTokenSource(Deadline);
        while (server.Clients != 0) await changed.WaitAsync(cts.Token);
        server.Clients.Should().Be(0);
    }

    [Fact]
    public async Task Start_PortInUse_Throws()
    {
        await using var rigctld = new FakeShareRigctld();
        await using var server = new CatShareServer(() => null);

        var act = () => server.Start(false, rigctld.Port);

        act.Should().Throw<SocketException>();
    }

    [Fact]
    public async Task Start_Twice_Throws()
    {
        await using var server = Start(null);

        var act = () => server.Start(false, 0);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task Dispose_WithProgramsConnected_ClosesThemAndFreesThePort()
    {
        await using var rigctld = new FakeShareRigctld();
        var server = Start(rigctld);
        var port = server.Port;
        using var p = await Program.ConnectAsync(server.Port);
        (await p.AskAsync("t", 1)).Should().Equal("0");

        await server.DisposeAsync();

        (await p.ReadOrEndAsync()).Should().BeNull();
        await using var again = new CatShareServer(() => null);
        again.Start(false, port);
        again.Port.Should().Be(port);
    }

    [Fact]
    public async Task Start_Lan_AcceptsOnLoopbackToo()
    {
        await using var rigctld = new FakeShareRigctld();
        await using var server = new CatShareServer(() => rigctld.Port);
        server.Start(lan: true, port: 0);
        using var p = await Program.ConnectAsync(server.Port);

        (await p.AskAsync("f", 1)).Should().Equal("14074000");
    }
}
