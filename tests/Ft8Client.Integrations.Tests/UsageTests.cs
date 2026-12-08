// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.
using System.Net;
using System.Text.Json;
using Ft8Client.Integrations.Usage;

namespace Ft8Client.Integrations.Tests;

public class UsageTests
{
    private const string Key = "A-US-1234567890";

    private sealed class FakeAptabase(HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<(Uri Uri, string? Key, string Body)> Requests { get; } = [];

        public HttpStatusCode Status { get; set; } = status;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var key = request.Headers.TryGetValues("App-Key", out var v) ? v.Single() : null;
            Requests.Add((request.RequestUri!, key, await request.Content!.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(Status);
        }
    }

    private sealed class Rig
    {
        public FakeAptabase Server { get; } = new();
        public bool Allowed { get; set; } = true;
        public bool Online { get; set; } = true;
        public DateTime Now { get; set; } = new(2026, 10, 15, 12, 0, 0, DateTimeKind.Utc);
        public UsageReporter Reporter { get; }
        public List<string> Mirrored { get; } = [];

        public Rig(bool withClient = true)
        {
            var client = withClient ? new AptabaseClient(new HttpClient(Server), Key) : null;
            Reporter = new UsageReporter(client, () => Allowed, () => Now, () => Online, (name, _) => Mirrored.Add(name));
        }
    }

    [Fact]
    public void Track_Allowed_AlsoGoesToTheMirrorWithOrWithoutAClient()
    {
        var rig = new Rig(withClient: false);
        rig.Reporter.Track("view_opened", "view", "Log");
        rig.Allowed = false;
        rig.Reporter.Track("band_changed");
        rig.Mirrored.Should().Equal("view_opened");
        rig.Reporter.Queued.Should().Be(0);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("A-US-1234567890", "https://us.aptabase.com/")]
    [InlineData("A-EU-1234567890", "https://eu.aptabase.com/")]
    [InlineData("A-SH-1234567890", null)]
    [InlineData("A-US", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void HostFor_AppKey_RegionHostOrNull(string? key, string? host) =>
        (AptabaseClient.HostFor(key)?.ToString()).Should().Be(host);

    [Fact]
    public void Body_Event_CarriesNameSessionAndPropsOnly()
    {
        var e = new UsageEvent("contact_logged", new DateTime(2026, 10, 15, 1, 2, 3, DateTimeKind.Utc),
            new Dictionary<string, object> { ["band"] = "20m", ["count"] = 3 });
        using var doc = JsonDocument.Parse(AptabaseClient.Body(e, "123"));
        var root = doc.RootElement;
        root.GetProperty("eventName").GetString().Should().Be("contact_logged");
        root.GetProperty("sessionId").GetString().Should().Be("123");
        root.GetProperty("timestamp").GetString().Should().StartWith("2026-10-15T01:02:03");
        root.GetProperty("props").GetProperty("band").GetString().Should().Be("20m");
        root.GetProperty("props").GetProperty("count").GetInt32().Should().Be(3);
        root.GetProperty("systemProps").GetProperty("sdkVersion").GetString()!.Length.Should().BeLessThanOrEqualTo(40);
    }

    [Fact]
    public async Task FlushAsync_Online_SendsInOrderWithKeyAndEmptiesQueue()
    {
        var rig = new Rig();
        rig.Reporter.Track("app_started");
        rig.Reporter.Track("view_opened", "view", "log");

        (await rig.Reporter.FlushAsync(Ct)).Should().Be(2);

        rig.Reporter.Queued.Should().Be(0);
        rig.Server.Requests.Select(r => r.Uri.ToString()).Should().AllBe("https://us.aptabase.com/api/v0/event");
        rig.Server.Requests.Select(r => r.Key).Should().AllBe(Key);
        rig.Server.Requests[0].Body.Should().Contain("app_started");
        rig.Server.Requests[1].Body.Should().Contain("view_opened");
    }

    [Fact]
    public async Task FlushAsync_Offline_SendsNothingAndKeepsEvents()
    {
        var rig = new Rig { Online = false };
        rig.Reporter.Track("app_started");

        (await rig.Reporter.FlushAsync(Ct)).Should().Be(0);

        rig.Server.Requests.Should().BeEmpty();
        rig.Reporter.Queued.Should().Be(1);
        rig.Online = true;
        (await rig.Reporter.FlushAsync(Ct)).Should().Be(1);
    }

    [Fact]
    public async Task FlushAsync_ServerBusy_KeepsEventsAndWaitsBeforeTryingAgain()
    {
        var rig = new Rig();
        rig.Server.Status = HttpStatusCode.ServiceUnavailable;
        rig.Reporter.Track("app_started");

        await rig.Reporter.FlushAsync(Ct);
        await rig.Reporter.FlushAsync(Ct);

        rig.Server.Requests.Should().HaveCount(1);
        rig.Reporter.Queued.Should().Be(1);
        rig.Server.Status = HttpStatusCode.OK;
        rig.Now += TimeSpan.FromMinutes(2);
        (await rig.Reporter.FlushAsync(Ct)).Should().Be(1);
    }

    [Fact]
    public async Task FlushAsync_EventRefused_DroppedNotRetried()
    {
        var rig = new Rig();
        rig.Server.Status = HttpStatusCode.BadRequest;
        rig.Reporter.Track("app_started");

        await rig.Reporter.FlushAsync(Ct);

        rig.Reporter.Queued.Should().Be(0);
    }

    [Fact]
    public void Track_TurnedOff_RecordsNothing()
    {
        var rig = new Rig { Allowed = false };
        rig.Reporter.Track("app_started");
        rig.Reporter.Queued.Should().Be(0);
    }

    [Fact]
    public async Task FlushAsync_TurnedOffAfterTracking_DropsWaitingEvents()
    {
        var rig = new Rig();
        rig.Reporter.Track("app_started");
        rig.Allowed = false;

        await rig.Reporter.FlushAsync(Ct);

        rig.Reporter.Queued.Should().Be(0);
        rig.Server.Requests.Should().BeEmpty();
    }

    [Fact]
    public void Track_NoAppKeyInBuild_RecordsNothing()
    {
        var rig = new Rig(withClient: false);
        rig.Reporter.Available.Should().BeFalse();
        rig.Reporter.Track("app_started");
        rig.Reporter.Queued.Should().Be(0);
    }

    [Fact]
    public async Task FlushAsync_EventOlderThanADay_DroppedNotSent()
    {
        var rig = new Rig { Online = false };
        rig.Reporter.Track("app_started");
        rig.Now += TimeSpan.FromHours(30);
        rig.Online = true;

        (await rig.Reporter.FlushAsync(Ct)).Should().Be(0);

        rig.Server.Requests.Should().BeEmpty();
        rig.Reporter.Queued.Should().Be(0);
    }

    [Fact]
    public void Track_LongOffline_KeepsOnlyTheNewestEvents()
    {
        var rig = new Rig { Online = false };
        for (var i = 0; i < UsageReporter.MaxQueued + 10; i++) rig.Reporter.Track("view_opened");
        rig.Reporter.Queued.Should().Be(UsageReporter.MaxQueued);
    }

    [Fact]
    public async Task FlushAsync_HourIdle_StartsNewSession()
    {
        var rig = new Rig();
        rig.Reporter.Track("a");
        rig.Now += TimeSpan.FromMinutes(5);
        rig.Reporter.Track("b");
        rig.Now += TimeSpan.FromMinutes(90);
        rig.Reporter.Track("c");

        await rig.Reporter.FlushAsync(Ct);

        var sessions = rig.Server.Requests.Select(r => JsonDocument.Parse(r.Body).RootElement.GetProperty("sessionId").GetString()).ToList();
        sessions[0].Should().Be(sessions[1]);
        sessions[2].Should().NotBe(sessions[1]);
    }

    private static JsonElement Props(string body) => JsonDocument.Parse(body).RootElement.GetProperty("props").Clone();

    private static string EventName(string body) => JsonDocument.Parse(body).RootElement.GetProperty("eventName").GetString()!;

    [Fact]
    public async Task Count_ManyTimes_NothingSentUntilTheSummary()
    {
        var rig = new Rig();
        for (var i = 0; i < 100; i++) rig.Reporter.Count("station_called");

        (await rig.Reporter.FlushAsync(Ct)).Should().Be(0);
        rig.Server.Requests.Should().BeEmpty();
        rig.Reporter.Tally["station_called"].Should().Be(100);

        rig.Reporter.SendSummary();
        (await rig.Reporter.FlushAsync(Ct)).Should().Be(1);
        EventName(rig.Server.Requests.Single().Body).Should().Be(UsageReporter.SummaryEvent);
        Props(rig.Server.Requests.Single().Body).GetProperty("station_called").GetInt32().Should().Be(100);
        rig.Reporter.Tally.Should().BeEmpty();
    }

    [Fact]
    public void Count_EveryOccurrence_StillReachesTheMirrorWithItsProps()
    {
        var seen = new List<(string Name, object? Mode)>();
        var reporter = new UsageReporter(new AptabaseClient(new HttpClient(new FakeAptabase()), Key), () => true,
            () => DateTime.UtcNow, () => true, (name, props) => seen.Add((name, props?.GetValueOrDefault("mode"))));

        reporter.Count("contact_logged", new Dictionary<string, object> { ["mode"] = "FT8" }, "logged_ft8", "logged_20m");
        reporter.Count("contact_logged", new Dictionary<string, object> { ["mode"] = "FT4" }, "logged_ft4", "logged_20m");

        seen.Should().Equal(("contact_logged", "FT8"), ("contact_logged", "FT4"));
        reporter.Tally.Should().BeEquivalentTo(new Dictionary<string, int> { ["logged_ft8"] = 1, ["logged_ft4"] = 1, ["logged_20m"] = 2 });
        reporter.Queued.Should().Be(0);
    }

    [Fact]
    public async Task Count_PropsGiven_OnlyTheCountsAreSent()
    {
        var rig = new Rig();
        rig.Reporter.Count("macro_sent", new Dictionary<string, object> { ["key"] = "F3-secret" });
        rig.Reporter.SendSummary();

        await rig.Reporter.FlushAsync(Ct);

        rig.Server.Requests.Single().Body.Should().NotContain("F3-secret");
        var names = Props(rig.Server.Requests.Single().Body).EnumerateObject().Select(p => p.Name);
        names.Should().BeEquivalentTo("macro_sent", "hours");
    }

    [Fact]
    public async Task FlushAsync_SummaryIntervalPassed_QueuesAndSendsTheSummary()
    {
        var rig = new Rig();
        rig.Reporter.Count("tune");
        rig.Now += UsageReporter.SummaryInterval - TimeSpan.FromMinutes(1);
        (await rig.Reporter.FlushAsync(Ct)).Should().Be(0);

        rig.Now += TimeSpan.FromMinutes(1);
        (await rig.Reporter.FlushAsync(Ct)).Should().Be(1);

        var props = Props(rig.Server.Requests.Single().Body);
        props.GetProperty("tune").GetInt32().Should().Be(1);
        props.GetProperty("hours").GetDouble().Should().Be(6.0);
    }

    [Fact]
    public async Task FlushAsync_AfterASummary_NextTallyStartsFromItsFirstCount()
    {
        var rig = new Rig();
        rig.Reporter.Count("tune");
        rig.Now += UsageReporter.SummaryInterval;
        await rig.Reporter.FlushAsync(Ct);

        // Quiet for a day, then one count: no summary until six hours after that count.
        rig.Now += TimeSpan.FromHours(24);
        rig.Reporter.Count("tune");
        (await rig.Reporter.FlushAsync(Ct)).Should().Be(0);
        rig.Now += UsageReporter.SummaryInterval;
        (await rig.Reporter.FlushAsync(Ct)).Should().Be(1);
        rig.Server.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task FlushAsync_NothingCountedForLong_SendsNoSummary()
    {
        var rig = new Rig();
        rig.Now += TimeSpan.FromDays(3);
        rig.Reporter.SendSummary();

        (await rig.Reporter.FlushAsync(Ct)).Should().Be(0);
        rig.Server.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task DisposeAsync_CountsWaiting_SendsTheLastSummary()
    {
        var rig = new Rig();
        rig.Reporter.Track("app_closed");
        rig.Reporter.Count("view_opened", null, "view_log");
        rig.Now += TimeSpan.FromMinutes(30);

        await rig.Reporter.DisposeAsync();

        rig.Server.Requests.Select(r => EventName(r.Body)).Should().Equal("app_closed", UsageReporter.SummaryEvent);
        var props = Props(rig.Server.Requests[1].Body);
        props.GetProperty("view_log").GetInt32().Should().Be(1);
        props.GetProperty("hours").GetDouble().Should().Be(0.5);
    }

    [Fact]
    public async Task DisposeAsync_Offline_SummaryNotSent()
    {
        var rig = new Rig { Online = false };
        rig.Reporter.Count("tune");

        await rig.Reporter.DisposeAsync();

        rig.Server.Requests.Should().BeEmpty();
    }

    [Fact]
    public void Count_TurnedOff_NothingCountedOrMirrored()
    {
        var rig = new Rig { Allowed = false };
        rig.Reporter.Count("tune");
        rig.Reporter.Tally.Should().BeEmpty();
        rig.Mirrored.Should().BeEmpty();
    }

    [Fact]
    public async Task FlushAsync_TurnedOffAfterCounting_DropsTheTally()
    {
        var rig = new Rig();
        rig.Reporter.Count("tune");
        rig.Allowed = false;
        await rig.Reporter.FlushAsync(Ct);
        rig.Allowed = true;
        rig.Reporter.SendSummary();

        rig.Reporter.Tally.Should().BeEmpty();
        rig.Reporter.Queued.Should().Be(0);
    }

    [Fact]
    public void SendSummary_TurnedOffSinceCounting_QueuesNothing()
    {
        var rig = new Rig();
        rig.Reporter.Count("tune");
        rig.Allowed = false;
        rig.Reporter.SendSummary();
        rig.Reporter.Queued.Should().Be(0);
    }

    [Fact]
    public void Count_NoAppKeyInBuild_MirrorsButKeepsNoTally()
    {
        var rig = new Rig(withClient: false);
        rig.Reporter.Count("tune");
        rig.Mirrored.Should().Equal("tune");
        rig.Reporter.Tally.Should().BeEmpty();
    }

    [Fact]
    public void Count_MoreKeysThanTheLimit_ExtraGoToOther()
    {
        var rig = new Rig();
        for (var i = 0; i < UsageReporter.MaxTallyKeys + 5; i++) rig.Reporter.Count("view_opened", null, $"view_{i}");
        rig.Reporter.Count("view_opened", null, "view_0");

        var tally = rig.Reporter.Tally;
        tally.Should().HaveCount(UsageReporter.MaxTallyKeys + 1);
        tally["other"].Should().Be(5);
        tally["view_0"].Should().Be(2);
    }

    [Fact]
    public async Task Count_FromManyThreads_EveryCountKept()
    {
        var rig = new Rig();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 1000; i++) rig.Reporter.Count("contact_logged", null, "logged_ft8");
        }, Ct)));
        rig.Reporter.Tally["logged_ft8"].Should().Be(8000);
    }

