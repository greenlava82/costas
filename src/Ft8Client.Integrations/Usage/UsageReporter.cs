// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.
using System.Collections.Concurrent;
using System.Net.NetworkInformation;

namespace Ft8Client.Integrations.Usage;

/// <summary>
/// Collects anonymous usage events in memory and sends them to Aptabase in the background. Nothing is written to disk.
/// While the computer is offline nothing is sent or tried: events wait (a bounded number, for under a day) and go out
/// once the network is back; whatever is still waiting when the app closes is dropped. Failures are swallowed:
/// statistics are optional and never get in the operator's way.
/// <para>
/// To keep the number of events small, things that happen often (a contact logged, a button pressed, a tab opened) are
/// not sent one by one: <see cref="Count"/> adds them to a tally that goes out as one "usage_summary" event every
/// <see cref="SummaryInterval"/> and when the app closes. <see cref="TrackOnce"/> sends an event at most once a run.
/// </para>
/// </summary>
public sealed class UsageReporter : IAsyncDisposable
{
    /// <summary>How many events wait at most; the oldest are dropped beyond this.</summary>
    public const int MaxQueued = 500;

    /// <summary>Aptabase refuses events older than a day; older ones are dropped rather than sent.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(23);

    /// <summary>A run idle this long starts a new session, as the Aptabase SDKs do.</summary>
    public static readonly TimeSpan SessionTimeout = TimeSpan.FromMinutes(60);

    /// <summary>How often the tally of counted events goes out as one "usage_summary" event while the app runs.</summary>
    public static readonly TimeSpan SummaryInterval = TimeSpan.FromHours(6);

    /// <summary>The event that carries the tally.</summary>
    public const string SummaryEvent = "usage_summary";

    /// <summary>Most different counts in one summary; any more are added to "other".</summary>
    public const int MaxTallyKeys = 60;

    /// <summary>Aptabase refuses property keys longer than this.</summary>
    public const int MaxKeyLength = 40;

    private static readonly TimeSpan FlushInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(30);

    private readonly AptabaseClient? _client;
    private readonly Func<bool> _allowed;
    private readonly Action<string, IReadOnlyDictionary<string, object>?>? _mirror;
    private readonly Func<bool> _online;
    private readonly Func<DateTime> _utcNow;
    private readonly ConcurrentQueue<UsageEvent> _queue = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly Timer _timer;
    private string _sessionId;
    private DateTime _lastTouchedUtc;
    private DateTime _nextTryUtc = DateTime.MinValue;
    private TimeSpan _backoff = FlushInterval;
    private readonly Dictionary<string, int> _tally = new(StringComparer.Ordinal);
    private readonly HashSet<string> _once = new(StringComparer.Ordinal);
    private DateTime _tallyStartedUtc;

    /// <summary>
    /// Creates the reporter. With no client (no app key in this build) it does nothing. <paramref name="allowed"/> is
    /// read on every event and every send: false (turned off, notice not shown yet, simulation) drops events.
    /// <paramref name="online"/> defaults to the operating system's view of the network. <paramref name="mirror"/>, when
    /// given, also receives every event that is allowed (Costas counts them in Sentry too), with or without a client.
    /// </summary>
    public UsageReporter(AptabaseClient? client, Func<bool> allowed, Func<DateTime> utcNow, Func<bool>? online = null,
        Action<string, IReadOnlyDictionary<string, object>?>? mirror = null)
    {
        _mirror = mirror;
        _client = client;
        _allowed = allowed;
        _utcNow = utcNow;
        _online = online ?? NetworkInterface.GetIsNetworkAvailable;
        _lastTouchedUtc = utcNow();
        _sessionId = AptabaseClient.NewSessionId(_lastTouchedUtc);
        _tallyStartedUtc = _lastTouchedUtc;
        _timer = new Timer(_ => _ = FlushAsync(_cts.Token));
    }

    /// <summary>True when this build can send at all (it was built with an Aptabase app key).</summary>
    public bool Available => _client is not null;

    /// <summary>True while statistics may be recorded (switched on, not simulating).</summary>
    public bool Allowed => _allowed();

    /// <summary>Events waiting to be sent.</summary>
    public int Queued => _queue.Count;

    /// <summary>Starts sending once a minute.</summary>
    public void Start()
    {
        if (_client is not null) _timer.Change(FlushInterval, FlushInterval);
    }

    /// <summary>Records an event. Cheap and safe from any thread; does nothing when statistics are off.</summary>
    public void Track(string name, IReadOnlyDictionary<string, object>? props = null)
    {
        if (!_allowed()) return;
        _mirror?.Invoke(name, props);
        if (_client is null) return;
        _queue.Enqueue(new UsageEvent(name, _utcNow(), props));
        while (_queue.Count > MaxQueued) _queue.TryDequeue(out _);
    }

    /// <summary>Records an event with one property.</summary>
    public void Track(string name, string key, object value) => Track(name, new Dictionary<string, object> { [key] = value });

    /// <summary>
    /// Records an event at most once in this run: later calls with the same <paramref name="onceKey"/> do nothing. Returns
    /// true when the event was recorded. Nothing is remembered while statistics are off.
    /// </summary>
    public bool TrackOnce(string onceKey, string name, IReadOnlyDictionary<string, object>? props = null)
    {
        if (!_allowed()) return false;
        lock (_once)
            if (!_once.Add(onceKey)) return false;
        Track(name, props);
        return true;
    }

