// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Net.Sockets;
using System.Text;

namespace Ft8Client.Integrations.Loggers;

/// <summary>
/// Adds a contact to an N3FJP log through its TCP API (n3fjp.com/help/api.html, API 2.0 and later): N3FJP is the
/// server, on port 1100 unless changed, once "TCP API Enabled" is ticked in its Settings › Application Program
/// Interface. One <c>ADDADIFRECORD</c> command per contact, ended with CR LF; the API sends no reply to it. A blank
/// CR LF line ends the connection.
/// </summary>
public static class N3fjpClient
{
    /// <summary>How long to wait for N3FJP to accept the connection and take the record.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>The command that adds one record: <c>&lt;CMD&gt;&lt;ADDADIFRECORD&gt;&lt;VALUE&gt;...&lt;EOR&gt;&lt;/VALUE&gt;&lt;/CMD&gt;</c> and CR LF.</summary>
    /// <param name="fields">The record's ADIF fields, without an end of record.</param>
    public static string Command(string fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        // CR LF ends a transmission in this API, so line breaks inside the record become spaces. Each is one byte, so the
        // ADIF field lengths stay right.
        return "<CMD><ADDADIFRECORD><VALUE>" + OneLine(fields).Trim() + "<EOR></VALUE></CMD>\r\n";
    }

    /// <summary>The record on one line: CR and LF become spaces, which keeps every field length the same.</summary>
    /// <param name="text">The text.</param>
    public static string OneLine(string text) => text.Replace('\r', ' ').Replace('\n', ' ');

    /// <summary>
    /// Connects, sends the record and closes. Throws <see cref="SocketException"/> when N3FJP is not listening (not
    /// running, or its API is off), <see cref="TimeoutException"/> when it does not answer in time, and
    /// <see cref="OperationCanceledException"/> when <paramref name="ct"/> is cancelled.
    /// </summary>
    /// <param name="host">The computer N3FJP runs on.</param>
    /// <param name="port">Its API port.</param>
    /// <param name="fields">The record's ADIF fields, without an end of record.</param>
    /// <param name="timeout">How long to wait; <see cref="Timeout"/> when null.</param>
    /// <param name="ct">Cancels the send.</param>
    public static async Task SendAsync(string host, int port, string fields, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (port is < 1 or > 65535) throw new ArgumentException($"Port {port} is not between 1 and 65535.", nameof(port));
        var bytes = Encoding.UTF8.GetBytes(Command(fields) + "\r\n");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout ?? Timeout);
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host.Trim(), port, limit.Token).ConfigureAwait(false);
            var stream = client.GetStream();
            await stream.WriteAsync(bytes, limit.Token).ConfigureAwait(false);
            await stream.FlushAsync(limit.Token).ConfigureAwait(false);
            client.Client.Shutdown(SocketShutdown.Send);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"N3FJP at {host}:{port} did not answer within {(timeout ?? Timeout).TotalSeconds:0} s.");
        }
    }
}
