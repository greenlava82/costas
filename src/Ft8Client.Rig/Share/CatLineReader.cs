// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Text;

namespace Ft8Client.Rig.Share;

/// <summary>
/// Reads text lines from a socket with a length limit, so a program on the shared CAT port cannot make Costas hold an
/// endless line in memory. A line ends with LF; a CR before it is dropped.
/// </summary>
public sealed class CatLineReader
{
    private readonly Stream _stream;
    private readonly int _maxLength;
    private readonly byte[] _buffer = new byte[4096];
    private int _start;
    private int _end;

    /// <summary>Creates a reader over <paramref name="stream"/> that refuses lines longer than <paramref name="maxLength"/> characters.</summary>
    public CatLineReader(Stream stream, int maxLength)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 1);
        _stream = stream;
        _maxLength = maxLength;
    }

    /// <summary>Reads the next line, or null when the other end has closed. A last line without LF is returned as a line.</summary>
    /// <exception cref="InvalidDataException">The line is longer than the limit.</exception>
    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        var line = new StringBuilder();
        while (true)
        {
            if (_start == _end)
            {
                _start = 0;
                _end = await _stream.ReadAsync(_buffer, ct).ConfigureAwait(false);
                if (_end == 0) return line.Length > 0 ? line.ToString() : null;
            }
            var lf = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
            var stop = lf < 0 ? _end : lf;
            line.Append(Encoding.ASCII.GetString(_buffer, _start, stop - _start));
            if (line.Length > _maxLength) throw new InvalidDataException($"A line was longer than {_maxLength} characters.");
            _start = lf < 0 ? _end : lf + 1;
            if (lf >= 0)
            {
                if (line.Length > 0 && line[^1] == '\r') line.Length--;
                return line.ToString();
            }
        }
    }
}
