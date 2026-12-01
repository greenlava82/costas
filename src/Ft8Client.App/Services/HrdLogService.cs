// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.App.Engine;
using Ft8Client.Core.Services;
using Ft8Client.Core.Time;
using Ft8Client.Data.Log;
using Ft8Client.Data.Secrets;
using Ft8Client.Integrations.HrdLog;
using Ft8Client.Integrations.Net;

using Ft8Client.App.Localization;

namespace Ft8Client.App.Services;

/// <summary>Runs HRDLog.net uploads for the active profile and keeps the HRDLog indicator current.</summary>
/// <param name="session">The session, for the indicator.</param>
/// <param name="settings">The settings.</param>
/// <param name="secrets">The credential store holding the upload code.</param>
/// <param name="qsos">The log.</param>
/// <param name="queue">The upload queue.</param>
/// <param name="clock">The clock.</param>
/// <param name="uploadsAllowed">False in simulation: nothing is sent.</param>
/// <param name="url">The upload address; HRDLog.net's when null (tests use a local server).</param>
/// <param name="pause">How long to wait between runs; 5 s when null.</param>
public sealed class HrdLogService(Session session, AppSettingsAccessor settings, ISecretStore secrets,
    QsoRepository qsos, UploadQueueRepository queue, IClock clock, bool uploadsAllowed, Uri? url = null, TimeSpan? pause = null) : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private HrdLogUploadService? _worker;
    private HttpClient? _http;
    private string? _httpCall;

    /// <summary>Starts the background worker.</summary>
    public void Start() => _loop ??= Task.Run(() => LoopSupervisor.RunAsync("HRDLog upload", () => RunAsync(_cts.Token), _cts.Token));

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var profile = settings.Current.Profile;
                var code = secrets.Get(SecretNames.HrdLogCode(profile.Id));
                if (!uploadsAllowed || !profile.HrdLog.UploadOnComplete)
                    session.SetService(ServiceNames.HrdLog, ServiceStatus.Off(uploadsAllowed ? Loc.T("HRDLog.net off") : Loc.T("HRDLog.net off in simulation")));
                else if (string.IsNullOrWhiteSpace(code))
                    session.SetService(ServiceNames.HrdLog, new(ServiceHealth.Down, Loc.T("Set the HRDLog.net upload code in Settings"), clock.UtcNow));
                else
                {
                    try
                    {
                        // One client for the run, so the worker keeps its pacing; a new callsign (User-Agent) starts afresh.
                        if (_http is null || _httpCall != profile.Callsign)
                        {
                            _http?.Dispose();
                            _http = HttpFactory.Create(profile.Callsign);
                            _httpCall = profile.Callsign;
                            _worker = new HrdLogUploadService(new HrdLogClient(_http, url), qsos, queue, clock);
                        }
                        await _worker!.ProcessDueAsync(profile.Id, profile.Callsign, code.Trim(), ct).ConfigureAwait(false);
                        var waiting = queue.All().Any(i => i.Target == HrdLogUploadService.Target && qsos.Get(i.QsoId)?.ProfileId == profile.Id);
                        session.SetService(ServiceNames.HrdLog, _worker.Held || _worker.Status.Health is ServiceHealth.Down or ServiceHealth.Degraded
                            ? _worker.Status
                            : new(ServiceHealth.Ok, waiting ? Loc.T("HRDLog.net waiting to retry") : Loc.T("HRDLog.net ready"), clock.UtcNow));
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception)
                    {
                        // Never log the exception: a request carries the upload code.
                        session.SetService(ServiceNames.HrdLog, new(ServiceHealth.Degraded, Loc.T("HRDLog.net upload failed; waiting to retry"), clock.UtcNow));
                    }
                }
                await Task.Delay(pause ?? TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        if (_loop is not null) await _loop.ConfigureAwait(false);
        _http?.Dispose();
        _cts.Dispose();
    }
}
