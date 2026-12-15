// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.App.Engine;
using Ft8Client.App.ViewModels;
using Ft8Client.Core;
using Ft8Client.Core.Contacts;

namespace Ft8Client.App.Tests;

public class ContactPanelViewModelTests
{
    private static readonly DateTime Slot = new(2026, 10, 11, 20, 29, 30, DateTimeKind.Utc);
    private static readonly DateTime SentAt = Slot.AddSeconds(0.5);

    // Answering N4OPI's CQ: my grid reply has gone out (the engine counts it as sent when it starts) and their report is due.
    private static ContactView AfterGridReply() => new("N4OPI", "EM73", ContactFlow.AnswerCq, ContactOutcome.InProgress, null, null,
    [
        new ContactStep(true, "N4OPI W7LIT DN40", StepState.Done, 1, SentAt),
        new ContactStep(false, "W7LIT N4OPI ±NN", StepState.Now, 0, null),
        new ContactStep(true, "N4OPI W7LIT R-14", StepState.Upcoming, 0, null),
        new ContactStep(false, "W7LIT N4OPI RR73", StepState.Upcoming, 0, null),
        new ContactStep(true, "N4OPI W7LIT 73", StepState.Upcoming, 0, null),
    ], false, false, string.Empty);

    private static ContactPanelViewModel Panel(ContactView c, bool transmitting, string? onAir, DateTime now) =>
        ContactPanelViewModel.From(c, new SessionSnapshot { Mode = Mode.Ft8, Contact = c, Transmitting = transmitting, TransmittingMessage = onAir },
            now, DistanceUnit.Miles, null);

    [Fact]
    public void From_MessageStillOnAir_ShowsItSendingAndReplyNotYetWaitedFor()
    {
        var p = Panel(AfterGridReply(), true, "N4OPI W7LIT DN40", Slot.AddSeconds(4));

        p.Steps[0].Look.Should().Be(StepLook.Transmitting);
        p.Steps[0].Time.Should().Be("20:29:30");
        p.Steps[0].Status.Should().Be("Sending · 10 s left");
        p.Steps[1].Look.Should().Be(StepLook.Upcoming);
        p.Steps[1].Time.Should().Be("20:29:45");
        p.Steps[1].Status.Should().Be("Expected");
    }

    [Fact]
    public void From_TransmissionEnded_ShowsSentAndWaitingForReply()
    {
        var p = Panel(AfterGridReply(), false, null, Slot.AddSeconds(14));

        p.Steps[0].Look.Should().Be(StepLook.Done);
        p.Steps[0].Status.Should().Be("Sent");
        p.Steps[1].Look.Should().Be(StepLook.Waiting);
        p.Steps[1].Time.Should().Be("20:29:45");
        p.Steps[1].Status.Should().Be("Waiting for reply");
    }

    [Fact]
    public void From_DuringTheirSlot_KeepsExpectedTimeOfThatSlot()
    {
        var p = Panel(AfterGridReply(), false, null, Slot.AddSeconds(20));

        p.Steps[1].Time.Should().Be("20:29:45");
    }

    [Fact]
    public void From_OtherMessageOnAir_DoesNotMarkStepSending()
    {
        var p = Panel(AfterGridReply(), true, "CQ W7LIT DN40", Slot.AddSeconds(4));

        p.Steps.Should().NotContain(s => s.Look == StepLook.Transmitting);
        p.Steps[1].Look.Should().Be(StepLook.Waiting);
    }

    [Fact]
    public void From_SameMessageSentInEarlierSlot_IsNotSendingNow()
    {
        var p = Panel(AfterGridReply(), true, "N4OPI W7LIT DN40", Slot.AddSeconds(34));

        p.Steps[0].Look.Should().Be(StepLook.Done);
    }

