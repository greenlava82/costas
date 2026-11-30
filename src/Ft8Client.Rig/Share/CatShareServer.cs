// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Ft8Client.Rig.Share;

/// <summary>
/// A read-only rigctld port for other programs (a logger, a rotator or band-switch program) while Costas holds the
/// radio. Each program gets its own connection to Costas's rigctld; reads are passed through, and every command that
/// would key the radio or change it is refused with <c>RPRT -9</c> before it reaches rigctld (see
/// <see cref="CatShareRequest"/>). Costas keeps the only way to transmit.
/// </summary>
public sealed class CatShareServer : IAsyncDisposable
{
    /// <summary>Default port: rigctld's own default, which loggers expect.</summary>
    public const int DefaultPort = 4532;

    /// <summary>Most programs connected at once; one more is closed straight away.</summary>
    public const int MaxClients = 8;

    /// <summary>Longest line a program may send.</summary>
    public const int MaxLineLength = 1024;

    private const string Channel = "shared";
    private readonly Func<int?> _upstreamPort;
    private readonly Func<CatTrace?>? _trace;
    private readonly TimeSpan _timeout;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<TcpClient, Task> _clients = new();
    private readonly List<TcpListener> _listeners = [];
    private Task[] _acceptLoops = [];
    private int _disposed;

    /// <summary>
    /// Creates a server. <paramref name="upstreamPort"/> gives the port of Costas's own rigctld on 127.0.0.1 each time
    /// a program connects (rigctld moves to a new port when Costas restarts it), or null while it is not running.
    /// </summary>
    /// <param name="upstreamPort">Port of Costas's rigctld, or null.</param>
    /// <param name="trace">The radio's CAT log (it changes with the radio) for connections, refused commands and failures (not for every read, which would push
    /// Costas's own lines out).</param>
    /// <param name="timeout">Longest wait for rigctld's answer to one command.</param>
    public CatShareServer(Func<int?> upstreamPort, Func<CatTrace?>? trace = null, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(upstreamPort);
        _upstreamPort = upstreamPort;
        _trace = trace;
        _timeout = timeout ?? TimeSpan.FromSeconds(5);
    }

    private CatTrace? Trace => _trace?.Invoke();

    /// <summary>The port it listens on (the real one when started on port 0).</summary>
    public int Port { get; private set; }

    /// <summary>Programs connected now.</summary>
    public int Clients => _clients.Count;

    /// <summary>Raised when a program connects or leaves, from a background thread.</summary>
    public event EventHandler? ClientsChanged;

