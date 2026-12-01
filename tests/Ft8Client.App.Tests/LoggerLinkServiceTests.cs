// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Net;
using System.Net.Sockets;
using System.Text;
using Ft8Client.App.Services;
using Ft8Client.Core.Services;
using Ft8Client.Data.Log;
using Ft8Client.Data.Settings;

namespace Ft8Client.App.Tests;

/// <summary>Logged contacts sent to loggers as ADIF over UDP and through N3FJP's API.</summary>
public sealed class LoggerLinkServiceTests : IDisposable
{
    private static readonly DateTime On = new(2026, 11, 30, 21, 15, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "costas-loggers-" + Guid.NewGuid());
    private readonly List<ServiceStatus> _statuses = [];
    private readonly List<(string Host, int Port, string Fields)> _n3fjp = [];
    private Func<string, Task>? _n3fjpResult;

    public LoggerLinkServiceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private static QsoRecord Qso(string call) => new()
    {
        Call = call, Band = "20m", Mode = "FT8", FreqHz = 14_075_500, QsoDateOn = On, QsoDateOff = On.AddMinutes(1),
        RstSent = "-10", RstRcvd = "-12", StationCallsign = "W7LIT",
    };

    private (LoggerLinkService Service, AppSettingsAccessor Settings) Create(Action<LoggerLinkOptions> setup)
    {
        var s = new AppSettings();
        setup(s.Loggers);
        var settings = new AppSettingsAccessor(new SettingsStore(Path.Combine(_dir, "settings.json")), s);
        var service = new LoggerLinkService(settings, st =>
        {
            lock (_statuses) _statuses.Add(st);
        }, () => On, (host, port, fields, ct) =>
        {
            lock (_n3fjp) _n3fjp.Add((host, port, fields));
            return _n3fjpResult?.Invoke(fields) ?? Task.CompletedTask;
        });
        return (service, settings);
    }

    private static (UdpClient Listener, int Port) Listen()
    {
        var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return (listener, ((IPEndPoint)listener.Client.LocalEndPoint!).Port);
    }