    [Fact]
    public void From_UpcomingSteps_LabelNextAndThenLogged()
    {
        var p = Panel(AfterGridReply(), false, null, Slot.AddSeconds(14));

        p.Steps[2].Status.Should().Be("Next");
        p.Steps[2].CanJump.Should().BeTrue();
        p.Steps[3].Status.Should().Be("Expected");
        p.Steps[4].Status.Should().Be("Then logged");
        p.Steps.Select(s => s.Who).Should().Equal("You", "N4OPI", "You", "N4OPI", "You");
    }

    [Fact]
    public void From_MessageStillOnAir_TrackStopsAtTheStepOnAir()
    {
        var p = Panel(AfterGridReply(), true, "N4OPI W7LIT DN40", Slot.AddSeconds(4));

        p.Steps[0].First.Should().BeTrue();
        p.Steps[0].Reached.Should().BeTrue();
        p.Steps[0].NextReached.Should().BeFalse();
        p.Steps[0].Marker.Should().Be("1");
        p.Steps[^1].Last.Should().BeTrue();
    }

    [Fact]
    public void From_TransmissionEnded_TrackReachesTheReplyAndDoneStepIsTicked()
    {
        var p = Panel(AfterGridReply(), false, null, Slot.AddSeconds(14));

        p.Steps[0].NextReached.Should().BeTrue();
        p.Steps[0].Marker.Should().Be("✓");
        p.Steps[1].NextReached.Should().BeFalse();
    }

    [Fact]
    public void From_NoReportsYet_ShowsDoubleDash()
    {
        var p = Panel(AfterGridReply(), false, null, Slot.AddSeconds(14));

        p.Sent.Should().Be("--");
        p.Received.Should().Be("--");
    }

    [Fact]
    public void From_HoundCalling_ShowsHoundModeAndWhereICall()
    {
        var c = new ContactView("C5R", "IK13", ContactFlow.Hound, ContactOutcome.InProgress, null, null,
        [
            new ContactStep(true, "C5R W7LIT DN40", StepState.Done, 3, SentAt),
            new ContactStep(false, "W7LIT C5R ±NN", StepState.Now, 0, null),
            new ContactStep(true, "C5R W7LIT R-16", StepState.Upcoming, 0, null),
            new ContactStep(false, "W7LIT C5R RR73", StepState.Upcoming, 0, null),
        ], false, false, string.Empty);
        var p = ContactPanelViewModel.From(c, new SessionSnapshot { Mode = Mode.Ft8, Contact = c, TxOffsetHz = 1730 }, Slot.AddSeconds(14), DistanceUnit.Miles, null);

        p.HoundMode.Should().BeTrue();
        p.HoundLine.Should().Contain("You call at 1730 Hz, every slot");
        p.HoundNote.Should().Contain("every slot").And.Contain("2 minutes").And.NotContain("Keep waiting");
        p.Steps[2].Status.Should().Be("Then logged", "a Hound sends nothing after the Fox's RR73");
    }

    [Fact]
    public void From_HoundCalling_LineShowsFoxOffsetAndTimeLeft()
    {
        var c = HoundCalling() with { DxOffsetHz = 612, HoundCallEndsUtc = SentAt + TimeSpan.FromMinutes(2) };
        var p = ContactPanelViewModel.From(c, new SessionSnapshot { Mode = Mode.Ft8, Contact = c, TxOffsetHz = 1700 }, SentAt.AddSeconds(36),
            DistanceUnit.Miles, null);

        p.HoundLine.Should().Be("Fox at 612 Hz · You call at 1700 Hz, every slot · 1:24 left");
        p.HasHoundLine.Should().BeTrue();
    }

    [Fact]
    public void From_HoundCallingWithLimitRunning_CanRestartHoundCall()
    {
        var c = HoundCalling() with { HoundCallEndsUtc = SentAt + TimeSpan.FromMinutes(2) };
        var p = ContactPanelViewModel.From(c, new SessionSnapshot { Mode = Mode.Ft8, Contact = c, TxOffsetHz = 1700 }, SentAt.AddSeconds(36),
            DistanceUnit.Miles, null);

        p.CanRestartHoundCall.Should().BeTrue();
    }

