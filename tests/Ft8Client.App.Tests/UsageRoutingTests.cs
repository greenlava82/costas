// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.
using System.Net;
using Ft8Client.App.Services;
using Ft8Client.Integrations.Usage;

namespace Ft8Client.App.Tests;

public class UsageRoutingTests
{
    private sealed class Accept : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }

    private sealed class Rig
    {
        public bool Allowed { get; set; } = true;
        public List<string> Mirrored { get; } = [];
        public UsageReporter Usage { get; }

        public Rig() =>
            Usage = new UsageReporter(new AptabaseClient(new HttpClient(new Accept()), "A-US-1234567890"), () => Allowed,
                () => new DateTime(2026, 12, 8, 20, 0, 0, DateTimeKind.Utc), () => false, (name, _) => Mirrored.Add(name));
    }

    private static Dictionary<string, object> RadioProps(string result, string model = "1046") =>
        new() { ["rig"] = "hamlib", ["rig_model"] = model, ["result"] = result };

    [Fact]
    public void Logged_ManyContacts_CountedByModeAndBandNotSent()
    {
        var rig = new Rig();
        for (var i = 0; i < 40; i++) UsageRouting.Logged(rig.Usage, "20m", "FT8");
        UsageRouting.Logged(rig.Usage, "40m", "FT4");

        rig.Usage.Queued.Should().Be(0);
        rig.Usage.Tally.Should().BeEquivalentTo(new Dictionary<string, int>
        {
            ["logged_ft8"] = 40, ["logged_20m"] = 40, ["logged_ft4"] = 1, ["logged_40m"] = 1,
        });
        rig.Mirrored.Should().HaveCount(41).And.AllBe("contact_logged");
    }

    [Fact]
    public void TxRefused_EverySlot_CountedByReasonNotSent()
    {
        var rig = new Rig();
        for (var i = 0; i < 240; i++) UsageRouting.TxRefused(rig.Usage, "band_edge");
        UsageRouting.TxRefused(rig.Usage, "output_muted");

        rig.Usage.Queued.Should().Be(0);
        rig.Usage.Tally["tx_refused_band_edge"].Should().Be(240);
        rig.Usage.Tally["tx_refused_output_muted"].Should().Be(1);
    }

    [Fact]
    public void Radio_RecoveredAllEvening_SentOnceAndRepeatsCounted()
    {
        var rig = new Rig();
        UsageRouting.Radio(rig.Usage, RadioProps("ok"));
        for (var i = 0; i < 10; i++) UsageRouting.Radio(rig.Usage, RadioProps("recovered"));

        rig.Usage.Queued.Should().Be(2); // "ok" and the first "recovered"
        rig.Usage.Tally.Should().BeEquivalentTo(new Dictionary<string, int> { ["radio_recovered_again"] = 9 });
        rig.Mirrored.Should().HaveCount(11).And.AllBe("radio_connect");
    }

    [Fact]
    public void Radio_DifferentRadioOrResult_EachSentOnce()
    {
        var rig = new Rig();
        UsageRouting.Radio(rig.Usage, RadioProps("ok"));
        UsageRouting.Radio(rig.Usage, RadioProps("failed"));
        UsageRouting.Radio(rig.Usage, RadioProps("ok", model: "3073"));
        UsageRouting.Radio(rig.Usage, new Dictionary<string, object> { ["rig"] = "vox", ["result"] = "ok" });

        rig.Usage.Queued.Should().Be(4);
        rig.Usage.Tally.Should().BeEmpty();
    }

    [Fact]
    public void Radio_PropsInAnotherOrder_SameRadio()
    {
        var rig = new Rig();
        UsageRouting.Radio(rig.Usage, new Dictionary<string, object> { ["result"] = "ok", ["rig"] = "vox" });
        UsageRouting.Radio(rig.Usage, new Dictionary<string, object> { ["rig"] = "vox", ["result"] = "ok" });

        rig.Usage.Queued.Should().Be(1);
        rig.Usage.Tally["radio_ok_again"].Should().Be(1);
    }

    [Fact]
    public void Service_GoingUpAndDown_EachChangeSentOnceThenCounted()
    {
        var rig = new Rig();
        for (var i = 0; i < 5; i++)
        {
            UsageRouting.Service(rig.Usage, "psk", "retrying");
            UsageRouting.Service(rig.Usage, "psk", "ok");
        }
        UsageRouting.Service(rig.Usage, "lotw", "down");

        rig.Usage.Queued.Should().Be(3);
        rig.Usage.Tally.Should().BeEquivalentTo(new Dictionary<string, int> { ["psk_retrying"] = 4, ["psk_ok"] = 4 });
    }

    [Fact]
    public void Remote_Buttons_CountedByAction()
    {
        var rig = new Rig();
        UsageRouting.Remote(rig.Usage, "remote_action", new Dictionary<string, object> { ["action"] = "answerAfter" });
        UsageRouting.Remote(rig.Usage, "remote_action", new Dictionary<string, object> { ["action"] = "answerAfter" });
        UsageRouting.Remote(rig.Usage, "remote_action", new Dictionary<string, object> { ["action"] = "halt" });
        UsageRouting.Remote(rig.Usage, "remote_action", null);

        rig.Usage.Queued.Should().Be(0);
        rig.Usage.Tally.Should().BeEquivalentTo(new Dictionary<string, int> { ["remote_answerafter"] = 2, ["remote_halt"] = 1, ["remote_other"] = 1 });
    }

    [Fact]
    public void Remote_PhoneReconnectsOnEveryWake_SentOncePerKindThenCounted()
    {
        var rig = new Rig();
        var phone = new Dictionary<string, object> { ["device"] = "phone", ["via"] = "lan", ["signed_in"] = "no" };
        var tablet = new Dictionary<string, object> { ["device"] = "tablet", ["via"] = "tailscale", ["signed_in"] = "no" };
        for (var i = 0; i < 20; i++) UsageRouting.Remote(rig.Usage, "remote_connected", phone);
        UsageRouting.Remote(rig.Usage, "remote_connected", tablet);

        rig.Usage.Queued.Should().Be(2);
        rig.Usage.Tally.Should().BeEquivalentTo(new Dictionary<string, int> { ["remote_reconnected"] = 19 });
        rig.Mirrored.Should().HaveCount(21).And.AllBe("remote_connected");
    }

    [Fact]
    public void Remote_OtherEvent_SentAsItIs()
    {
        var rig = new Rig();
        UsageRouting.Remote(rig.Usage, "remote_paired", null);
        rig.Usage.Queued.Should().Be(1);
        rig.Usage.Tally.Should().BeEmpty();
    }

    [Fact]
    public void Routing_StatisticsOff_NothingSentCountedOrRemembered()
    {
        var rig = new Rig { Allowed = false };
        UsageRouting.Logged(rig.Usage, "20m", "FT8");
        UsageRouting.Radio(rig.Usage, RadioProps("ok"));
        UsageRouting.Service(rig.Usage, "psk", "down");
        UsageRouting.Remote(rig.Usage, "remote_connected", null);

        rig.Usage.Queued.Should().Be(0);
        rig.Usage.Tally.Should().BeEmpty();
        rig.Mirrored.Should().BeEmpty();

        rig.Allowed = true;
        UsageRouting.Radio(rig.Usage, RadioProps("ok"));
        rig.Usage.Queued.Should().Be(1); // turning statistics on later still sends the first one
    }
}
