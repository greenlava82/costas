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

namespace Ft8Client.Integrations.Loggers;

/// <summary>
/// Sends a logged contact as one ADIF record in a UDP datagram, as WSJT-X's "secondary UDP server" (its N1MM Logger+
/// broadcast) does: the record's fields with no ADIF header, then <c> &lt;eor&gt;</c> (WSJT-X widgets/mainwindow.cpp,
/// acceptQSO). HRD Logbook's QSO forwarding, N1MM Logger+ and Log4OM read it.
/// </summary>
public sealed class AdifUdpSender : IDisposable
{
    private readonly UdpClient _udp;
    private readonly IPEndPoint _target;

    /// <summary>Creates a sender for <paramref name="address"/> (an IP address or host name) and <paramref name="port"/>.</summary>
    /// <param name="address">The logger's address.</param>
    /// <param name="port">The logger's port.</param>
    /// <exception cref="ArgumentException">The address or port is not usable.</exception>
    public AdifUdpSender(string address, int port)
    {
        if (port is < 1 or > 65535) throw new ArgumentException($"Port {port} is not between 1 and 65535.", nameof(port));
        var ip = IPAddress.TryParse(address.Trim(), out var parsed)
            ? parsed
            : Dns.GetHostAddresses(address.Trim()).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
              ?? throw new ArgumentException($"{address} has no IPv4 address.", nameof(address));
        _target = new IPEndPoint(ip, port);
        _udp = new UdpClient(ip.AddressFamily);
    }

    /// <summary>Where datagrams go.</summary>
    public IPEndPoint Target => _target;

    /// <summary>The datagram for one record: its fields on one line (without an end of record) and <c> &lt;eor&gt;</c>.</summary>
    /// <param name="fields">The record's fields, such as <c>&lt;call:5&gt;K1ABC ...</c>, without <c>&lt;eor&gt;</c>.</param>
    public static byte[] Datagram(string fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return Encoding.UTF8.GetBytes(N3fjpClient.OneLine(fields).Trim() + " <eor>");
    }

    /// <summary>Sends one record. Throws <see cref="SocketException"/> when the datagram cannot be sent.</summary>
    /// <param name="fields">The record's fields, without <c>&lt;eor&gt;</c>.</param>
    public void Send(string fields)
    {
        var bytes = Datagram(fields);
        _udp.Send(bytes, bytes.Length, _target);
    }

    /// <inheritdoc />
    public void Dispose() => _udp.Dispose();
}
