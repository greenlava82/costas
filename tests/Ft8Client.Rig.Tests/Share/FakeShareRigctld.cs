// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Ft8Client.Rig.Tests.Share;

/// <summary>
/// A stand-in for Costas's own rigctld that answers the way Hamlib 4.6's rigctld does (tests/rigctl_parse.c): values
/// one per line in the default format, the command name, "Key: value" lines and RPRT in the extended one. Every line it
/// receives is kept in <see cref="Received"/>, so a test can show what never reached it.
/// </summary>
public sealed class FakeShareRigctld : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentBag<TcpClient> _clients = [];
    private readonly Task _acceptLoop;
    private int _dropFresh;

    /// <summary>Starts listening on a free port.</summary>
    public FakeShareRigctld()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = AcceptLoopAsync();
    }

    /// <summary>Its port.</summary>
    public int Port { get; }

    /// <summary>Every line received, in order.</summary>
    public ConcurrentQueue<string> Received { get; } = new();

    /// <summary>Connections accepted so far.</summary>
    public int Accepted => _accepted;

    private int _accepted;

    /// <summary>When true, commands are read but never answered.</summary>
    public bool Silent { get; set; }

    /// <summary>When true, a dump_state closes the connection without an answer.</summary>
    public bool CloseOnDumpState { get; set; }

    /// <summary>Closes the next <paramref name="n"/> new connections without reading, as rigctld sometimes does.</summary>
    public void DropFreshConnections(int n) => Volatile.Write(ref _dropFresh, n);

    /// <summary>Closes every connection it has accepted.</summary>
    public void CloseAll()
    {
        foreach (var c in _clients) c.Dispose();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        // The accept loop ends first; only then is the listener stopped.
        try { await _acceptLoop; } catch (OperationCanceledException) { }
        _listener.Stop();
        CloseAll();
        _stop.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch (OperationCanceledException) { return; }
            Interlocked.Increment(ref _accepted);
            if (Interlocked.Decrement(ref _dropFresh) >= 0)
            {
                c.Dispose();
                continue;
            }
            _clients.Add(c);
            _ = ServeAsync(c);
        }
    }

    private async Task ServeAsync(TcpClient c)
    {
        try
        {
            var stream = c.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            while (await reader.ReadLineAsync(_stop.Token) is { } line)
            {
                Received.Enqueue(line);
                if (Silent) continue;
                var answer = Answer(line);
                if (answer is null)
                {
                    c.Dispose();
                    return;
                }
                await stream.WriteAsync(Encoding.ASCII.GetBytes(answer), _stop.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or SocketException)
        {
        }
    }

    private string? Answer(string line)
    {
        var ext = line.Length > 0 && line[0] is '+' or '|' or ';';
        var sep = ext && line[0] != '+' ? line[0] : '\n';
        var cmd = ext ? line[1..] : line;
        string[] values;
        string[] keys;
        switch (cmd)
        {
            case "\\get_freq": values = ["14074000"]; keys = ["Frequency"]; break;
            case "\\get_mode": values = ["PKTUSB", "3000"]; keys = ["Mode", "Passband"]; break;
            case "\\get_ptt": values = ["0"]; keys = ["PTT"]; break;
            case "\\get_level STRENGTH": values = ["-54"]; keys = [string.Empty]; break;
            case "\\get_level BOGUS": return ext ? $"get_level:{sep}RPRT -1\n" : "RPRT -1\n";
            case "\\dump_state":
                if (CloseOnDumpState) return null;
                return "1\n1049\n1\n0x0\ndone\n" + (ext ? "RPRT 0\n" : string.Empty);
            default: return "RPRT -11\n";
        }
        if (!ext) return string.Join('\n', values) + "\n";
        var name = cmd.Split(' ')[0].TrimStart('\\');
        var parts = new List<string> { name + ":" };
        parts.AddRange(values.Select((v, i) => keys[i].Length > 0 ? $"{keys[i]}: {v}" : v));
        parts.Add("RPRT 0");
        return string.Join(sep, parts) + "\n";
    }
}
