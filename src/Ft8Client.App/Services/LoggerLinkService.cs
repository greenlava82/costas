// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Net.Sockets;
using Ft8Client.Core.Services;
using Ft8Client.Data.Adif;
using Ft8Client.Data.Log;
using Ft8Client.Data.Settings;
using Ft8Client.Integrations.Loggers;
using Serilog;

using Ft8Client.App.Localization;

namespace Ft8Client.App.Services;

/// <summary>
/// Sends each logged contact to loggers that do not read WSJT-X UDP: one ADIF record over UDP (HRD Logbook, N1MM Logger+,
/// Log4OM) and N3FJP's TCP API. Contacts go out one at a time, in the order logged, off the
/// caller's thread. A failure never stops logging: it is logged, shown in the bottom bar ("Loggers") and can be put
/// right with the Log view's "Send to loggers again".
/// </summary>
public sealed class LoggerLinkService : IDisposable
{
    /// <summary>Sends one record to N3FJP: host, port, ADIF fields. Replaced in tests.</summary>
    public delegate Task N3fjpSend(string host, int port, string fields, CancellationToken ct);

    private readonly AppSettingsAccessor _settings;
    private readonly Action<ServiceStatus> _status;
    private readonly Func<DateTime> _utcNow;
    private readonly N3fjpSend _n3fjp;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _cts = new();
    private Task _tail = Task.CompletedTask;
    private AdifUdpSender? _udp;
    private (string Address, int Port) _udpTarget;
    private bool _disposed;

    /// <summary>Creates the service.</summary>
    /// <param name="settings">The settings (Settings › Other programs).</param>
    /// <param name="status">Receives the "Loggers" status for the bottom bar.</param>
    /// <param name="utcNow">The clock, for the status time.</param>
    /// <param name="n3fjp">Sends to N3FJP; <see cref="N3fjpClient.SendAsync"/> when null.</param>
    public LoggerLinkService(AppSettingsAccessor settings, Action<ServiceStatus> status, Func<DateTime>? utcNow = null, N3fjpSend? n3fjp = null)
    {
        _settings = settings;
        _status = status;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _n3fjp = n3fjp ?? ((host, port, fields, ct) => N3fjpClient.SendAsync(host, port, fields, null, ct));
        _settings.Changed += OnSettingsChanged;
    }

    /// <summary>True when ADIF over UDP or N3FJP is turned on.</summary>
    public bool AnyEnabled => _settings.Current.Loggers is { } o && (o.AdifUdpEnabled || o.N3fjpEnabled);

    /// <summary>Completes when every contact handed over so far has been sent (or has failed). For tests and shutdown.</summary>
    public Task Idle
    {
        get
        {
            lock (_gate) return _tail;
        }
    }

    /// <summary>Sends a logged contact to the loggers that are turned on. Returns at once.</summary>
    /// <param name="q">The contact as logged.</param>
    public void OnLogged(QsoRecord q)
    {
        ArgumentNullException.ThrowIfNull(q);
        if (AnyEnabled) _ = Enqueue(q);
    }

    /// <summary>
    /// Sends a contact from the log again (Log view, "Send to loggers again"). Returns one line for the operator, or null
    /// when neither ADIF over UDP nor N3FJP is turned on.
    /// </summary>
    /// <param name="q">The contact.</param>
    public async Task<string?> ResendAsync(QsoRecord q)
    {
        ArgumentNullException.ThrowIfNull(q);
        if (!AnyEnabled) return null;
        var results = await Enqueue(q).ConfigureAwait(false);
        return string.Join(" ", results);
    }

    // Chains the send after the ones before it, so loggers get contacts in the order they were logged.
    private Task<IReadOnlyList<string>> Enqueue(QsoRecord q)
    {
        lock (_gate)
        {
            if (_disposed) return Task.FromResult<IReadOnlyList<string>>([Loc.T("Costas is closing; nothing was sent.")]);
            var previous = _tail;
            var next = Task.Run(async () =>
            {
                await previous.ConfigureAwait(false);
                return await SendAsync(q).ConfigureAwait(false);
            });
            _tail = next;
            return next;
        }
    }

    private async Task<IReadOnlyList<string>> SendAsync(QsoRecord q)
    {
        var o = _settings.Current.Loggers;
        var fields = AdifWriter.Fields(AdifMapper.ToAdif(q));
        var lines = new List<string>();
        var failures = new List<string>();
        if (o.AdifUdpEnabled)
        {
            var where = $"{o.AdifUdpAddress.Trim()}:{o.AdifUdpPort}";
            try
            {
                Udp(o).Send(fields);
                lines.Add(Loc.F("Sent {0} to {1} as ADIF.", q.Call, where));
            }
            catch (Exception ex) when (ex is SocketException or ArgumentException or ObjectDisposedException)
            {
                Log.Warning("ADIF over UDP to {Where} failed: {Error}", where, ex.Message);
                failures.Add(Loc.F("ADIF to {0}: {1}", where, ex.Message));
                lines.Add(Loc.F("Sending {0} as ADIF to {1} failed: {2}", q.Call, where, ex.Message));
            }
        }
        if (o.N3fjpEnabled)
        {
            var where = $"{o.N3fjpHost.Trim()}:{o.N3fjpPort}";
            try
            {
                await _n3fjp(o.N3fjpHost, o.N3fjpPort, fields, _cts.Token).ConfigureAwait(false);
                lines.Add(Loc.F("Sent {0} to N3FJP.", q.Call));
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                lines.Add(Loc.T("Costas is closing; nothing was sent to N3FJP."));
                return lines;
            }
            catch (Exception ex) when (ex is SocketException or TimeoutException or IOException or ArgumentException)
            {
                var why = ex is SocketException { SocketErrorCode: SocketError.ConnectionRefused }
                    ? Loc.T("N3FJP is not running or its API is off (N3FJP Settings › Application Program Interface › TCP API Enabled)")
                    : ex.Message;
                Log.Warning("N3FJP at {Where} failed: {Error}", where, ex.Message);
                failures.Add(Loc.F("N3FJP: {0}", why));
                lines.Add(Loc.F("Sending {0} to N3FJP failed: {1}.", q.Call, why));
            }
        }
        _status(failures.Count == 0
            ? new ServiceStatus(ServiceHealth.Ok, Loc.F("Last contact ({0}) sent", q.Call), _utcNow())
            : new ServiceStatus(ServiceHealth.Down,
                Loc.F("{0} not sent. {1}. Use Send to loggers again in the Log view once it is fixed.", q.Call, string.Join("; ", failures)), _utcNow()));
        return lines;
    }

    private AdifUdpSender Udp(LoggerLinkOptions o)
    {
        var target = (o.AdifUdpAddress.Trim(), o.AdifUdpPort);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_udp is not null && _udpTarget == target) return _udp;
            _udp?.Dispose();
            _udp = null;
            _udpTarget = target;
            _udp = new AdifUdpSender(target.Item1, target.Item2);
            return _udp;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _udp?.Dispose();
            _udp = null;
        }
        _settings.Changed -= OnSettingsChanged;
        // Not disposed: a send still finishing reads its token.
        _cts.Cancel();
    }

    // Turning both off clears a failure from the bottom bar.
    private void OnSettingsChanged(AppSettings s)
    {
        if (!s.Loggers.AdifUdpEnabled && !s.Loggers.N3fjpEnabled) _status(new ServiceStatus(ServiceHealth.Off, Loc.T("Off"), _utcNow()));
    }
}
