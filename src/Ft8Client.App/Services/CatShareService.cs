// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Net.Sockets;
using Ft8Client.Data.Settings;
using Ft8Client.Rig;
using Ft8Client.Rig.Share;
using Serilog;

using Ft8Client.App.Localization;

namespace Ft8Client.App.Services;

/// <summary>
/// Runs the read-only shared CAT port (Settings › Other programs › Share the radio) to match the settings: starts it
/// when turned on, moves it when the port or network choice changes, stops it when turned off. Programs read the radio
/// through Costas's own rigctld and can never key it (<see cref="CatShareServer"/>).
/// </summary>
public sealed class CatShareService : IAsyncDisposable
{
    private readonly AppSettingsAccessor? _settings;
    private readonly Func<IRig> _rig;
    private readonly SemaphoreSlim _apply = new(1, 1);
    private CatShareServer? _server;
    private (int Port, bool Lan)? _running;
    private string? _problem;
    private bool _disposed;
    private Task _last = Task.CompletedTask;

    /// <summary>Creates the service. <paramref name="rig"/> gives the radio Costas holds now.</summary>
    /// <param name="settings">Settings to follow once <see cref="Start"/> is called, or null for tests that call
    /// <see cref="ApplyAsync"/> themselves.</param>
    /// <param name="rig">The radio now; only a radio run through Costas's own rigctld can be shared.</param>
    public CatShareService(AppSettingsAccessor? settings, Func<IRig> rig)
    {
        ArgumentNullException.ThrowIfNull(rig);
        _settings = settings;
        _rig = rig;
    }

    /// <summary>Raised when <see cref="Status"/> may have changed, from any thread.</summary>
    public event Action? StatusChanged;

    /// <summary>True while the port is open.</summary>
    public bool Running => _server is not null;

    /// <summary>The port in use while running (the real one when the settings ask for port 0 in tests).</summary>
    public int? Port => _server?.Port;

    /// <summary>Programs connected now.</summary>
    public int Clients => _server?.Clients ?? 0;

    /// <summary>The latest settings change has been applied.</summary>
    public Task Idle => _last;

    /// <summary>One line for Settings: off, sharing (and how many programs), waiting for the radio, or why it could not start.</summary>
    public string Status
    {
        get
        {
            if (_problem is not null) return _problem;
            if (_server is not { } server || _running is not { } r) return Loc.T("Off.");
            var where = r.Lan ? Loc.T("this computer and your local network") : Loc.T("this computer only");
            if ((_rig() as RigctldRig)?.ListenPort is null)
                return Loc.F("Port {0} is open ({1}), but there is nothing to share yet: Costas is not controlling a radio through Hamlib right now.", server.Port, where);
            var n = server.Clients;
            var who = n switch { 0 => Loc.T("No programs connected."), 1 => Loc.T("1 program connected."), _ => Loc.F("{0} programs connected.", n) };
            return Loc.F("Sharing on port {0} ({1}). {2}", server.Port, where, who);
        }
    }

    /// <summary>Follows the settings from now on.</summary>
    public void Start()
    {
        if (_settings is null) throw new InvalidOperationException("No settings to follow.");
        _settings.Changed += OnSettingsChanged;
        OnSettingsChanged(_settings.Current);
    }

    /// <summary>The radio was replaced: the status line may change.</summary>
    public void RadioChanged() => StatusChanged?.Invoke();

    /// <summary>Opens, moves or closes the port to match <paramref name="options"/>.</summary>
    public async Task ApplyAsync(CatShareOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var enabled = options.Enabled;
        var port = Math.Clamp(options.Port, 0, 65535);
        var lan = options.AllowLan;
        await _apply.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            if (enabled && _server is not null && _running == (port, lan)) return;
            if (!enabled && _server is null && _problem is null) return;
            await StopServerAsync().ConfigureAwait(false);
            _problem = null;
            if (enabled)
            {
                var server = new CatShareServer(() => (_rig() as RigctldRig)?.ListenPort, () => (_rig() as RigctldRig)?.Trace);
                try
                {
                    server.Start(lan, port);
                    server.ClientsChanged += OnClientsChanged;
                    _server = server;
                    _running = (port, lan);
                    Log.Information("Sharing the radio read-only on port {Port} ({Where})", server.Port, lan ? "local network" : "this computer");
                }
                catch (SocketException ex)
                {
                    await server.DisposeAsync().ConfigureAwait(false);
                    _problem = ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied
                        ? Loc.F("Port {0} is already in use by another program (another rigctld, or a second copy of Costas). Choose another port, or close that program.", port)
                        : Loc.F("Could not open port {0}: {1}", port, ex.Message);
                    Log.Warning("Radio sharing could not open port {Port}: {Error}", port, ex.Message);
                }
            }
        }
        finally
        {
            _apply.Release();
        }
        StatusChanged?.Invoke();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_settings is not null) _settings.Changed -= OnSettingsChanged;
        await _apply.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
            await StopServerAsync().ConfigureAwait(false);
        }
        finally
        {
            _apply.Release();
        }
    }

    private void OnSettingsChanged(AppSettings s)
    {
        var o = s.CatShare;
        var copy = new CatShareOptions { Enabled = o.Enabled, Port = o.Port, AllowLan = o.AllowLan };
        _last = _last.ContinueWith(_ => ApplyAsync(copy), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
    }

    private void OnClientsChanged(object? sender, EventArgs e) => StatusChanged?.Invoke();

    private async Task StopServerAsync()
    {
        if (_server is not { } server) return;
        server.ClientsChanged -= OnClientsChanged;
        _server = null;
        _running = null;
        await server.DisposeAsync().ConfigureAwait(false);
    }
}
