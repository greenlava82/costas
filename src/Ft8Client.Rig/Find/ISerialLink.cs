// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Rig.Find;

/// <summary>One serial port opened at one speed, for asking a radio who it is.</summary>
public interface ISerialLink : IDisposable
{
    /// <summary>
    /// Drops anything waiting, sends <paramref name="send"/>, then collects what comes back until
    /// <paramref name="done"/> says the answer is complete or <paramref name="wait"/> passes. Returns what arrived
    /// (possibly nothing).
    /// </summary>
    Task<byte[]> ExchangeAsync(byte[] send, Func<IReadOnlyList<byte>, bool> done, TimeSpan wait, CancellationToken ct);
}