    [Fact]
    public async Task TrackOnce_SameKeyAgain_RecordedOnlyOnce()
    {
        var rig = new Rig();
        rig.Reporter.TrackOnce("svc:psk:down", "service_status").Should().BeTrue();
        rig.Reporter.TrackOnce("svc:psk:down", "service_status").Should().BeFalse();
        rig.Reporter.TrackOnce("svc:psk:ok", "service_status").Should().BeTrue();

        (await rig.Reporter.FlushAsync(Ct)).Should().Be(2);
        rig.Mirrored.Should().Equal("service_status", "service_status");
    }

    [Fact]
    public void TrackOnce_TurnedOff_DoesNotUseUpTheKey()
    {
        var rig = new Rig { Allowed = false };
        rig.Reporter.TrackOnce("radio:ok", "radio_connect").Should().BeFalse();
        rig.Allowed = true;
        rig.Reporter.TrackOnce("radio:ok", "radio_connect").Should().BeTrue();
        rig.Reporter.Queued.Should().Be(1);
    }

    [Theory]
    [InlineData(new[] { "logged", "FT8" }, "logged_ft8")]
    [InlineData(new[] { "logged", "20m" }, "logged_20m")]
    [InlineData(new[] { "remote", "answerAfter" }, "remote_answerafter")]
    [InlineData(new[] { "PSK Reporter", "down" }, "psk_reporter_down")]
    [InlineData(new[] { "window", "Mini mode…" }, "window_mini_mode")]
    [InlineData(new[] { "", "  " }, "other")]
    [InlineData(new[] { "__a__", "--b--" }, "a_b")]
    public void Key_Parts_LowerCaseLettersDigitsAndUnderscores(string[] parts, string expected) =>
        UsageReporter.Key(parts).Should().Be(expected);

    [Fact]
    public void Key_VeryLong_CutToWhatAptabaseTakes()
    {
        var key = UsageReporter.Key("window", new string('x', 100));
        key.Length.Should().Be(UsageReporter.MaxKeyLength);
        key.Should().StartWith("window_x");
    }
}