    /// <summary>
    /// Counts something that happens often instead of sending it as its own event. Each of <paramref name="keys"/> (the
    /// event name when none are given) goes up by one in the tally sent as "usage_summary". The mirror still sees every
    /// occurrence as <paramref name="name"/> with <paramref name="props"/>, so first uses and crash-report counts are kept.
    /// </summary>
    public void Count(string name, IReadOnlyDictionary<string, object>? props, params string[] keys)
    {
        if (!_allowed()) return;
        _mirror?.Invoke(name, props);
        if (_client is null) return;
        lock (_tally)
        {
            if (_tally.Count == 0) _tallyStartedUtc = _utcNow();
            if (keys.Length == 0) Add(name);
            foreach (var k in keys) Add(k);
        }
    }

    /// <summary>Counts an event with no properties under its own name.</summary>
    public void Count(string name) => Count(name, null);

    /// <summary>The counts waiting for the next summary (a copy).</summary>
    public IReadOnlyDictionary<string, int> Tally
    {
        get
        {
            lock (_tally) return new Dictionary<string, int>(_tally, StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// A tally key made from parts: lower case, letters, digits and underscores only, at most <see cref="MaxKeyLength"/>
    /// characters, so Aptabase takes it and an odd value cannot make a long or strange key.
    /// </summary>
    public static string Key(params string[] parts)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var part in parts)
        {
            if (sb.Length > 0 && sb[^1] != '_') sb.Append('_');
            foreach (var c in part.ToLowerInvariant())
                if (c is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(c);
                else if (sb.Length > 0 && sb[^1] != '_') sb.Append('_');
        }
        var key = sb.ToString().Trim('_');
        if (key.Length > MaxKeyLength) key = key[..MaxKeyLength].TrimEnd('_');
        return key.Length == 0 ? "other" : key;
    }

    // Under the tally lock.
    private void Add(string raw)
    {
        var key = Key(raw);
        if (!_tally.ContainsKey(key) && _tally.Count >= MaxTallyKeys) key = "other";
        _tally[key] = _tally.GetValueOrDefault(key) + 1;
    }

    /// <summary>
    /// Queues the tally as one "usage_summary" event (the counts, plus "hours" it covers) and starts a new tally. Does
    /// nothing when nothing was counted. Called on the schedule and when the app closes.
    /// </summary>
    public void SendSummary()
    {
        Dictionary<string, object> props;
        var now = _utcNow();
        lock (_tally)
        {
            if (_tally.Count == 0) return;
            props = _tally.ToDictionary(kv => kv.Key, kv => (object)kv.Value, StringComparer.Ordinal);
            props["hours"] = Math.Round(Math.Max(0, (now - _tallyStartedUtc).TotalHours), 1);
            _tally.Clear();
            _tallyStartedUtc = now;
        }
        if (!_allowed() || _client is null) return;
        _queue.Enqueue(new UsageEvent(SummaryEvent, now, props));
        while (_queue.Count > MaxQueued) _queue.TryDequeue(out _);
    }

    /// <summary>
    /// Sends what is waiting, in order. Skipped while offline or backing off after a failure. Returns how many were sent.
    /// </summary>
    public async Task<int> FlushAsync(CancellationToken ct)
    {
        if (_client is null) return 0;
        if (!_allowed())
        {
            _queue.Clear();
            lock (_tally) _tally.Clear();
            return 0;
        }
        var now = _utcNow();
        bool due;
        lock (_tally) due = _tally.Count > 0 && now - _tallyStartedUtc >= SummaryInterval;
        if (due) SendSummary();
        if (_queue.IsEmpty || now < _nextTryUtc || !Online()) return 0;
        if (!await _sending.WaitAsync(0, ct).ConfigureAwait(false)) return 0;
        var sent = 0;
        try
        {
            while (_queue.TryPeek(out var e) && !ct.IsCancellationRequested)
            {
                if (_utcNow() - e.TimestampUtc > MaxAge)
                {
                    _queue.TryDequeue(out _);
                    continue;
                }
                await _client.SendAsync(e, SessionFor(e.TimestampUtc), ct).ConfigureAwait(false);
                _queue.TryDequeue(out _);
                sent++;
            }
            _backoff = FlushInterval;
            _nextTryUtc = DateTime.MinValue;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            // Unreachable or busy: keep the events and wait longer before the next try.
            _nextTryUtc = _utcNow() + _backoff;
            _backoff = TimeSpan.FromTicks(Math.Min(_backoff.Ticks * 2, MaxBackoff.Ticks));
        }
        finally
        {
            _sending.Release();
        }
        return sent;
    }

    private bool Online()
    {
        try
        {
            return _online();
        }
        catch (NetworkInformationException)
        {
            return false;
        }
    }

    // The session of the run, renewed after an hour without events so a long idle run counts as a new session.
    private string SessionFor(DateTime eventUtc)
    {
        if (eventUtc - _lastTouchedUtc >= SessionTimeout) _sessionId = AptabaseClient.NewSessionId(eventUtc);
        if (eventUtc > _lastTouchedUtc) _lastTouchedUtc = eventUtc;
        return _sessionId;
    }

    /// <summary>
    /// Stops the schedule, queues the last summary and makes one short last attempt to send what is waiting (only when online).
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _timer.DisposeAsync().ConfigureAwait(false);
        SendSummary();
        using (var last = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            try
            {
                await FlushAsync(last.Token).ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
            }
        }
        _cts.Cancel();
        _cts.Dispose();
        _sending.Dispose();
    }
}