    [Fact]
    public void From_HoundNotCallingWithLimit_CannotRestartHoundCall()
    {
        var snapshot = new SessionSnapshot { Mode = Mode.Ft8, TxOffsetHz = 1700 };
        var ends = SentAt + TimeSpan.FromMinutes(2);
        ContactPanelViewModel Of(ContactView c) => ContactPanelViewModel.From(c, snapshot with { Contact = c }, SentAt.AddSeconds(36), DistanceUnit.Miles, null);

        Of(HoundCalling()).CanRestartHoundCall.Should().BeFalse("the limit starts with the first call");
        Of(HoundCalling() with { HoundCallEndsUtc = ends, Held = true }).CanRestartHoundCall.Should().BeFalse("nothing is sent while held");
        Of(HoundCalling() with { HoundCallEndsUtc = ends, Outcome = ContactOutcome.NoReply }).CanRestartHoundCall.Should().BeFalse();
    }

    [Fact]
    public void From_HoundBeforeFirstCall_ShowsFullCallingLimit()
    {
        var c = HoundCalling();
        var p = ContactPanelViewModel.From(c, new SessionSnapshot { Mode = Mode.Ft8, Contact = c, TxOffsetHz = 1700 }, Slot.AddSeconds(14), DistanceUnit.Miles, null);

        p.HoundLine.Should().EndWith("2:00 left");
    }

    [Fact]
    public void From_HoundAnswered_LineShowsWhereTheReportGoes()
    {
        var c = HoundCalling() with { ReportReceived = -12, DxOffsetHz = 612, HoundReplyOffsetHz = 840 };
        var p = ContactPanelViewModel.From(c, new SessionSnapshot { Mode = Mode.Ft8, Contact = c, TxOffsetHz = 1700 }, Slot.AddSeconds(14), DistanceUnit.Miles, null);

        p.HoundLine.Should().Be("Fox answered at 840 Hz · Your report goes at 840 Hz · Its RR73 logs it");
        p.HoundNote.Should().Contain("answered");
    }

    [Fact]
    public void From_HoundEnded_NoLine()
    {
        var c = HoundCalling() with { Outcome = ContactOutcome.NoReply };
        var p = ContactPanelViewModel.From(c, new SessionSnapshot { Mode = Mode.Ft8, Contact = c, TxOffsetHz = 1700 }, Slot.AddSeconds(14), DistanceUnit.Miles, null);

        p.HoundMode.Should().BeTrue();
        p.HasHoundLine.Should().BeFalse();
        p.HoundNote.Should().Contain("Call it again");
    }

    private static ContactView HoundCalling() => new("C5R", "IK13", ContactFlow.Hound, ContactOutcome.InProgress, null, null,
    [
        new ContactStep(true, "C5R W7LIT DN40", StepState.Done, 3, SentAt),
        new ContactStep(false, "W7LIT C5R ±NN", StepState.Now, 0, null),
        new ContactStep(true, "C5R W7LIT R-16", StepState.Upcoming, 0, null),
        new ContactStep(false, "W7LIT C5R RR73", StepState.Upcoming, 0, null),
    ], false, false, string.Empty);

    [Fact]
    public void From_OrdinaryContact_NoHoundMode()
    {
        var p = Panel(AfterGridReply(), false, null, Slot.AddSeconds(14));

        p.HoundMode.Should().BeFalse();
        p.HoundNote.Should().BeEmpty();
    }

    [Fact]
    public void CallingCq_UnansweredCqs_CountInCaptionAndSubline()
    {
        ContactPanelViewModel.CallingCq(0).Should().BeSameAs(ContactPanelViewModel.IdleCallingCq);
        var five = ContactPanelViewModel.CallingCq(5);
        five.Caption.Should().Be("Calling CQ · 5 with no answer");
        five.Subline.Should().Be("Waiting for a station to answer. 5 CQs in a row with no answer.");
        five.IsIdle.Should().BeTrue();
        ContactPanelViewModel.CallingCq(1).Subline.Should().Be("Waiting for a station to answer. 1 CQ sent so far with no answer.");
    }
}
