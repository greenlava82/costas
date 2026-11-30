// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Net;
using System.Net.Sockets;
using Ft8Client.App.Engine;
using Ft8Client.App.Services;
using Ft8Client.App.ViewModels;
using Ft8Client.Audio.Backends;
using Ft8Client.Core;
using Ft8Client.Core.Decoding;
using Ft8Client.Core.Services;
using Ft8Client.Core.Time;
using Ft8Client.Data.Database;
using Ft8Client.Data.Log;
using Ft8Client.Data.Reference;
using Ft8Client.Data.Secrets;
using Ft8Client.Data.Settings;
using Ft8Client.Integrations.HrdLog;
using Ft8Client.Rig;

namespace Ft8Client.App.Tests;

/// <summary>HRDLog.net uploads: the background service, its indicator and its settings.</summary>
public sealed class HrdLogServiceTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 30, 23, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "costas-hrdlog-" + Guid.NewGuid());

    public HrdLogServiceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class NoAudio : ISlotSource
    {
        public void BeginSlot(DateTime slotStartUtc, Mode mode)
        {
        }

        public void CancelSlot()
        {
        }

        public SlotAudio? Cutoff(DateTime slotStartUtc, Mode mode) => null;
    }

    private sealed class NoDecoder : IDecoder
    {
        public Task<DecodeResult> DecodeAsync(SlotAudio slot, DecodeContext ctx, CancellationToken ct) => throw new NotSupportedException();
    }

    // A stand-in for robot.hrdlog.net on a local port: answers every POST with the reply given and records the bodies.
    private sealed class FakeHrdLog : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _loop;
        public readonly List<string> Bodies = [];
        public string Reply = "<NewEntryResponse><insert>1</insert></NewEntryResponse>";

        public FakeHrdLog()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Url = new Uri($"http://127.0.0.1:{port}/NewEntry.aspx");
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();
            _loop = Task.Run(AcceptAsync);
        }

        public Uri Url { get; }

        private async Task AcceptAsync()
        {
            while (true)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }
                using (var reader = new StreamReader(ctx.Request.InputStream))
                {
                    var body = await reader.ReadToEndAsync();
                    lock (Bodies) Bodies.Add(body);
                }
                var bytes = System.Text.Encoding.UTF8.GetBytes(Reply);
                ctx.Response.ContentType = "text/xml";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        }

        public int Count
        {
            get
            {
                lock (Bodies) return Bodies.Count;
            }
        }

        public async ValueTask DisposeAsync()
        {
            // Stop wakes the accept loop; the listener is closed only after the loop has ended.
            _listener.Stop();
            await _loop;
            _listener.Close();
        }
    }

    private sealed record Station(HrdLogService Service, Session Session, AppSettingsAccessor Settings, InMemorySecretStore Secrets,
        QsoRepository Qsos, UploadQueueRepository Queue, Microsoft.Data.Sqlite.SqliteConnection KeepAlive);

    private Station Create(bool allowed, bool upload, string? code, Uri? url = null)
    {
        var clock = new ManualClock(Now);
        var freqs = ReferenceData.LoadFrequencies();
        var tx = new Transmitter(new SimulatedRig(clock), new NullAudioOutput { Now = () => clock.UtcNow }, clock, freqs);
        var session = new Session(new SessionConfig { MyCall = "W7LIT", MyGrid = "DN40", Band = "20m", Mode = Mode.Ft8 }, new NoDecoder(),
            new NoAudio(), tx, clock, ReferenceData.LoadCountries(), freqs);
        var s = new AppSettings();
        s.Profile.Callsign = "W7LIT";
        s.Profile.HrdLog.UploadOnComplete = upload;
        var settings = new AppSettingsAccessor(new SettingsStore(Path.Combine(_dir, "settings.json")), s);
        var secrets = new InMemorySecretStore();
        if (code is not null) secrets.Set(SecretNames.HrdLogCode(s.Profile.Id), code);
        var db = SqliteDatabase.InMemory(out var keepAlive);
        var qsos = new QsoRepository(db);
        var queue = new UploadQueueRepository(db);
        var service = new HrdLogService(session, settings, secrets, qsos, queue, clock, allowed, url, TimeSpan.FromMilliseconds(50));
        return new Station(service, session, settings, secrets, qsos, queue, keepAlive);
    }

    private static async Task<ServiceStatus> Until(Session session, Func<ServiceStatus, bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < until)
        {
            if (session.Snapshot.Services.TryGetValue(ServiceNames.HrdLog, out var st) && condition(st)) return st;
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        session.Snapshot.Services.TryGetValue(ServiceNames.HrdLog, out var last);
        throw new Xunit.Sdk.XunitException($"HRDLog status never matched; last: {last}");
    }

    [Fact]
    public async Task Run_Off_IndicatorOff()
    {
        var st = Create(allowed: true, upload: false, code: "abc");
        using var _ = st.KeepAlive;
        await using var service = st.Service;
        service.Start();

        (await Until(st.Session, s => s.Health == ServiceHealth.Off)).Message.Should().Be("HRDLog.net off");
    }

    [Fact]
    public async Task Run_Simulation_NeverUploads()
    {
        await using var server = new FakeHrdLog();
        var st = Create(allowed: false, upload: true, code: "abc", server.Url);
        using var _ = st.KeepAlive;
        var id = st.Qsos.Insert(new QsoRecord { ProfileId = st.Settings.Current.Profile.Id, StationCallsign = "W7LIT", Call = "K1ABC", Band = "20m", Mode = "FT8", QsoDateOn = Now });
        st.Queue.Enqueue(id, HrdLogUploadService.Target, Now);
        await using var service = st.Service;
        service.Start();

        (await Until(st.Session, s => s.Health == ServiceHealth.Off)).Message.Should().Contain("simulation");
        server.Count.Should().Be(0);
    }

    [Fact]
    public async Task Run_NoCode_IndicatorSaysWhereToSetIt()
    {
        var st = Create(allowed: true, upload: true, code: null);
        using var _ = st.KeepAlive;
        await using var service = st.Service;
        service.Start();

        (await Until(st.Session, s => s.Health == ServiceHealth.Down)).Message.Should().Be("Set the HRDLog.net upload code in Settings");
    }

    [Fact]
    public async Task Run_QueuedContact_UploadedAndIndicatorReady()
    {
        await using var server = new FakeHrdLog();
        var st = Create(allowed: true, upload: true, code: "abc123", server.Url);
        using var _ = st.KeepAlive;
        var id = st.Qsos.Insert(new QsoRecord { ProfileId = st.Settings.Current.Profile.Id, StationCallsign = "W7LIT", Call = "K1ABC", Band = "20m", Mode = "FT8", QsoDateOn = Now });
        st.Queue.Enqueue(id, HrdLogUploadService.Target, Now);
        await using var service = st.Service;
        service.Start();

        (await Until(st.Session, s => s.Health == ServiceHealth.Ok && s.Message == "HRDLog.net ready")).Should().NotBeNull();
        server.Count.Should().Be(1);
        server.Bodies[0].Should().Contain("Callsign=W7LIT").And.Contain("Code=abc123").And.Contain("ADIFData=");
        st.Queue.CountFor(HrdLogUploadService.Target).Should().Be(0);
    }

    [Fact]
    public async Task Run_CodeRefused_IndicatorDownAndContactKept()
    {
        await using var server = new FakeHrdLog { Reply = "<error>Unknown user</error>" };
        var st = Create(allowed: true, upload: true, code: "wrong", server.Url);
        using var _ = st.KeepAlive;
        var id = st.Qsos.Insert(new QsoRecord { ProfileId = st.Settings.Current.Profile.Id, StationCallsign = "W7LIT", Call = "K1ABC", Band = "20m", Mode = "FT8", QsoDateOn = Now });
        st.Queue.Enqueue(id, HrdLogUploadService.Target, Now);
        await using var service = st.Service;
        service.Start();

        (await Until(st.Session, s => s.Health == ServiceHealth.Down)).Message.Should().Contain("Unknown user").And.NotContain("wrong");
        st.Queue.CountFor(HrdLogUploadService.Target).Should().Be(1);
    }

    [Fact]
    public void ApplyProfiles_HrdLogUpload_Saved()
    {
        var s = new AppSettings();
        s.Profile.Callsign = "W7LIT";
        var d = new ProfileDraft { Id = s.Profile.Id, Name = s.Profile.Name, Callsign = "W7LIT", Grid = "DN40", Power = "100", HrdLogUpload = true, HrdLogCode = "abc" };

        SettingsViewModel.ApplyProfiles(s, [d], s.Profile.Id);

        s.Profile.HrdLog.UploadOnComplete.Should().BeTrue();
    }

    [Fact]
    public void SecretNames_All_IncludesTheHrdLogCode()
    {
        SecretNames.All(["home"]).Should().Contain(SecretNames.HrdLogCode("home"));
        SecretNames.HrdLogCode("home").Should().NotBe(SecretNames.HrdLogCode("portable"));
    }

    [Fact]
    public async Task Save_CodeAndUpload_CodeInTheCredentialStoreNotTheSettingsFile()
    {
        var dir = Path.Combine(_dir, "host");
        Directory.CreateDirectory(dir);
        var settings = new AppSettings { SetupComplete = true };
        settings.Profile.Callsign = "N0CALL";
        settings.Profile.Grid = "DN40";
        settings.Updates.CheckEnabled = false;
        settings.PskReporter.FeedEnabled = false;
        settings.Usage.Enabled = false;
        settings.Dxpeditions.Enabled = false;
        new SettingsStore(Path.Combine(dir, "settings.json")).Save(settings);
        SqliteDatabase? database = null;
        try
        {
            await using var host = await AppHost.StartAsync(TestHost.Args(dir));
            database = host.Database;
            var session = Avalonia.Headless.HeadlessUnitTestSession.GetOrStartForAssembly(typeof(HrdLogServiceTests).Assembly);
            await session.DispatchThenStop(host, () =>
            {
                var vm = new SettingsViewModel(host);
                vm.HrdLogCode.Should().BeEmpty();
                vm.HrdLogUploadOnComplete.Should().BeFalse();
                vm.HrdLogCode = " secret-code ";
                vm.HrdLogUploadOnComplete = true;
                vm.SaveCommand.Execute(null);

                vm.Message.Should().BeEmpty();
                host.Settings.Current.Profile.HrdLog.UploadOnComplete.Should().BeTrue();
                host.Secrets.Get(SecretNames.HrdLogCode(host.Settings.Current.Profile.Id)).Should().Be("secret-code");
                File.ReadAllText(Path.Combine(dir, "settings.json")).Should().NotContain("secret-code");
                var again = new SettingsViewModel(host);
                again.HrdLogCode.Should().Be("secret-code");
                again.HrdLogUploadOnComplete.Should().BeTrue();
            }, CancellationToken.None);
        }
        finally
        {
            if (database is not null)
            {
                using var connection = database.Open();
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
            }
            AppearanceTests.DeleteWhenSettled(dir);
        }
    }

    [Fact]
    public void HrdLogOptions_New_Off()
    {
        new AppSettings().Profile.HrdLog.UploadOnComplete.Should().BeFalse();
    }
}
