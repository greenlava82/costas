// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core.Time;
using Ft8Client.Core.Transmit;

namespace Ft8Client.Rig;

/// <summary>An in-memory radio for simulation and tests. Logs PTT transitions with timestamps. Never keys anything.</summary>
public sealed class SimulatedRig(IClock clock, long frequencyHz = 14_074_000) : IRig
{
    private readonly object _gate = new();
    private long _freq = frequencyHz;
    private string _mode = "PKTUSB";
    private bool _ptt;
    private bool _split;

    /// <inheritdoc />
    public string Name => "Simulated radio";

    /// <summary>PTT transitions: (time, on).</summary>
    public List<(DateTime TimeUtc, bool On)> PttLog { get; } = [];

    /// <summary>When set, the next command throws and <see cref="Faulted"/> is raised.</summary>
    public string? FailNext { get; set; }

    /// <summary>What the transmit meters read while PTT is asserted; nothing is read with PTT off.</summary>
    public TxMeterReading TxMeters { get; set; } = TxMeterReading.None;

    /// <summary>The power setting the radio reports, in watts; null for a radio that cannot report it.</summary>
    public int? PowerWatts { get; set; }

    /// <summary>True when PTT is asserted.</summary>
    public bool Ptt
    {
        get { lock (_gate) return _ptt; }
    }

    /// <inheritdoc />
    public event EventHandler<RigFault>? Faulted;

    /// <summary>Raises a fault as a radio would (e.g. the USB cable came out).</summary>
    public void InjectFault(string message) => Faulted?.Invoke(this, new RigFault(message, clock.UtcNow));

    /// <inheritdoc />
    public Task<RigState> GetStateAsync(CancellationToken ct)
    {
        Check();
        lock (_gate) return Task.FromResult(new RigState(_freq, _mode, _ptt, _split));
    }

