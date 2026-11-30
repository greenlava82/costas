// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core.Services;
using Ft8Client.Core.Time;
using Ft8Client.Data.Adif;
using Ft8Client.Data.Log;

namespace Ft8Client.Integrations.HrdLog;

/// <summary>
/// Drains the HRDLog.net part of the persistent upload queue, one contact every 2 seconds at most. A refused callsign or
/// upload code holds every upload (nothing is sent again with the same callsign and code); a rejected record is dropped
/// with the reason; faults retry with back-off. A contact waits in the queue across restarts until it is stored.
/// </summary>
/// <param name="client">The HRDLog.net client.</param>
/// <param name="qsos">The log.</param>
/// <param name="queue">The upload queue.</param>
/// <param name="clock">The clock.</param>
/// <param name="delay">Waits between uploads; <see cref="Task.Delay(TimeSpan, CancellationToken)"/> when null.</param>
public sealed class HrdLogUploadService(HrdLogClient client, QsoRepository qsos, UploadQueueRepository queue, IClock clock,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    /// <summary>Persistent queue target.</summary>
    public const string Target = "hrdlog";

    /// <summary>Shortest time between two uploads.</summary>
    public static readonly TimeSpan Spacing = TimeSpan.FromSeconds(2);

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private readonly Backoff _backoff = Backoff.Network();
    private DateTime _lastRequest = DateTime.MinValue;
    private string? _refused;
    private string _refusedMessage = string.Empty;

    /// <summary>Visible service status after the last run.</summary>
    public ServiceStatus Status { get; private set; } = ServiceStatus.Off("HRDLog.net not set up");

    /// <summary>True while uploads wait because HRDLog.net refused this callsign and upload code.</summary>
    public bool Held { get; private set; }

    /// <summary>
    /// Uploads the due contacts of this profile and callsign, stopping at the first fault. Sends nothing while HRDLog.net's
    /// refusal of this callsign and code stands; a different callsign or code tries again.
    /// </summary>
    /// <param name="profileId">The station profile.</param>
    /// <param name="callsign">The HRDLog.net account callsign (the profile's callsign).</param>
    /// <param name="code">The upload code.</param>
    /// <param name="ct">Cancels the run.</param>
    /// <returns>How many contacts were stored.</returns>
    public async Task<int> ProcessDueAsync(string profileId, string callsign, string code, CancellationToken ct)
    {
        var login = Fingerprint(callsign, code);
        if (_refused is not null)
        {
            if (_refused == login)
            {
                Held = true;
                Status = new(ServiceHealth.Down, _refusedMessage, clock.UtcNow);
                return 0;
            }
            _refused = null;
        }
        Held = false;
        var done = 0;
        foreach (var item in queue.All().Where(i => i.Target == Target && i.NextTryUtc <= clock.UtcNow))
        {
            ct.ThrowIfCancellationRequested();
            var q = qsos.Get(item.QsoId);
            if (q is null)
            {
                queue.Remove(item.Id);
                continue;
            }
            if (q.ProfileId != profileId || !string.Equals(q.StationCallsign, callsign, StringComparison.OrdinalIgnoreCase)) continue;
            var wait = _lastRequest + Spacing - clock.UtcNow;
            if (wait > TimeSpan.Zero) await _delay(wait, ct).ConfigureAwait(false);
            _lastRequest = clock.UtcNow;
            var result = await client.UploadAsync(callsign, code, AdifMapper.ToAdif(q), ct).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case HrdLogOutcome.Stored:
                    queue.Remove(item.Id);
                    Status = new(ServiceHealth.Ok, $"Uploaded {q.Call} to HRDLog.net", clock.UtcNow);
                    done++;
                    continue;
                case HrdLogOutcome.Rejected:
                    queue.Remove(item.Id);
                    Status = new(ServiceHealth.Degraded, $"{q.Call}: {result.Message}", clock.UtcNow);
                    continue;
                case HrdLogOutcome.Refused:
                    _refused = login;
                    _refusedMessage = result.Message;
                    Held = true;
                    Status = new(ServiceHealth.Down, result.Message, clock.UtcNow);
                    return done;
                default:
                    queue.Retry(item.Id, result.Message, clock.UtcNow + _backoff.DelayFor(item.Attempts + 1));
                    Status = new(ServiceHealth.Degraded, result.Message, clock.UtcNow);
                    return done;
            }
        }
        return done;
    }

    // Changes whenever the callsign or code does, without keeping the code itself.
    private static string Fingerprint(string callsign, string code) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{callsign.ToUpperInvariant()}\n{code}")));
}
