// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Text;
using Ft8Client.Rig.Find;

namespace Ft8Client.Rig.Tests.Find;

/// <summary>
/// A stand-in serial port with a radio behind it: <see cref="Answer"/> turns what was sent into what comes back. Every
/// send is kept in <see cref="Sent"/> (shared across links in a test), so a test can show nothing but questions went out.
/// </summary>
public sealed class FakeRadioLink(Func<byte[], byte[]> answer, List<byte[]> sent) : ISerialLink
{
    /// <summary>A radio that answers text commands from a table, such as "ID;" to "ID0800;".</summary>
    public static Func<byte[], byte[]> Text(params (string Ask, string Reply)[] table) => send =>
    {
        var s = Encoding.ASCII.GetString(send);
        foreach (var (ask, reply) in table)
            if (s.EndsWith(ask, StringComparison.Ordinal)) return Encoding.ASCII.GetBytes(reply);
        return [];
    };

    /// <summary>What the radio says back to each send.</summary>
    public Func<byte[], byte[]> Answer { get; } = answer;

    /// <summary>Every send, in order.</summary>
    public List<byte[]> Sent { get; } = sent;

    /// <summary>True once disposed.</summary>
    public bool Disposed { get; private set; }

    /// <inheritdoc />
    public Task<byte[]> ExchangeAsync(byte[] send, Func<IReadOnlyList<byte>, bool> done, TimeSpan wait, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (Sent) Sent.Add(send);
        var reply = Answer(send);
        // Like a real port: the answer only counts when it is complete.
        if (reply.Length > 0) done(reply);
        return Task.FromResult(reply);
    }

    /// <inheritdoc />
    public void Dispose() => Disposed = true;
}