    /// <inheritdoc />
    public Task SetFrequencyAsync(long hz, CancellationToken ct)
    {
        Check();
        lock (_gate) _freq = hz;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SetModeAsync(RigMode mode, CancellationToken ct)
    {
        Check();
        lock (_gate)
        {
            var next = mode == RigMode.PktUsb ? "PKTUSB" : "USB";
            if (next != _mode) _freq += ModeShiftHz;
            _mode = next;
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// How far the dial moves when the mode changes, as some radios do (an FTDX10 going to DATA-U from another mode can
    /// land 700 Hz off). 0, the default, leaves the dial alone.
    /// </summary>
    public long ModeShiftHz { get; set; }

    /// <summary>
    /// Stands for a PTT command that waits its turn behind other commands to the radio: while set, a PTT-on keys the
    /// radio, and is answered, only once this task completes. Null (the default) keys at once.
    /// </summary>
    public Task? PttOnGate { get; set; }

    /// <inheritdoc />
    public async Task SetPttAsync(bool on, CancellationToken ct)
    {
        // Releasing PTT always succeeds, even while faulted.
        if (on) Check();
        if (on && PttOnGate is { } gate) await gate.ConfigureAwait(false);
        lock (_gate)
        {
            if (_ptt != on) PttLog.Add((clock.UtcNow, on));
            _ptt = on;
        }
    }

    /// <inheritdoc />
    public Task<TxMeterReading> ReadTxMetersAsync(CancellationToken ct)
    {
        lock (_gate) return Task.FromResult(_ptt ? TxMeters : TxMeterReading.None);
    }

    /// <inheritdoc />
    public Task<bool?> ReadPttAsync(CancellationToken ct)
    {
        lock (_gate) return Task.FromResult<bool?>(_ptt);
    }

    /// <inheritdoc />
    public Task<int?> ReadPowerWattsAsync(CancellationToken ct) => Task.FromResult(PowerWatts);

    /// <summary>The power setting as a fraction of the maximum, or null for a radio that cannot report it.</summary>
    public double? PowerLevel { get; set; } = 1.0;

    /// <summary>The speech processor's state, or null for a radio that cannot report it.</summary>
    public bool? SpeechProcessor { get; set; } = false;

    /// <inheritdoc />
    public Task<double?> ReadPowerLevelAsync(CancellationToken ct)
    {
        lock (_gate) return Task.FromResult(PowerLevel);
    }

    /// <inheritdoc />
    public Task<bool> SetPowerLevelAsync(double level, CancellationToken ct)
    {
        lock (_gate)
        {
            if (PowerLevel is null) return Task.FromResult(false);
            PowerLevel = level;
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<bool?> ReadSpeechProcessorAsync(CancellationToken ct) => Task.FromResult(SpeechProcessor);

    /// <summary>The most the simulated radio can be set to. 100 W by default.</summary>
    public int MaxPowerWatts { get; set; } = 100;

    /// <summary>Lowest power the simulated radio accepts; a lower setting reads back as this. 5 W by default, as the FT-710.</summary>
    public int MinPowerWatts { get; set; } = 5;

    /// <summary>
    /// The lowest setting the driver says the radio has, or null for <see cref="MinPowerWatts"/>. Set it to 1 to act as a
    /// driver that does not know the radio's floor.
    /// </summary>
    public int? DriverMinWatts { get; set; }

    /// <summary>
    /// True to refuse a setting under <see cref="MinPowerWatts"/> (no reply, the old setting kept), as an FT-710 asked for
    /// 4 W did on air; false (the default) to raise it to the minimum.
    /// </summary>
    public bool RefusesUnderMin { get; set; }

    /// <inheritdoc />
    public Task<RigPower?> ReadPowerAsync(CancellationToken ct)
    {
        lock (_gate) return Task.FromResult(PowerWatts is { } w ? new RigPower(w, MaxPowerWatts, DriverMinWatts ?? MinPowerWatts) : null);
    }

    /// <inheritdoc />
    public Task<RigPower?> SetPowerWattsAsync(int watts, CancellationToken ct)
    {
        lock (_gate)
        {
            if (RefusesUnderMin && watts < MinPowerWatts) return Task.FromResult<RigPower?>(null);
            PowerWatts = Math.Clamp(watts, MinPowerWatts, MaxPowerWatts);
            return Task.FromResult<RigPower?>(new RigPower(PowerWatts.Value, MaxPowerWatts, DriverMinWatts ?? MinPowerWatts));
        }
    }

    /// <summary>True to act as a radio with its own antenna tuner. Off by default.</summary>
    public bool HasTuner { get; set; }

    /// <summary>How many times the radio's tuner was started.</summary>
    public int TunerStarts { get; private set; }

    /// <inheritdoc />
    public Task<bool> StartTunerAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (!HasTuner) return Task.FromResult(false);
            TunerStarts++;
            return Task.FromResult(true);
        }
    }

    /// <summary>
    /// The receive and tuner settings the simulated radio has, by setting, with the values each accepts (empty for gains
    /// and switches). An FT-710's by default; clear it for a radio that reports none.
    /// </summary>
    public Dictionary<RigControl, (int Value, IReadOnlyList<int> Options)> Controls { get; } = new()
    {
        [RigControl.AfGain] = (50, []),
        [RigControl.RfGain] = (100, []),
        [RigControl.Preamp] = (0, [0, 10, 20]),
        [RigControl.Attenuator] = (0, [0, 6, 12, 18]),
        [RigControl.Agc] = (6, [0, 2, 5, 3, 6]),
        [RigControl.NoiseBlanker] = (0, []),
        [RigControl.NoiseReduction] = (0, []),
        [RigControl.Tuner] = (1, []),
    };

    /// <summary>Changes made through <see cref="SetControlAsync"/>, in order.</summary>
    public List<(RigControl Control, int Value)> ControlLog { get; } = [];

    /// <inheritdoc />
    public Task<IReadOnlyList<RigControlValue>> ReadControlsAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<RigControlValue>>(
                [.. Controls.OrderBy(c => c.Key).Select(c => new RigControlValue(c.Key, c.Value.Value, c.Value.Options))]);
        }
    }

    /// <inheritdoc />
    public Task<bool> SetControlAsync(RigControl control, int value, CancellationToken ct)
    {
        lock (_gate)
        {
            if (!Controls.TryGetValue(control, out var now)) return Task.FromResult(false);
            var ok = now.Options.Count > 0 ? now.Options.Contains(value)
                : control is RigControl.AfGain or RigControl.RfGain ? value is >= 0 and <= 100 : value is 0 or 1;
            if (!ok) return Task.FromResult(false);
            Controls[control] = (value, now.Options);
            ControlLog.Add((control, value));
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task SetSplitAsync(bool on, long txHz, CancellationToken ct)
    {
        Check();
        lock (_gate) _split = on;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        lock (_gate) _ptt = false;
        return ValueTask.CompletedTask;
    }

    private void Check()
    {
        var f = FailNext;
        if (f is null) return;
        FailNext = null;
        Faulted?.Invoke(this, new RigFault(f, clock.UtcNow));
        throw new RigException(f);
    }
}