    private static async Task<string> Receive(UdpClient listener)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return Encoding.UTF8.GetString((await listener.ReceiveAsync(cts.Token)).Buffer);
    }

    [Fact]
    public async Task OnLogged_BothOff_SendsNothingAndSetsNoStatus()
    {
        var (service, _) = Create(_ => { });
        using var _ = service;

        service.OnLogged(Qso("K1ABC"));
        await service.Idle;

        service.AnyEnabled.Should().BeFalse();
        _n3fjp.Should().BeEmpty();
        _statuses.Should().BeEmpty();
        (await service.ResendAsync(Qso("K1ABC"))).Should().BeNull();
    }

    [Fact]
    public async Task OnLogged_AdifUdpOn_LoggerGetsOneRecord()
    {
        var (listener, port) = Listen();
        using var __ = listener;
        var (service, _) = Create(o =>
        {
            o.AdifUdpEnabled = true;
            o.AdifUdpPort = port;
        });
        using var _ = service;

        service.OnLogged(Qso("K1ABC"));

        var datagram = await Receive(listener);
        datagram.Should().StartWith("<").And.EndWith(" <eor>").And.Contain("<call:5>K1ABC").And.Contain("<band:3>20m")
            .And.Contain("<mode:3>FT8").And.Contain("<qso_date:8>20261130").And.NotContain("<eoh>", "no ADIF header, as WSJT-X sends it")
            .And.NotContain("\n");
        await service.Idle;
        _statuses.Last().Health.Should().Be(ServiceHealth.Ok);
        _n3fjp.Should().BeEmpty("N3FJP is off");
    }

    [Fact]
    public async Task OnLogged_N3fjpOn_SendsTheRecordToItsHostAndPort()
    {
        var (service, _) = Create(o =>
        {
            o.N3fjpEnabled = true;
            o.N3fjpHost = "192.168.1.20";
            o.N3fjpPort = 1234;
        });
        using var _ = service;

        service.OnLogged(Qso("JA1QRS"));
        await service.Idle;

        _n3fjp.Should().ContainSingle();
        _n3fjp[0].Host.Should().Be("192.168.1.20");
        _n3fjp[0].Port.Should().Be(1234);
        _n3fjp[0].Fields.Should().Contain("<call:6>JA1QRS").And.NotContain("<eor>", "the client adds <EOR> inside the command");
        _statuses.Single().Should().Be(new ServiceStatus(ServiceHealth.Ok, "Last contact (JA1QRS) sent", On));
    }

    [Fact]
    public async Task OnLogged_N3fjpNotRunning_StatusDownSaysHowToFixAndResend()
    {
        _n3fjpResult = _ => Task.FromException(new SocketException((int)SocketError.ConnectionRefused));
        var (service, _) = Create(o => o.N3fjpEnabled = true);
        using var _ = service;

        service.OnLogged(Qso("K1ABC"));
        await service.Idle;

        var status = _statuses.Single();
        status.Health.Should().Be(ServiceHealth.Down);
        status.Message.Should().Contain("K1ABC not sent").And.Contain("TCP API Enabled").And.Contain("Send to loggers again");
    }

    [Fact]
    public async Task ResendAsync_N3fjpTimesOut_SaysSoAndAdifStillGoes()
    {
        var (listener, port) = Listen();
        using var __ = listener;
        _n3fjpResult = _ => Task.FromException(new TimeoutException("N3FJP at 127.0.0.1:1100 did not answer within 5 s."));
        var (service, _) = Create(o =>
        {
            o.AdifUdpEnabled = true;
            o.AdifUdpPort = port;
            o.N3fjpEnabled = true;
        });
        using var _ = service;

        var line = await service.ResendAsync(Qso("K1ABC"));

        line.Should().Contain($"Sent K1ABC to 127.0.0.1:{port} as ADIF.").And.Contain("Sending K1ABC to N3FJP failed: N3FJP at 127.0.0.1:1100 did not answer");
        (await Receive(listener)).Should().Contain("<call:5>K1ABC");
        _statuses.Last().Health.Should().Be(ServiceHealth.Down);
    }

    [Fact]
    public async Task OnLogged_BadAdifAddress_StatusDownAndN3fjpStillSent()
    {
        var (service, _) = Create(o =>
        {
            o.AdifUdpEnabled = true;
            o.AdifUdpAddress = "no-such-host.invalid";
            o.N3fjpEnabled = true;
        });
        using var _ = service;

        service.OnLogged(Qso("K1ABC"));
        await service.Idle;

        _n3fjp.Should().ContainSingle();
        var status = _statuses.Single();
        status.Health.Should().Be(ServiceHealth.Down);
        status.Message.Should().Contain("ADIF to no-such-host.invalid:2333");
    }

    [Fact]
    public async Task OnLogged_SeveralContacts_SentInTheOrderLogged()
    {
        var gate = new TaskCompletionSource();
        _n3fjpResult = fields => fields.Contains("FIRST", StringComparison.Ordinal) ? gate.Task : Task.CompletedTask;
        var (service, _) = Create(o => o.N3fjpEnabled = true);
        using var _ = service;

        service.OnLogged(Qso("FIRST"));
        service.OnLogged(Qso("SECOND"));
        service.OnLogged(Qso("THIRD"));
        var until = DateTime.UtcNow.AddSeconds(10);
        while (_n3fjp.Count == 0 && DateTime.UtcNow < until) await Task.Delay(10, TestContext.Current.CancellationToken);
        _n3fjp.Should().ContainSingle("the second waits until the first is done");
        gate.SetResult();
        await service.Idle;

        _n3fjp.Select(n => n.Fields.Contains("FIRST") ? 1 : n.Fields.Contains("SECOND") ? 2 : 3).Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task SettingsChanged_BothTurnedOff_ClearsAFailureFromTheBottomBar()
    {
        _n3fjpResult = _ => Task.FromException(new SocketException((int)SocketError.ConnectionRefused));
        var (service, settings) = Create(o => o.N3fjpEnabled = true);
        using var _ = service;
        service.OnLogged(Qso("K1ABC"));
        await service.Idle;

        settings.Update(s => s.Loggers.N3fjpEnabled = false);

        _statuses.Last().Health.Should().Be(ServiceHealth.Off);
    }

    [Fact]
    public async Task OnLogged_AdifPortChanged_FollowsTheNewPort()
    {
        var (first, firstPort) = Listen();
        var (second, secondPort) = Listen();
        using var a = first;
        using var b = second;
        var (service, settings) = Create(o =>
        {
            o.AdifUdpEnabled = true;
            o.AdifUdpPort = firstPort;
        });
        using var _ = service;
        service.OnLogged(Qso("K1ABC"));
        (await Receive(first)).Should().Contain("K1ABC");

        settings.Update(s => s.Loggers.AdifUdpPort = secondPort);
        service.OnLogged(Qso("JA1QRS"));

        (await Receive(second)).Should().Contain("JA1QRS");
    }

    [Fact]
    public async Task ResendAsync_AfterDispose_SaysNothingWasSent()
    {
        var (service, _) = Create(o => o.N3fjpEnabled = true);
        service.Dispose();

        (await service.ResendAsync(Qso("K1ABC"))).Should().Contain("closing");
        _n3fjp.Should().BeEmpty();
        service.Dispose();
    }
}
