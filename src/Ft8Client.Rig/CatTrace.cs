// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Rig;

/// <summary>
/// The CAT log: the most recent commands sent to the radio and its answers, kept in memory for the Diagnostics window and
/// the support bundle. Thread safe; the oldest entries are dropped once <see cref="Capacity"/> is reached. Nothing is
/// written to disk and nothing is kept between runs.
/// </summary>
public sealed class CatTrace
{
    private readonly object _gate = new();
    private readonly Queue<CatTraceEntry> _entries;
    private readonly Func<DateTime> _utcNow;
    private long _version;

    /// <summary>Creates an empty log holding at most <paramref name="capacity"/> entries.</summary>
    public CatTrace(int capacity = 2000, Func<DateTime>? utcNow = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
        _entries = new Queue<CatTraceEntry>(Math.Min(capacity, 256));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>The most entries kept.</summary>
    public int Capacity { get; }

    /// <summary>Goes up by one on every change, so a window can tell whether there is anything new to show.</summary>
    public long Version => Interlocked.Read(ref _version);

    /// <summary>Records a command and its reply lines, or the reason it failed.</summary>
    public void Add(string channel, string sent, IEnumerable<string> reply, TimeSpan roundTrip, string? error = null) =>
        Add(new CatTraceEntry(_utcNow(), channel, sent, string.Join(" | ", reply), roundTrip, error));

    /// <summary>Records something the radio's control program said on its own, such as a Hamlib error message.</summary>
    public void Note(string channel, string text) => Add(new CatTraceEntry(_utcNow(), channel, string.Empty, text, TimeSpan.Zero));

    /// <summary>Removes every entry.</summary>
    public void Clear()
    {
        lock (_gate) _entries.Clear();
        Interlocked.Increment(ref _version);
    }

    /// <summary>A copy of the entries, oldest first.</summary>
    public IReadOnlyList<CatTraceEntry> Snapshot()
    {
        lock (_gate) return [.. _entries];
    }

    /// <summary>The entries as text, one per line, oldest first; a short sentence when there are none.</summary>
    public string Text()
    {
        var entries = Snapshot();
        return entries.Count == 0
            ? "Nothing has been sent to the radio yet."
            : string.Join(Environment.NewLine, entries.Select(e => e.Text()));
    }

    private void Add(CatTraceEntry entry)
    {
        lock (_gate)
        {
            _entries.Enqueue(entry);
            while (_entries.Count > Capacity) _entries.Dequeue();
        }
        Interlocked.Increment(ref _version);
    }
}
