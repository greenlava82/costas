// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.IO.Ports;

namespace Ft8Client.Rig.Find;

/// <summary>
/// A real serial port for <see cref="RadioFinder"/>. RTS and DTR stay low the whole time: many radios key on one of
/// them, and finding a radio must never transmit (rule 1). Two stop bits are sent, which radios that expect one read as
/// a short pause, so Yaesu radios that want two also understand.
/// </summary>
public sealed class SerialLink : ISerialLink
{
    private readonly SerialPort _port;

    /// <summary>Opens <paramref name="port"/> at <paramref name="baud"/>.</summary>
    /// <exception cref="UnauthorizedAccessException">The port is in use or not allowed.</exception>
    /// <exception cref="IOException">The port could not be opened.</exception>
    public SerialLink(string port, int baud)
    {
        _port = new SerialPort(port, baud, Parity.None, 8, StopBits.Two)
        {
            Handshake = Handshake.None,
            DtrEnable = false,
            RtsEnable = false,
            ReadTimeout = 50,
            WriteTimeout = 1000,
        };
        _port.Open();
    }

    /// <inheritdoc />
    public Task<byte[]> ExchangeAsync(byte[] send, Func<IReadOnlyList<byte>, bool> done, TimeSpan wait, CancellationToken ct) =>
        Task.Run(() =>
        {
            _port.DiscardInBuffer();
            _port.Write(send, 0, send.Length);
            var got = new List<byte>();
            var buffer = new byte[256];
            var deadline = DateTime.UtcNow + wait;
            while (DateTime.UtcNow < deadline && !done(got))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var n = _port.Read(buffer, 0, buffer.Length);
                    for (var i = 0; i < n; i++) got.Add(buffer[i]);
                }
                catch (TimeoutException)
                {
                }
            }
            return got.ToArray();
        }, ct);

    /// <inheritdoc />
    public void Dispose() => _port.Dispose();
}
