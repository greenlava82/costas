// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.App.Engine;
using Ft8Client.Core.Geo;
using Ft8Client.Core.Services;
using Ft8Client.Core.Time;
using Ft8Client.Data.Log;
using Ft8Client.Data.Secrets;
using Ft8Client.Integrations.Cloudlog;
using Ft8Client.Integrations.Net;
using Ft8Client.App.Localization;

namespace Ft8Client.App.Services;

/// <summary>
/// Optional uploads to the operator's own Wavelog or Cloudlog logbook (owner request 2026-11-07, from the Aurora
/// comparison). Contacts are queued when logged and sent in the background; simulation never reaches the site. A
/// Wavelog v2 token (<c>wl2_…</c>) is used with the v2 API, any other key with v1 (owner request 2026-11-18). With a
/// v2 token the station location's log can also be downloaded for worked-before (<see cref="WavelogSyncService"/>):
/// at start, when the profile or its Wavelog settings change, and every 15 minutes.
/// <paramref name="handler"/> replaces the network in tests.
/// </summary>
public sealed class CloudlogService(Session session, AppSettingsAccessor settings, ISecretStore secrets,
    QsoRepository qsos, UploadQueueRepository queue, SyncStateRepository syncState, CountryFile countries, IClock clock, bool uploadsAllowed,
    HttpMessageHandler? handler = null) : IAsyncDisposable
{
    // Test with a v2 token: what the token may do first (any token may ask), then its station locations if it may list
    // them. Sends no contact.
    internal static async Task<(string Message, IReadOnlyList<CloudlogStation> Stations)> TestV2Async(CloudlogClient client, Uri site, string key,
        bool upload, CancellationToken ct, bool download = false)
    {
        if (await client.TokenAsync(site, key, ct).ConfigureAwait(false) is not { } token)
            return (Loc.F("{0} did not accept that token (expired or revoked), or is not Wavelog 3.1 or later at that address.", site.Host), []);
        var rights = (token.CanRead, token.CanWrite) switch
        {
            (true, true) => Loc.T("can read and upload contacts"),
            (false, true) => Loc.T("can upload contacts"),
            (true, false) => Loc.T("can read contacts but not upload them"),
            _ => Loc.T("cannot read or upload contacts"),
        };
        var name = token.Name.Length > 0 ? Loc.F("Token \"{0}\"", token.Name) : Loc.T("The token");
        var message = Loc.F("{0} accepted the v2 token. {1} {2}", site.Host, name, rights)
            + (token.ExpiresAt is { } at ? Loc.F(", until {0:yyyy-MM-dd}.", at) : ".");
        if (upload && !token.CanWrite) message += Loc.T(" Uploads need the qso:write scope: add it to the token in Wavelog.");
        if (download && !token.CanRead) message += Loc.T(" Downloading needs the qso:read scope: add it to the token in Wavelog.");
        if (!token.CanListStations) return (message + Loc.T(" It cannot list station locations (no station:read scope): type the station id."), []);
        var stations = await client.StationsAsync(site, key, ct).ConfigureAwait(false);
        if (stations is null) return (message + Loc.T(" Listing the station locations failed: type the station id."), []);
        if (stations.Count == 0) return (message + Loc.T(" The account has no station locations yet."), []);
        return (message + (stations.Count == 1 ? Loc.T(" 1 station location: pick the one for this callsign.") : Loc.F(" {0} station locations: pick the one for this callsign.", stations.Count)), stations);
    }

    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    /// <summary>Starts the background worker.</summary>
    public void Start() => _loop ??= Task.Run(() => RunAsync(_cts.Token));

    /// <summary>
    /// Checks an address and key from Settings before they are saved: lists the account's station locations, or says
    /// what is wrong. Sends no contact.
    /// </summary>
    public async Task<(string Message, IReadOnlyList<CloudlogStation> Stations)> TestAsync(string url, string key, CancellationToken ct, bool upload = false,
        bool download = false)
    {
        if (!uploadsAllowed) return (Loc.T("Wavelog/Cloudlog is off in simulation."), []);
        if (CloudlogClient.SiteUrl(url) is not { } site) return (Loc.T("Enter your logbook's web address, such as https://log.example.com."), []);
        if (string.IsNullOrWhiteSpace(key)) return (Loc.T("Enter an API key from your logbook (Account › API keys, read and write)."), []);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        using var http = HttpFactory.Create(settings.Current.Profile.Callsign, handler);
        var client = new CloudlogClient(http);
        if (CloudlogClient.ApiFor(key) == WavelogApi.V2) return await TestV2Async(client, site, key.Trim(), upload, linked.Token, download).ConfigureAwait(false);
        var stations = await client.StationsAsync(site, key.Trim(), linked.Token).ConfigureAwait(false);
        if (stations is null) return (Loc.F("{0} did not accept that key, or has no Wavelog/Cloudlog API at that address.", site.Host), []);
        if (stations.Count == 0) return (Loc.F("{0} accepted the key, but the account has no station locations yet.", site.Host), []);
        return (stations.Count == 1 ? Loc.F("{0} accepted the key: 1 station location. Pick the one for this callsign.", site.Host) : Loc.F("{0} accepted the key: {1} station locations. Pick the one for this callsign.", site.Host, stations.Count), stations);
    }

    /// <summary>Raised after a Wavelog download changed the local log, so worked-before is rebuilt.</summary>
    public event Action? LogChanged;

    /// <summary>How often the Wavelog log is downloaded again (Wavelog asks not to be polled every minute).</summary>
    public static readonly TimeSpan DownloadEvery = TimeSpan.FromMinutes(15);

    // The download's own state: what it was last run for (a change of profile, site, station, token or switch downloads
    // at once), when it is next due, and its last result for the indicator.
    private string? _downloadFor;
    private DateTime _downloadDueUtc = DateTime.MinValue;
    private ServiceStatus? _downloadStatus;

    /// <summary>The Wavelog download's latest result, or null before the first (for tests and the indicator).</summary>
    internal ServiceStatus? DownloadStatus => _downloadStatus;

    // One pass at a time: the background loop and the Log view's "now" buttons share the queue and the cursor.
    private readonly SemaphoreSlim _pass = new(1, 1);

    /// <summary>When the Wavelog log was last downloaded without error, or null.</summary>
    public DateTime? LastDownloadUtc { get; private set; }

    /// <summary>
    /// What the Log view offers for the active profile: whether Wavelog/Cloudlog is set up at all, and whether its
    /// download (a v2 token with the switch on) and upload are on.
    /// </summary>
    public (bool Configured, bool CanDownload, bool CanUpload) LogState()
    {
        var p = settings.Current.Profile;
        var o = p.Cloudlog;
        var key = secrets.Get(SecretNames.CloudlogKey(p.Id));
        var set = uploadsAllowed && CloudlogClient.SiteUrl(o.Url) is not null && !string.IsNullOrWhiteSpace(key) && o.StationId.Trim().Length > 0;
        var download = set && o.DownloadForWorked && CloudlogClient.ApiFor(key) == WavelogApi.V2;
        var upload = set && o.UploadOnComplete;
        return (download || upload, download, upload);
    }

    /// <summary>Downloads what is new in the Wavelog log now (the Log view's button). Returns a line for the status.</summary>
    public async Task<string> DownloadNowAsync(CancellationToken ct)
    {
        var profile = settings.Current.Profile;
        var options = profile.Cloudlog;
        var key = secrets.Get(SecretNames.CloudlogKey(profile.Id))?.Trim();
        var site = CloudlogClient.SiteUrl(options.Url);
        var stationId = options.StationId.Trim();
        if (!uploadsAllowed) return Loc.T("Wavelog is not used in simulation.");
        if (!options.DownloadForWorked) return Loc.T("Downloading is off: tick Download my Wavelog log for worked-before in Settings › Logbooks › Wavelog / Cloudlog.");
        if (site is null || string.IsNullOrEmpty(key) || stationId.Length == 0) return Loc.T("Set the logbook address, API key and station in Settings.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        await _pass.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            _downloadDueUtc = DateTime.MinValue;
            await DownloadIfDueAsync(profile.Id, profile.Callsign, site, key, stationId, linked.Token).ConfigureAwait(false);
            if (_downloadStatus is { } s) session.SetService(ServiceNames.Cloudlog, s);
            return (_downloadStatus?.Message ?? Loc.T("Nothing downloaded")) + ".";
        }
        finally
        {
            _pass.Release();
        }
    }

    /// <summary>Sends the contacts waiting for Wavelog/Cloudlog now, without waiting for their retry time.</summary>
    public async Task<string> UploadNowAsync(CancellationToken ct)
    {
        var profile = settings.Current.Profile;
        var options = profile.Cloudlog;
        var key = secrets.Get(SecretNames.CloudlogKey(profile.Id))?.Trim();
        var site = CloudlogClient.SiteUrl(options.Url);
        var stationId = options.StationId.Trim();
        if (!uploadsAllowed) return Loc.T("Wavelog/Cloudlog is not used in simulation.");
        if (!options.UploadOnComplete) return Loc.T("Uploading is off: tick Upload each new contact in Settings › Logbooks › Wavelog / Cloudlog.");
        if (site is null || string.IsNullOrEmpty(key) || stationId.Length == 0) return Loc.T("Set the logbook address, API key and station in Settings.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        await _pass.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            queue.RetryNow(CloudlogUploadService.Target, clock.UtcNow);
            using var http = HttpFactory.Create(profile.Callsign, handler);
            var worker = new CloudlogUploadService(new CloudlogClient(http), qsos, queue, clock);
            var sent = await worker.ProcessDueAsync(profile.Id, profile.Callsign, site, key, stationId, linked.Token).ConfigureAwait(false);
            if (worker.Status.Health != ServiceHealth.Off) session.SetService(ServiceNames.Cloudlog, worker.Status);
            if (worker.Status.Health is ServiceHealth.Down or ServiceHealth.Degraded) return worker.Status.Message + ".";
            return sent == 0 ? Loc.F("Nothing is waiting to upload to {0}.", site.Host) : sent == 1 ? Loc.F("Uploaded 1 contact to {0}.", site.Host) : Loc.F("Uploaded {0} contacts to {1}.", sent, site.Host);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Never log the exception: a request carries the API key.
            return Loc.T("The upload failed; it will be tried again.");
        }
        finally
        {
            _pass.Release();
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await _pass.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    await RunOnceAsync(ct).ConfigureAwait(false);
                }
                finally
                {
                    _pass.Release();
                }
                await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>One pass of the worker: uploads what is due, then downloads the Wavelog log when that is due.</summary>
    internal async Task RunOnceAsync(CancellationToken ct)
    {
        var profile = settings.Current.Profile;
        var options = profile.Cloudlog;
        var key = secrets.Get(SecretNames.CloudlogKey(profile.Id))?.Trim();
        var site = CloudlogClient.SiteUrl(options.Url);
        var stationId = options.StationId.Trim();
        if (!uploadsAllowed || (!options.UploadOnComplete && !options.DownloadForWorked))
        {
            _downloadFor = null;
            session.SetService(ServiceNames.Cloudlog, ServiceStatus.Off(uploadsAllowed ? Loc.T("Wavelog/Cloudlog off") : Loc.T("Wavelog/Cloudlog off in simulation")));
            return;
        }
        if (site is null || string.IsNullOrEmpty(key) || stationId.Length == 0)
        {
            session.SetService(ServiceNames.Cloudlog, new(ServiceHealth.Down, Loc.T("Set the logbook address, API key and station in Settings"), clock.UtcNow));
            return;
        }
        ServiceStatus? upload = null;
        if (options.UploadOnComplete)
        {
            try
            {
                using var http = HttpFactory.Create(profile.Callsign, handler);
                var worker = new CloudlogUploadService(new CloudlogClient(http), qsos, queue, clock);
                await worker.ProcessDueAsync(profile.Id, profile.Callsign, site, key, stationId, ct).ConfigureAwait(false);
                upload = worker.Status.Health != ServiceHealth.Off ? worker.Status
                    : queue.All().Any(i => i.Target == CloudlogUploadService.Target && qsos.Get(i.QsoId)?.ProfileId == profile.Id)
                        ? new(ServiceHealth.Degraded, Loc.T("Wavelog/Cloudlog waiting to retry"), clock.UtcNow)
                        : new(ServiceHealth.Ok, Loc.F("{0} ready", site.Host), clock.UtcNow);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                // Never log the exception: a request carries the API key.
                upload = new(ServiceHealth.Degraded, Loc.T("Wavelog/Cloudlog upload failed; waiting to retry"), clock.UtcNow);
            }
        }
        if (options.DownloadForWorked) await DownloadIfDueAsync(profile.Id, profile.Callsign, site, key, stationId, ct).ConfigureAwait(false);
        else _downloadFor = null;
        var download = options.DownloadForWorked ? _downloadStatus : null;
        // An upload problem is shown first; otherwise the download's latest news, or the upload's "ready".
        var shown = upload is { Health: not ServiceHealth.Ok } ? upload : download ?? upload;
        if (shown is not null) session.SetService(ServiceNames.Cloudlog, shown);
    }

    private async Task DownloadIfDueAsync(string profileId, string callsign, Uri site, string key, string stationId, CancellationToken ct)
    {
        var forWhat = $"{profileId}|{site.AbsoluteUri}|{stationId}|{key.GetHashCode(StringComparison.Ordinal)}";
        if (forWhat != _downloadFor)
        {
            _downloadFor = forWhat;
            _downloadDueUtc = DateTime.MinValue;
            _downloadStatus = null;
        }
        if (clock.UtcNow < _downloadDueUtc) return;
        if (CloudlogClient.ApiFor(key) != WavelogApi.V2)
        {
            _downloadStatus = new(ServiceHealth.Down, Loc.T("Downloading the Wavelog log needs a Wavelog v2 token (it starts wl2_)"), clock.UtcNow);
            _downloadDueUtc = clock.UtcNow + CloudlogUploadService.PermanentRetry;
            return;
        }
        try
        {
            using var http = HttpFactory.Create(callsign, handler);
            var sync = new WavelogSyncService(new CloudlogClient(http), qsos, queue, syncState, countries, clock);
            var r = await sync.SyncAsync(profileId, callsign, site, key, stationId, ct).ConfigureAwait(false);
            if (r.Changed) LogChanged?.Invoke();
            if (r.Error is null)
            {
                _downloadStatus = new(ServiceHealth.Ok,
                    r.Full ? (r.Fetched == 1 ? Loc.F("Downloaded 1 contact from {0}", site.Host) : Loc.F("Downloaded {0:N0} contacts from {1}", r.Fetched, site.Host))
                    : r.Inserted == 1 ? Loc.F("1 new contact from {0}", site.Host)
                    : r.Inserted > 0 ? Loc.F("{0:N0} new contacts from {1}", r.Inserted, site.Host)
                    : Loc.F("{0} log up to date", site.Host), clock.UtcNow);
                _downloadDueUtc = clock.UtcNow + DownloadEvery;
                LastDownloadUtc = clock.UtcNow;
            }
            else
            {
                _downloadStatus = new(r.Permanent ? ServiceHealth.Down : ServiceHealth.Degraded, r.Error, clock.UtcNow);
                var wait = r.Permanent ? CloudlogUploadService.PermanentRetry : TimeSpan.FromMinutes(5);
                if (r.RetryAfter is { } asked && asked > wait) wait = asked;
                _downloadDueUtc = clock.UtcNow + wait;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // Never log the exception: a request carries the API key.
            _downloadStatus = new(ServiceHealth.Degraded, Loc.T("Wavelog download failed; waiting to retry"), clock.UtcNow);
            _downloadDueUtc = clock.UtcNow + TimeSpan.FromMinutes(5);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        if (_loop is not null) await _loop.ConfigureAwait(false);
        _cts.Dispose();
        _pass.Dispose();
    }
}
