// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Net;
using Ft8Client.Core.Services;
using Ft8Client.Core.Time;
using Ft8Client.Data.Database;
using Ft8Client.Data.Log;
using Ft8Client.Integrations.HrdLog;
using Ft8Client.Integrations.Net;

namespace Ft8Client.Integrations.Tests;

public class HrdLogTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 23, 0, 0, DateTimeKind.Utc);

    private sealed class Rig : IDisposable
    {
        private readonly Microsoft.Data.Sqlite.SqliteConnection _keepAlive;
        private readonly HttpClient _http;
        public readonly QsoRepository Qsos;
        public readonly UploadQueueRepository Queue;
        public readonly ManualClock Clock = new(Now);
        public readonly List<Dictionary<string, string>> Posts = [];
        public readonly List<string> UserAgents = [];
        public readonly HrdLogUploadService Worker;
        public HttpStatusCode Code = HttpStatusCode.OK;
        public Func<string> Reply = () => "<?xml version=\"1.0\"?><NewEntryResponse><insert>1</insert></NewEntryResponse>";
        public bool Throw;

        public Rig()
        {
            var db = SqliteDatabase.InMemory(out _keepAlive);
            Qsos = new QsoRepository(db);
            Queue = new UploadQueueRepository(db);
            _http = HttpFactory.Create("W7LIT", new Handler(async (req, ct) =>
            {
                if (Throw) throw new HttpRequestException("no route");
                var body = await req.Content!.ReadAsStringAsync(ct);
                UserAgents.Add(req.Headers.UserAgent.ToString());
                Posts.Add(body.Split('&').Select(p => p.Split('=')).ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1].Replace('+', ' '))));
                return new HttpResponseMessage(Code) { Content = new StringContent(Reply()) };
            }));
            Worker = new HrdLogUploadService(new HrdLogClient(_http), Qsos, Queue, Clock, (wait, _) =>
            {
                Clock.Advance(wait);
                return Task.CompletedTask;
            });
        }

        public long Contact(string call, string profile = "home", string station = "W7LIT")
        {
            var id = Qsos.Insert(new QsoRecord { ProfileId = profile, StationCallsign = station, Call = call, Band = "20m", Mode = "FT8", QsoDateOn = Now });
            Queue.Enqueue(id, HrdLogUploadService.Target, Now);
            return id;
        }

        public int Waiting => Queue.CountFor(HrdLogUploadService.Target);

        public Task<int> Run(string code = "abc123", string callsign = "W7LIT") =>
            Worker.ProcessDueAsync("home", callsign, code, TestContext.Current.CancellationToken);

        public void Dispose()
        {
            _http.Dispose();
            _keepAlive.Dispose();
        }
    }

    [Fact]
    public async Task ProcessDueAsync_Stored_SendsTheFieldsHrdLogReadsAndRemovesFromQueue()
    {
        using var r = new Rig();
        r.Contact("K1ABC");

        (await r.Run()).Should().Be(1);

        var post = r.Posts.Should().ContainSingle().Subject;
        post.Keys.Should().BeEquivalentTo("Callsign", "Code", "App", "ADIFData");
        post["Callsign"].Should().Be("W7LIT");
        post["Code"].Should().Be("abc123");
        post["App"].Should().Be("Costas");
        post["ADIFData"].Should().Contain("<call:5>K1ABC").And.EndWith("<eor>").And.NotContain("<eoh>");
        r.UserAgents.Single().Should().StartWith("Costas/").And.Contain("(W7LIT)");
        r.Waiting.Should().Be(0);
        r.Worker.Status.Health.Should().Be(ServiceHealth.Ok);
        r.Worker.Status.Message.Should().Be("Uploaded K1ABC to HRDLog.net");
    }

    [Fact]
    public async Task ProcessDueAsync_AlreadyThere_CountsAsStored()
    {
        using var r = new Rig { Reply = () => "<NewEntryResponse><insert>0</insert></NewEntryResponse>" };
        r.Contact("K1ABC");

        (await r.Run()).Should().Be(1);

        r.Waiting.Should().Be(0);
    }

    [Theory]
    [InlineData("Unknown user")]
    [InlineData("Invalid token")]
    public async Task ProcessDueAsync_LoginRefused_HoldsEverythingUntilTheCodeChanges(string error)
    {
        using var r = new Rig { Reply = () => $"<NewEntryResponse><error>{error}</error></NewEntryResponse>" };
        r.Contact("K1ABC");
        r.Contact("K2ABC");

        (await r.Run()).Should().Be(0);
        r.Posts.Should().ContainSingle("the second contact is not sent with a refused code");
        r.Worker.Held.Should().BeTrue();
        r.Worker.Status.Health.Should().Be(ServiceHealth.Down);
        r.Worker.Status.Message.Should().Contain(error).And.Contain("change them in Settings").And.NotContain("abc123");
        r.Waiting.Should().Be(2, "nothing is lost");

        await r.Run();
        r.Posts.Should().ContainSingle("the same code is never sent again");

        r.Reply = () => "<insert>1</insert>";
        (await r.Run(code: "new-code")).Should().Be(2);
        r.Worker.Held.Should().BeFalse();
        r.Waiting.Should().Be(0);
    }

    [Fact]
    public async Task ProcessDueAsync_RecordRejected_DroppedWithTheReasonAndTheNextGoes()
    {
        var replies = new Queue<string>(["<error>Invalid QSO date</error>", "<insert>1</insert>"]);
        using var r = new Rig();
        r.Reply = () => replies.Dequeue();
        r.Contact("K1ABC");
        r.Contact("K2ABC");

        (await r.Run()).Should().Be(1);

        r.Posts.Should().HaveCount(2);
        r.Waiting.Should().Be(0);
    }

    [Fact]
    public async Task ProcessDueAsync_ServerError_RetriesLaterWithBackOff()
    {
        using var r = new Rig { Code = HttpStatusCode.ServiceUnavailable };
        r.Contact("K1ABC");

        (await r.Run()).Should().Be(0);

        r.Waiting.Should().Be(1);
        r.Worker.Status.Health.Should().Be(ServiceHealth.Degraded);
        r.Worker.Status.Message.Should().Contain("503");
        var item = r.Queue.All().Single();
        item.Attempts.Should().Be(1);
        item.NextTryUtc.Should().BeAfter(r.Clock.UtcNow);
        (await r.Run()).Should().Be(0);
        r.Posts.Should().ContainSingle("not due again yet");
    }

    [Fact]
    public async Task ProcessDueAsync_Unreachable_RetriesLater()
    {
        using var r = new Rig { Throw = true };
        r.Contact("K1ABC");

        (await r.Run()).Should().Be(0);

        r.Waiting.Should().Be(1);
        r.Worker.Status.Message.Should().Be("HRDLog.net could not be reached; waiting to retry");
    }

    [Fact]
    public async Task ProcessDueAsync_OtherProfileOrCallsign_LeftInTheQueue()
    {
        using var r = new Rig();
        r.Contact("K1ABC", profile: "portable");
        r.Contact("K2ABC", station: "W7LIT/P");

        (await r.Run()).Should().Be(0);

        r.Posts.Should().BeEmpty();
        r.Waiting.Should().Be(2);
    }

    [Fact]
    public async Task ProcessDueAsync_ContactDeleted_DroppedFromQueue()
    {
        using var r = new Rig();
        var id = r.Contact("K1ABC");
        r.Qsos.Delete(id);

        (await r.Run()).Should().Be(0);

        r.Waiting.Should().Be(0);
        r.Posts.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessDueAsync_SeveralContacts_SpacedTwoSecondsApart()
    {
        using var r = new Rig();
        r.Contact("K1ABC");
        r.Contact("K2ABC");
        r.Contact("K3ABC");

        (await r.Run()).Should().Be(3);

        r.Clock.UtcNow.Should().BeOnOrAfter(Now + HrdLogUploadService.Spacing * 2);
    }

    [Theory]
    [InlineData("<insert>1</insert>", HrdLogOutcome.Stored)]
    [InlineData("<INSERT>0</INSERT>", HrdLogOutcome.Stored)]
    [InlineData("<error>unknown user</error>", HrdLogOutcome.Refused)]
    [InlineData("<error>Duplicate key</error>", HrdLogOutcome.Rejected)]
    [InlineData("<html>maintenance</html>", HrdLogOutcome.Retry)]
    [InlineData("", HrdLogOutcome.Retry)]
    public void Read_Answer_Outcome(string body, HrdLogOutcome expected)
    {
        HrdLogClient.Read(body).Outcome.Should().Be(expected);
    }

    [Fact]
    public void Read_LongError_ShortenedToOneLine()
    {
        var message = HrdLogClient.Read("<error>" + new string('x', 300) + "\nmore</error>").Message;
        message.Should().NotContain("\n");
        message.Length.Should().BeLessThan(220);
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
