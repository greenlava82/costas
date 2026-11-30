// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core.Transmit;
using Ft8Client.Rig;

namespace Ft8Client.App.Engine;

/// <summary>
/// Reads the radio's ALC, SWR and power output meters while a transmission or test tone is on the air, reports each
/// reading as it comes for the live display, and reports the result when it ends. Readings start once the radio has
/// settled and stop shortly before the audio ends, so no meter command is in flight when PTT is released. The readings
/// are display only (owner decision D13) with one exception, asked for by the owner on 2026-11-07: when
/// <see cref="SwrStopAt"/> gives a limit, an SWR held at or above it raises <see cref="SwrTripped"/> so the transmission
/// can be stopped. A Tune tone is never tripped: an antenna tuner looks at a high SWR on purpose while it tunes.
/// It also reads the radio's power setting once per transmission, for the log.
/// </summary>
public sealed class TxMeterMonitor
{
    private readonly Func<IRig> _rig;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private int _powerWatts;
    private (TxMeterResult Result, long At)? _lastOver;

    /// <summary>Watches <paramref name="tx"/>'s transmissions and tones, reading meters from the current rig.</summary>
    public TxMeterMonitor(Transmitter tx, Func<IRig> rig)
    {
        ArgumentNullException.ThrowIfNull(tx);
        _rig = rig;
        tx.Started += (p, _) => Watch(p.Duration, guarded: true);
        tx.ToneStarted += p => Watch(p.Duration, guarded: false);
        tx.Ended += (_, _) => Stop();
        // A PSK or RTTY over has no set length: it is read until it ends, at most the keyboard watchdog's limit.
        tx.StreamStarted += () => Watch(KeyboardTransmitter.MaxOver, guarded: true);
        tx.StreamEnded += _ => Stop();
    }

    /// <summary>Wait after audio starts before the first reading.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Time between readings.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>No reading starts later than this before the audio ends.</summary>
    public TimeSpan StopBeforeEnd { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Time for the waits and the reading window. Tests pass a clock that moves only when waited on, so the number of
    /// readings a short tone gets no longer depends on how busy the machine is.
    /// </summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>The SWR at or above which a transmission is stopped, read at the start of each one; null to never stop.</summary>
    public Func<double?> SwrStopAt { get; init; } = () => null;

    /// <summary>Raised once, from the reader, with the SWR that should stop the transmission now on the air.</summary>
    public event Action<double>? SwrTripped;

    /// <summary>The whole reading (power and ALC with the SWR) that last tripped the SWR stop, for the log; null until one does.</summary>
    public TxMeterReading? TrippedReading { get; private set; }

    /// <summary>Raised with each reading that has at least one meter value, while the transmission is on the air.</summary>
    public event Action<TxMeterReading>? Read;

    /// <summary>
    /// Raised after each transmission that produced at least one meter value. Not raised when the radio reports no
    /// meters, so an earlier warning stays until a transmission actually reads well.
    /// </summary>
    public event Action<TxMeterResult>? Measured;

    /// <summary>
    /// The power setting the radio reported during the most recent transmission or tone that read it, in watts. Null
    /// when that reading failed or nothing has been sent yet, so the log falls back to the power in Settings.
    /// </summary>
    public int? PowerWatts => Volatile.Read(ref _powerWatts) is var w and > 0 ? w : null;

    /// <summary>How long <see cref="LastOver"/> stays valid after its transmission ended.</summary>
    public TimeSpan LastOverMaxAge { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The meters of the most recent transmission (not a tune tone) that reported any, while it is no older than
    /// <see cref="LastOverMaxAge"/>; null otherwise. Used to note the power and SWR in a contact's log comment.
    /// </summary>
    public TxMeterResult? LastOver
    {
        get
        {
            lock (_gate)
                return _lastOver is { } last && Time.GetElapsedTime(last.At) <= LastOverMaxAge ? last.Result : null;
        }
    }

    /// <summary>Completes when the current watch (if any) has reported, with its result (null when no meter was read).</summary>
    public Task<TxMeterResult?> Idle { get; private set; } = Task.FromResult<TxMeterResult?>(null);

    private void Watch(TimeSpan duration, bool guarded)
    {
        var cts = new CancellationTokenSource();
        var guard = guarded && SwrStopAt() is { } limit ? new SwrGuard(limit) : null;
        lock (_gate)
        {
            _cts?.Cancel();
            _cts = cts;
            Idle = Task.Run(() => ReadAsync(duration, guard, guarded, cts.Token));
        }
    }

    private void Stop()
    {
        lock (_gate) _cts?.Cancel();
    }

    private async Task<TxMeterResult?> ReadAsync(TimeSpan duration, SwrGuard? guard, bool over, CancellationToken ct)
    {
        var readings = new List<TxMeterReading>();
        var start = Time.GetTimestamp();
        var last = duration - StopBeforeEnd;
        try
        {
            await Task.Delay(Settle, Time, ct).ConfigureAwait(false);
            // Kept until the next reading completes, so a contact logged as its last transmission starts still gets it.
            Volatile.Write(ref _powerWatts, await _rig().ReadPowerWattsAsync(ct).ConfigureAwait(false) ?? 0);
            while (Time.GetElapsedTime(start) <= last)
            {
                var reading = await _rig().ReadTxMetersAsync(ct).ConfigureAwait(false);
                readings.Add(reading);
                if (reading.Any && !ct.IsCancellationRequested) Read?.Invoke(reading);
                if (guard is not null && !ct.IsCancellationRequested && guard.Add(reading))
                {
                    TrippedReading = reading;
                    SwrTripped?.Invoke(guard.TrippedAt!.Value);
                }
                await Task.Delay(Interval, Time, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        var result = TxMeterCheck.Evaluate(readings);
        var any = result.Alc is not null || result.Swr is not null || result.Watts is not null;
        // An over that reported nothing clears the last one, so an earlier contact's meters are never logged again.
        if (over) lock (_gate) _lastOver = any ? (result, Time.GetTimestamp()) : null;
        if (!any) return null;
        Measured?.Invoke(result);
        return result;
    }
}