    /// <summary>
    /// Starts listening on IPv4 and, where the computer has it, IPv6 too (a program told "localhost" may try ::1 first).
    /// </summary>
    /// <param name="lan">False for this computer only (loopback); true to accept programs on the local network too.</param>
    /// <param name="port">Port, or 0 for any free one.</param>
    /// <exception cref="SocketException">The port is in use or not allowed.</exception>
    public void Start(bool lan, int port)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_listeners.Count > 0) throw new InvalidOperationException("Already started.");
        var v4 = Listen(lan ? IPAddress.Any : IPAddress.Loopback, port);
        Port = ((IPEndPoint)v4.LocalEndpoint).Port;
        _listeners.Add(v4);
        if (Socket.OSSupportsIPv6)
        {
            try
            {
                _listeners.Add(Listen(lan ? IPAddress.IPv6Any : IPAddress.IPv6Loopback, Port));
            }
            catch (SocketException)
            {
                // IPv6 switched off or the port taken there only: IPv4 still works, which is what loggers use.
            }
        }
        _acceptLoops = [.. _listeners.Select(l => AcceptLoopAsync(l, _stop.Token))];
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _stop.CancelAsync().ConfigureAwait(false);
        // The accept loops end on the cancelled token first; only then are the listeners stopped.
        try { await Task.WhenAll(_acceptLoops).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        foreach (var l in _listeners) l.Stop();
        foreach (var c in _clients.Keys) c.Dispose();
        await Task.WhenAll(_clients.Values).ConfigureAwait(false);
        _stop.Dispose();
    }

    private static TcpListener Listen(IPAddress address, int port)
    {
        var listener = new TcpListener(address, port);
        if (address.AddressFamily == AddressFamily.InterNetworkV6) listener.Server.DualMode = false;
        // Another rigctld or a stale Costas on the same port must make this fail, not share the port.
        if (OperatingSystem.IsWindows()) listener.ExclusiveAddressUse = true;
        listener.Start();
        return listener;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException)
            {
                // A connection reset before it was accepted; keep listening.
                continue;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            if (_clients.Count >= MaxClients)
            {
                Trace?.Note(Channel, $"refused a connection from {Who(client)}: already {MaxClients} programs connected");
                client.Dispose();
                continue;
            }
            // Read now: once the server is closing, the client may already be disposed when its task starts.
            var who = Who(client);
            NetworkStream stream;
            try
            {
                client.NoDelay = true;
                stream = client.GetStream();
            }
            catch (Exception ex) when (ex is SocketException or IOException or InvalidOperationException or ObjectDisposedException)
            {
                client.Dispose();
                continue;
            }
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var task = Task.Run(async () =>
            {
                await started.Task.ConfigureAwait(false);
                await ServeAsync(client, stream, who, ct).ConfigureAwait(false);
            }, CancellationToken.None);
            _clients[client] = task;
            started.SetResult();
            ClientsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static string Who(TcpClient client)
    {
        try
        {
            return client.Client?.RemoteEndPoint?.ToString() ?? "a program";
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            return "a program";
        }
    }

    private async Task ServeAsync(TcpClient client, NetworkStream stream, string who, CancellationToken ct)
    {
        Trace?.Note(Channel, $"{who} connected");
        var upstream = new Upstream(this);
        try
        {
            var reader = new CatLineReader(stream, MaxLineLength);
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) break;
                var answer = new StringBuilder();
                var quit = false;
                foreach (var request in CatShareRequest.Parse(line))
                {
                    switch (request.Action)
                    {
                        case CatShareAction.Quit:
                            quit = true;
                            break;
                        case CatShareAction.Local:
                            answer.Append(request.Line).Append('\n');
                            break;
                        case CatShareAction.Refuse:
                            Trace?.Add(Channel, line.Trim(), [request.Line], TimeSpan.Zero,
                                request.Line == CatShareRequest.Rejected ? $"refused {request.Name}: the shared port is read only" : $"{request.Name} is not passed on");
                            answer.Append(request.Line).Append('\n');
                            break;
                        case CatShareAction.Forward:
                            foreach (var l in await upstream.SendAsync(request, ct).ConfigureAwait(false)) answer.Append(l).Append('\n');
                            break;
                    }
                }
                if (answer.Length > 0) await stream.WriteAsync(Encoding.ASCII.GetBytes(answer.ToString()), ct).ConfigureAwait(false);
                if (quit) break;
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidDataException or OperationCanceledException)
        {
            if (ex is InvalidDataException) Trace?.Note(Channel, $"{who} closed: {ex.Message}");
        }
        finally
        {
            upstream.Close();
            client.Dispose();
            _clients.TryRemove(client, out _);
            Trace?.Note(Channel, $"{who} disconnected");
            ClientsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>One program's own connection to Costas's rigctld.</summary>
    private sealed class Upstream(CatShareServer owner)
    {
        private TcpClient? _tcp;
        private NetworkStream? _stream;
        private CatLineReader? _reader;

        // Hamlib error codes (rig.h): RIG_ETIMEOUT 5, RIG_EIO 6.
        private const string TimedOut = "RPRT -5";
        private const string IoError = "RPRT -6";

        public async Task<IReadOnlyList<string>> SendAsync(CatShareRequest request, CancellationToken ct)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(owner._timeout);
            var sw = Stopwatch.StartNew();
            var bytes = Encoding.ASCII.GetBytes(request.Line + "\n");
            try
            {
                for (var attempt = 1; ; attempt++)
                {
                    if (_tcp is null && !await ConnectAsync(cts.Token).ConfigureAwait(false))
                        return Fail(request, IoError, "Costas's rigctld is not running", sw.Elapsed);
                    var lines = await ExchangeAsync(bytes, request, cts.Token).ConfigureAwait(false);
                    if (lines.Count > 0) return lines;
                    // Closed before any answer: rigctld drops a few connections it has just accepted before reading
                    // from them, and a restarted rigctld leaves the old connection dead. Connect again and resend; only
                    // reads are ever sent, so asking twice is harmless.
                    Close();
                    if (attempt == 3) return Fail(request, IoError, "rigctld closed the connection", sw.Elapsed);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // A half-read answer would put every later answer out of step; start over on a new connection.
                Close();
                return Fail(request, TimedOut, $"no answer from rigctld within {owner._timeout.TotalSeconds:0} s", sw.Elapsed);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidDataException)
            {
                Close();
                return Fail(request, IoError, ex.Message, sw.Elapsed);
            }
        }

        public void Close()
        {
            _tcp?.Dispose();
            _tcp = null;
            _stream = null;
            _reader = null;
        }

        private IReadOnlyList<string> Fail(CatShareRequest request, string answer, string why, TimeSpan elapsed)
        {
            owner.Trace?.Add(Channel, request.Line, [answer], elapsed, why);
            return [answer];
        }

        private async Task<bool> ConnectAsync(CancellationToken ct)
        {
            if (owner._upstreamPort() is not { } port) return false;
            var tcp = new TcpClient { NoDelay = true };
            try
            {
                await tcp.ConnectAsync(IPAddress.Loopback, port, ct).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                tcp.Dispose();
                return false;
            }
            catch
            {
                tcp.Dispose();
                throw;
            }
            _tcp = tcp;
            _stream = tcp.GetStream();
            _reader = new CatLineReader(_stream, 16 * 1024);
            return true;
        }

        // Sends one command and reads its answer. A connection closed or reset before any answer (Windows reports a
        // dropped connection as a reset, not as an end) returns no lines, so the caller can connect again.
        private async Task<List<string>> ExchangeAsync(byte[] bytes, CatShareRequest request, CancellationToken ct)
        {
            try
            {
                await _stream!.WriteAsync(bytes, ct).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return [];
            }
            return await ReadAnswerAsync(request, ct).ConfigureAwait(false);
        }

        private async Task<List<string>> ReadAnswerAsync(CatShareRequest request, CancellationToken ct)
        {
            var lines = new List<string>();
            while (true)
            {
                string? line;
                try
                {
                    line = await _reader!.ReadLineAsync(ct).ConfigureAwait(false);
                }
                catch (IOException) when (lines.Count == 0)
                {
                    return lines;
                }
                if (line is null)
                {
                    if (lines.Count == 0) return lines;
                    throw new IOException("rigctld closed the connection in the middle of an answer.");
                }
                lines.Add(line);
                if (request.Extended)
                {
                    // The extended answer always ends with RPRT; with a separator other than newline it is all one line.
                    if (line.StartsWith("RPRT ", StringComparison.Ordinal) || line.Contains("RPRT ", StringComparison.Ordinal)) return lines;
                }
                else if (line.StartsWith("RPRT ", StringComparison.Ordinal)
                         || (request.Lines == 0 && line == "done")
                         || (request.Lines > 0 && lines.Count == request.Lines))
                {
                    return lines;
                }
            }
        }
    }
}
