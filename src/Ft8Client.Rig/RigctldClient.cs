// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace Ft8Client.Rig;

/// <summary>TCP client for <c>rigctld</c> using the extended response protocol. One command at a time, each with a timeout.</summary>
public sealed class RigctldClient : IAsyncDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    // Cancelled by DisposeAsync, so a command still waiting on rigctld ends at once instead of holding the lock.
    private readonly CancellationTokenSource _closed = new();
    private bool _disposed;
    private readonly TimeSpan _timeout;
    private TcpClient? _tcp;
    private StreamReader? _reader;
    private NetworkStream? _stream;

    private readonly CatTrace? _trace;
    private readonly string _channel;

    /// <summary>
    /// Creates a client for a host and port. With <paramref name="trace"/>, every command and its answer (or why it got
    /// none) is added to that CAT log under <paramref name="channel"/>.
    /// </summary>
    public RigctldClient(string host, int port, TimeSpan? timeout = null, CatTrace? trace = null, string channel = "control")
    {
        Host = host;
        Port = port;
        _timeout = timeout ?? TimeSpan.FromSeconds(2);
        _trace = trace;
        _channel = channel;
    }

    /// <summary>Host.</summary>
    public string Host { get; }

    /// <summary>Port.</summary>
    public int Port { get; }

    /// <summary>Round trip of the last command.</summary>
    public TimeSpan LastRoundTrip { get; private set; }

    /// <summary>Sends one command (without the leading +) and reads the reply. Throws <see cref="RigException"/> on failure.</summary>
    public async Task<RigctldReply> SendAsync(string command, CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // The rig replaces this client when it restarts rigctld; a command that reaches the old one fails like any
            // other lost connection.
            if (_disposed) throw new RigException("The connection to rigctld was closed.");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, _closed.Token);
            cts.CancelAfter(_timeout);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var lines = new List<string>();
            try
            {
                var bytes = Encoding.ASCII.GetBytes("+" + command + "\n");
                for (var attempt = 1; ; attempt++)
                {
                    var fresh = await EnsureConnectedAsync(cts.Token).ConfigureAwait(false);
                    if (await ExchangeAsync(bytes, lines, cts.Token).ConfigureAwait(false)) break;
                    // Closed before any reply. Hamlib's rigctld (4.5.5 at least) drops a few in a hundred connections it
                    // has just accepted, before reading anything from them; a connection that has answered once is never
                    // dropped that way. So on a connection opened for this command, connect again and resend: rigctld
                    // never saw the command, and every command sent is an absolute setting or a read anyway.
                    Disconnect();
                    if (!fresh || attempt == 3) throw new RigException("rigctld closed the connection.");
                }
                LastRoundTrip = sw.Elapsed;
                _trace?.Add(_channel, command, lines, sw.Elapsed);
                return RigctldReply.Parse(lines);
            }
            catch (RigException ex)
            {
                _trace?.Add(_channel, command, lines, sw.Elapsed, ex.Message);
                throw;
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                _trace?.Add(_channel, command, lines, sw.Elapsed,
                    ct.IsCancellationRequested ? "cancelled" : ex is OperationCanceledException && !_closed.IsCancellationRequested ? "no answer in time" : ex.Message);
                // Whatever happened, the reply may still arrive and the next command would read it as its own: start the
                // next command on a fresh connection.
                Disconnect();
                // The caller gave up. This is checked first because a connection error can land in the same moment
                // ("connection refused" while a cancelled start-up was still retrying); the caller must see the
                // cancellation, or it would not stop the rigctld it started.
                if (ct.IsCancellationRequested) throw new OperationCanceledException("The rigctld command was cancelled.", ex, ct);
                if (_closed.IsCancellationRequested) throw new RigException("The connection to rigctld was closed.", ex);
                throw new RigException(ex is OperationCanceledException ? "rigctld did not answer in time." : $"rigctld connection failed: {ex.Message}", ex);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Sends a set command and throws if rigctld reports an error.</summary>
    public async Task SetAsync(string command, CancellationToken ct)
    {
        var r = await SendAsync(command, ct).ConfigureAwait(false);
        if (!r.Ok) throw new RigException($"The radio refused '{command.Split(' ')[0]}' (RPRT {r.Code}).") { Refused = true, Code = r.Code };
    }

    /// <summary>Reads the frequency.</summary>
    public async Task<long> GetFrequencyAsync(CancellationToken ct)
    {
        var r = await SendAsync("f", ct).ConfigureAwait(false);
        if (!r.Ok || !long.TryParse(r["Frequency"]?.Split('.')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hz))
            throw new RigException($"Could not read the frequency (RPRT {r.Code}).");
        return hz;
    }

    /// <summary>
    /// Reads a level such as ALC or SWR (<c>l NAME</c>; the reply is the echo, the value on a line of its own, then
    /// RPRT). Returns null when rigctld or the radio does not support it.
    /// </summary>
    public async Task<double?> GetLevelAsync(string name, CancellationToken ct)
    {
        var r = await SendAsync("l " + name, ct).ConfigureAwait(false);
        if (!r.Ok || r.BareValues.Count == 0) return null;
        return double.TryParse(r.BareValues[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    /// <summary>Reads an on/off function such as NB (<c>u NAME</c>). Returns null when it is not supported.</summary>
    public async Task<bool?> GetFuncAsync(string name, CancellationToken ct)
    {
        var r = await SendAsync("u " + name, ct).ConfigureAwait(false);
        if (!r.Ok || r.BareValues.Count == 0) return null;
        return r.BareValues[0] switch
        {
            "1" => true,
            "0" => false,
            _ => null,
        };
    }

    /// <summary>
    /// Converts a power level (0 to 1, as <c>l RFPOWER</c> reads it) to milliwatts for a frequency and mode
    /// (<c>\power2mW</c>; the reply is the echo, <c>Power mW: n</c>, then RPRT). Returns null when the radio's driver
    /// does not support the conversion.
    /// </summary>
    public async Task<long?> PowerToMilliwattsAsync(double level, long hz, string mode, CancellationToken ct)
    {
        var command = string.Create(CultureInfo.InvariantCulture, $"\\power2mW {level:0.######} {hz} {mode}");
        var r = await SendAsync(command, ct).ConfigureAwait(false);
        if (!r.Ok) return null;
        return long.TryParse(r["Power mW"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mw) ? mw : null;
    }

    // True when it opened a new connection.
    private async Task<bool> EnsureConnectedAsync(CancellationToken ct)
    {
        if (_tcp is { Connected: true }) return false;
        Disconnect();
        _tcp = new TcpClient { NoDelay = true };
        await _tcp.ConnectAsync(Host, Port, ct).ConfigureAwait(false);
        _stream = _tcp.GetStream();
        _reader = new StreamReader(_stream, Encoding.ASCII);
        return true;
    }

    // Writes the command and reads its reply into lines. False when rigctld closed or reset the connection before any
    // reply came; a connection lost partway through a reply throws.
    private async Task<bool> ExchangeAsync(byte[] command, List<string> lines, CancellationToken ct)
    {
        try
        {
            await _stream!.WriteAsync(command, ct).ConfigureAwait(false);
            while (true)
            {
                var line = await _reader!.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                {
                    if (lines.Count == 0) return false;
                    Disconnect();
                    throw new RigException("rigctld closed the connection.");
                }
                lines.Add(line);
                if (line.StartsWith("RPRT ", StringComparison.Ordinal)) return true;
            }
        }
        catch (IOException) when (lines.Count == 0 && !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private void Disconnect()
    {
        _reader?.Dispose();
        _stream?.Dispose();
        _tcp?.Dispose();
        _reader = null;
        _stream = null;
        _tcp = null;
    }

    /// <inheritdoc />
    // The lock is not disposed: a command running on another thread still releases it when it ends. Cancelling _closed
    // ends that command first, then the connection is closed under the lock.
    public async ValueTask DisposeAsync()
    {
        if (_closed.IsCancellationRequested) return;
        await _closed.CancelAsync().ConfigureAwait(false);
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
            Disconnect();
        }
        finally
        {
            _lock.Release();
        }
    }
}
