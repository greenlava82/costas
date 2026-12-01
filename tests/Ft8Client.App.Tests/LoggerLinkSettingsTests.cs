// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Net;
using System.Net.Sockets;
using Avalonia.Headless;
using Ft8Client.App.ViewModels;
using Ft8Client.Data.Adif;
using Ft8Client.Data.Database;
using Ft8Client.Data.Log;
using Ft8Client.Data.Settings;
using Microsoft.Data.Sqlite;

namespace Ft8Client.App.Tests;

/// <summary>Settings › Other programs › ADIF over UDP and N3FJP, and the Log view's "Send to loggers again".</summary>
public class LoggerLinkSettingsTests
{
    private static readonly QsoRecord Contact = new()
    {
        Call = "K1ABC", Band = "20m", Mode = "FT8", QsoDateOn = new DateTime(2026, 11, 30, 21, 15, 0, DateTimeKind.Utc), StationCallsign = "W7LIT",
    };

    [Fact]
    public void LoggerLinkOptions_New_OffWithTheUsualPorts()
    {
        var o = new LoggerLinkOptions();
        o.AdifUdpEnabled.Should().BeFalse();
        o.N3fjpEnabled.Should().BeFalse();
        (o.AdifUdpAddress, o.AdifUdpPort, o.N3fjpHost, o.N3fjpPort).Should().Be(("127.0.0.1", 2333, "127.0.0.1", 1100));
    }

    [Fact]
    public void Fields_Record_TheRecordWithoutItsEnd()
    {
        var r = AdifMapper.ToAdif(Contact);
        AdifWriter.Record(r).Should().Be(AdifWriter.Fields(r) + "<eor>\n");
        AdifWriter.Fields(r).Should().Contain("<call:5>K1ABC").And.NotContain("<eor>");
    }

    [Fact]
    public Task Save_LoggerFields_StoredAndBadPortsFallBack() => WithHost(s => { }, (host, vm) =>
    {
        vm.AdifUdpEnabled.Should().BeFalse();
        vm.AdifUdpPort.Should().Be("2333");
        vm.N3fjpPort.Should().Be("1100");
        vm.AdifUdpEnabled = true;
        vm.AdifUdpAddress = " 192.168.1.5 ";
        vm.AdifUdpPort = "12060";
        vm.N3fjpEnabled = true;
        vm.N3fjpHost = "";
        vm.N3fjpPort = "port";
        vm.SaveCommand.Execute(null);

        var o = host.Settings.Current.Loggers;
        (o.AdifUdpEnabled, o.AdifUdpAddress, o.AdifUdpPort).Should().Be((true, "192.168.1.5", 12060));
        (o.N3fjpEnabled, o.N3fjpHost, o.N3fjpPort).Should().Be((true, "127.0.0.1", 1100), "a blank host or a port that is not a number goes back to the default");
        new SettingsViewModel(host).AdifUdpAddress.Should().Be("192.168.1.5");
    });

    [Fact]
    public Task ResendToLoggers_NothingSetUp_SaysWhereToTurnItOn() => WithHost(s => s.Udp.Enabled = false, (host, _) =>
    {
        host.ResendToLoggersAsync(Contact).GetAwaiter().GetResult()
            .Should().StartWith("Nothing is set up to receive logged contacts").And.Contain("Settings › Other programs");
    });

    [Fact]
    public Task ResendToLoggers_AdifUdpOnly_SendsAndSaysWhere() => WithHost(s => s.Udp.Enabled = false, (host, _) =>
    {
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)listener.Client.LocalEndPoint!).Port;
        host.Settings.Update(s =>
        {
            s.Loggers.AdifUdpEnabled = true;
            s.Loggers.AdifUdpPort = port;
        });

        var line = host.ResendToLoggersAsync(Contact).GetAwaiter().GetResult();

        line.Should().Be($"Sent K1ABC to 127.0.0.1:{port} as ADIF.", "WSJT-X UDP is off, so it is not mentioned");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        System.Text.Encoding.UTF8.GetString(listener.ReceiveAsync(cts.Token).AsTask().GetAwaiter().GetResult().Buffer).Should().Contain("<call:5>K1ABC");
    });

    private static async Task WithHost(Action<AppSettings> setup, Action<AppHost, SettingsViewModel> test)
    {
        var dir = Path.Combine(Path.GetTempPath(), "costas-loggerlinks-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        var settings = new AppSettings { SetupComplete = true };
        settings.Profile.Callsign = "N0CALL";
        settings.Profile.Grid = "DN40";
        settings.Updates.CheckEnabled = false;
        settings.PskReporter.FeedEnabled = false;
        settings.Usage.Enabled = false;
        settings.Dxpeditions.Enabled = false;
        setup(settings);
        new SettingsStore(Path.Combine(dir, "settings.json")).Save(settings);
        SqliteDatabase? database = null;
        try
        {
            await using var host = await AppHost.StartAsync(TestHost.Args(dir));
            database = host.Database;
            var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(LoggerLinkSettingsTests).Assembly);
            await session.DispatchThenStop(host, () => test(host, new SettingsViewModel(host)), CancellationToken.None);
        }
        finally
        {
            if (database is not null)
            {
                using var connection = database.Open();
                SqliteConnection.ClearPool(connection);
            }
            AppearanceTests.DeleteWhenSettled(dir);
        }
    }
}
