// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Net;
using System.Net.Sockets;
using Ft8Client.Rig;

namespace Ft8Client.Rig.Tests;

/// <summary>How the rigctld client ends a command when it is closed or cancelled at an awkward moment.</summary>
public class RigctldClientTests
{
    // A rigctld that reads commands and never answers; Received completes when the first command arrives.
    private sealed class SilentServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _serve;
        private Socket? _client;

        public SilentServer()
        {
            _listener.Start();
            _serve = ServeAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public TaskCompletionSource Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Closes the connection with a reset, so the client's read fails with a connection error.
        public void Reset()
        {
            _client!.LingerState = new LingerOption(true, 0);
            _client.Close();
        }

        private async Task ServeAsync()
        {
            try
            {
                _client = await _listener.AcceptSocketAsync(_cts.Token);
                var buffer = new byte[256];
                if (await _client.ReceiveAsync(buffer, _cts.Token) > 0) Received.TrySetResult();
                await Task.Delay(Timeout.Infinite, _cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            await _serve;
            _listener.Stop();
            _client?.Dispose();
            _cts.Dispose();
        }
    }

    [Fact]
    public async Task DisposeAsync_CommandWaitingForReply_CommandFailsAsRigException()
    {
        // rigctld is restarted while a command waits on the old connection: the rig disposes that client. The command
        // used to fail with ObjectDisposedException from the client's lock (Linux CI), which nothing above expects.
        await using var server = new SilentServer();
        var client = new RigctldClient("127.0.0.1", server.Port, TimeSpan.FromMinutes(5));
        var command = client.SendAsync("f", CancellationToken.None);
        await server.Received.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        await command.Awaiting(c => c).Should().ThrowAsync<RigException>().WithMessage("*closed*");
        await client.Awaiting(c => c.SendAsync("f", CancellationToken.None)).Should().ThrowAsync<RigException>();
    }

    [Fact]
    public async Task SendAsync_ConnectionFailsAfterCallerCancelled_ThrowsCancellation()
    {
        // A start-up that is cancelled while rigctld refuses or drops the connection must see the cancellation (it then
        // stops the rigctld it started), never the connection error. The cancel is made first and the connection reset
        // after, so whichever the client notices first, the caller is told it was cancelled.
        await using var server = new SilentServer();
        await using var client = new RigctldClient("127.0.0.1", server.Port, TimeSpan.FromMinutes(5));
        using var cts = new CancellationTokenSource();
        var command = client.SendAsync("f", cts.Token);
        await server.Received.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        await cts.CancelAsync();
        server.Reset();

        await command.Awaiting(c => c).Should().ThrowAsync<OperationCanceledException>();
    }

    // A rigctld that closes the first connections it accepts without reading them (as Hamlib 4.5.5's rigctld does to a
    // few in a hundred), then answers "f" on the next; DropAnswered closes that one after its first reply.
    private sealed class DroppingServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _serve;
        private int _drop;

        public DroppingServer(int drop, bool dropAnswered = false)
        {
            _drop = drop;
            DropAnswered = dropAnswered;
            _listener.Start();
            _serve = ServeAsync();
        }

        public bool DropAnswered { get; }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public int Commands;

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    using var c = await _listener.AcceptSocketAsync(_cts.Token);
                    if (_drop-- > 0)
                    {
                        c.Close();
                        continue;
                    }
                    using var s = new NetworkStream(c);
                    using var r = new StreamReader(s);
                    while (await r.ReadLineAsync(_cts.Token) is not null)
                    {
                        Interlocked.Increment(ref Commands);
                        await s.WriteAsync("get_freq:\nFrequency: 14074000\nRPRT 0\n"u8.ToArray(), _cts.Token);
                        if (DropAnswered) break;
                    }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException)
            {
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            await _serve;
            _listener.Stop();
        }
    }

    [Fact]
    public async Task SendAsync_NewConnectionDroppedBeforeReading_ConnectsAgainAndGetsTheReply()
    {
        await using var server = new DroppingServer(drop: 2);
        await using var client = new RigctldClient("127.0.0.1", server.Port, TimeSpan.FromSeconds(15));

        (await client.GetFrequencyAsync(TestContext.Current.CancellationToken)).Should().Be(14_074_000);
        Volatile.Read(ref server.Commands).Should().Be(1);
    }

    [Fact]
    public async Task SendAsync_AnsweringConnectionClosed_FailsWithoutResending()
    {
        await using var server = new DroppingServer(drop: 0, dropAnswered: true);
        await using var client = new RigctldClient("127.0.0.1", server.Port, TimeSpan.FromSeconds(15));
        await client.GetFrequencyAsync(TestContext.Current.CancellationToken);

        // The connection that answered is closed now (rigctld stopped, say): the next command fails, and is not sent
        // again, because rigctld may have acted on it.
        var act = () => client.GetFrequencyAsync(TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<RigException>();
        Volatile.Read(ref server.Commands).Should().Be(1);

        // The one after that connects again.
        (await client.GetFrequencyAsync(TestContext.Current.CancellationToken)).Should().Be(14_074_000);
    }

    [Fact]
    public async Task SendAsync_WithTrace_LogsTheCommandAndItsReply()
    {
        await using var server = new DroppingServer(drop: 0);
        var trace = new CatTrace();
        await using var client = new RigctldClient("127.0.0.1", server.Port, TimeSpan.FromSeconds(15), trace, "reads");

        await client.GetFrequencyAsync(TestContext.Current.CancellationToken);

        var e = trace.Snapshot().Should().ContainSingle().Subject;
        e.Channel.Should().Be("reads");
        e.Sent.Should().Be("f");
        e.Reply.Should().Be("get_freq: | Frequency: 14074000 | RPRT 0");
        e.Error.Should().BeNull();
    }

    [Fact]
    public async Task SendAsync_WithTrace_LogsAFailedCommandWithTheReason()
    {
        await using var server = new DroppingServer(drop: 0, dropAnswered: true);
        var trace = new CatTrace();
        await using var client = new RigctldClient("127.0.0.1", server.Port, TimeSpan.FromSeconds(15), trace);
        await client.GetFrequencyAsync(TestContext.Current.CancellationToken);

        var act = () => client.GetFrequencyAsync(TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<RigException>();

        var entries = trace.Snapshot();
        entries.Should().HaveCount(2);
        entries[1].Sent.Should().Be("f");
        entries[1].Channel.Should().Be("control");
        entries[1].Error.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task SendAsync_NoTrace_StillWorks()
    {
        await using var server = new DroppingServer(drop: 0);
        await using var client = new RigctldClient("127.0.0.1", server.Port, TimeSpan.FromSeconds(15));

        (await client.GetFrequencyAsync(TestContext.Current.CancellationToken)).Should().Be(14_074_000);
    }
}
