// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using FluentAssertions;
using Ft8Client.Data.Log;
using Ft8Client.App.Engine;
using Ft8Client.Audio.Backends;
using Ft8Client.Audio.Timing;
using Ft8Client.Core;
using Ft8Client.Core.Contacts;
using Ft8Client.Core.Decoding;
using Ft8Client.Core.Keyboard;
using Ft8Client.Core.Time;
using Ft8Client.Data.Reference;
using Ft8Client.Modems.Psk;
using Ft8Client.Rig;

namespace Ft8Client.App.Tests;

public class KeyboardContactSessionTests : IDisposable
{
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

    private sealed class Log : ISessionLog
    {
        public List<(ContactLogEntry Entry, LogContext Context)> Written { get; } = [];

        public QsoRecord? Write(ContactLogEntry entry, LogContext context)
        {
            Written.Add((entry, context));
            return null;
        }
    }

    private const string Partner = "KP4JRS";
    private const int PartnerHz = 1180;
    private readonly ManualClock _clock = new(new DateTime(2026, 10, 13, 18, 0, 0, DateTimeKind.Utc));
    private readonly SimulatedRig _rig;
    private readonly NullAudioOutput _out;
    private readonly Transmitter _tx;
    private readonly Session _session;
    private readonly KeyboardSession _keyboard;
    private readonly Log _log = new();
    private readonly SessionConfig _config = new()
    {
        MyCall = "W7LIT", MyGrid = "DN40", Band = "20m", Mode = Mode.Psk31,
    };

    public KeyboardContactSessionTests()
    {
        var freqs = ReferenceData.LoadFrequencies();
        _rig = new SimulatedRig(_clock);
        _out = new NullAudioOutput { Now = () => _clock.UtcNow };
        _tx = new Transmitter(_rig, _out, _clock, freqs);
        _session = new Session(_config, new NoDecoder(), new NoAudio(), _tx, _clock, ReferenceData.LoadCountries(), freqs, _log);
        _keyboard = new KeyboardSession(_session, _clock);
    }

    public void Dispose() => _keyboard.Dispose();

    // Their signal, in 100 ms pieces as the capture pump would deliver it.
    private void Hear(string text)
    {
        var random = new Random(1);
        var audio = new PskModulator(Mode.Psk31, ModeInfo.DecoderSampleRate, PartnerHz, 0.3).Modulate(text)
            .Select(s => s + (float)((random.NextDouble() - 0.5) * 0.02)).ToArray();
        for (var i = 0; i < audio.Length; i += 1200)
        {
            _keyboard.Input.Write(audio.AsSpan(i, Math.Min(1200, audio.Length - i)));
            _clock.Advance(TimeSpan.FromMilliseconds(100));
            _keyboard.Drain();
        }
        // The line ends after a pause.
        _clock.Advance(TimeSpan.FromSeconds(4));
        _keyboard.Drain();
    }

    // Plays my over to its end, as the radio's audio device would.
    private void SendOver()
    {
        var end = _clock.UtcNow + TimeSpan.FromSeconds(60);
        while (_tx.Transmitting && _clock.UtcNow < end)
        {
            for (var i = 0; i < 10; i++)
            {
                _clock.Advance(TimeSpan.FromMilliseconds(1));
                _tx.Poll();
            }
            _session.Keys.Pump();
            _out.Pull(_tx.OutputSampleRate / 100);
        }
        _tx.Transmitting.Should().BeFalse();
    }

    // Their signal without the pause that ends a line: what has been read is still arriving.
    private void HearPart(string text)
    {
        var random = new Random(1);
        var audio = new PskModulator(Mode.Psk31, ModeInfo.DecoderSampleRate, PartnerHz, 0.3).Modulate(text)
            .Select(s => s + (float)((random.NextDouble() - 0.5) * 0.02)).ToArray();
        for (var i = 0; i < audio.Length; i += 1200)
        {
            _keyboard.Input.Write(audio.AsSpan(i, Math.Min(1200, audio.Length - i)));
            _clock.Advance(TimeSpan.FromMilliseconds(100));
            _keyboard.Drain();
        }
    }

    [Fact]
    public void Snapshot_PartnerMidLine_TheirTextShownAsItArrives()
    {
        Hear("CQ CQ CQ DE KP4JRS KP4JRS KP4JRS PSE K\n");
        _keyboard.Listen(PartnerHz);
        _session.CallStation(Partner).Should().BeTrue();
        SendOver();

        HearPart("W7LIT DE KP4JRS GE OM UR 579 579 NAME JOSE JOSE QTH SAN");

        var snap = _session.Snapshot;
        snap.Reading.Should().BeNull("in a contact the box holds the conversation, not the clicked signal");
        var live = snap.LiveLine.Should().NotBeNull().And.Subject.As<ConversationLine>();
        live.Who.Should().Be(Partner);
        live.Text.Should().Contain("W7LIT DE KP4JRS GE OM UR 579");
        snap.Conversation.Should().NotContain(l => l.Text.Contains("UR 579", StringComparison.Ordinal), "the line has not ended yet");
    }

    private string Sent => string.Concat(_session.Snapshot.Conversation.Where(l => l.Mine).Select(l => l.Text + "|"));

    [Fact]
    public void CallStation_AnsweringPskCq_WholeContactLogged()
    {
        Hear("CQ CQ CQ DE KP4JRS KP4JRS KP4JRS PSE K\n");
        _rig.PttLog.Should().BeEmpty();

        _session.CallStation(Partner).Should().BeTrue();
        _rig.PttLog.Should().ContainSingle().Which.On.Should().BeTrue();
        SendOver();
        Sent.Should().Be("KP4JRS DE W7LIT W7LIT K|");
        var c = _session.Snapshot.Contact!;
        c.DxCall.Should().Be(Partner);
        c.Steps.Select(s => s.State).Should().Equal(StepState.Done, StepState.Done, StepState.Now, StepState.Upcoming, StepState.Upcoming);

        Hear("W7LIT DE KP4JRS GE OM UR 579 579 NAME JOSE JOSE QTH SAN JUAN. HW? W7LIT DE KP4JRS KN\n");
        _session.Snapshot.Contact!.ReportReceived.Should().Be(579);
        _session.Snapshot.NextMacro.Should().Be(Macro.ExchangeKey);

        // My name and QTH are not set yet: nothing goes out.
        _session.SendMacro(Macro.ExchangeKey).Should().Contain("{MYNAME}").And.Contain("{MYQTH}");
        _rig.PttLog.Should().HaveCount(2);
        var blocked = _session.Snapshot.BlockedMacro!;
        blocked.Where(x => x.Missing).Select(x => x.Text).Should().Equal("{MYNAME}", "{MYNAME}", "{MYQTH}");
        string.Concat(blocked.Select(x => x.Text)).Should().StartWith("KP4JRS DE W7LIT GE Jose");

        _session.Reconfigure(_config with { MyName = "Tony", MyQth = "Boise" });
        _session.Snapshot.BlockedMacro.Should().BeNull();
        _session.KeyEnter(string.Empty).Should().BeNull();
        SendOver();
        Sent.Should().EndWith("KP4JRS DE W7LIT GE Jose UR 599 599 NAME Tony Tony QTH Boise HW? KP4JRS DE W7LIT KN|");

        Hear("TNX TONY 73 W7LIT DE KP4JRS SK\n");

        var (entry, ctx) = _log.Written.Should().ContainSingle().Subject;
        entry.Call.Should().Be(Partner);
        entry.ReportSent.Should().Be(599);
        entry.ReportReceived.Should().Be(579);
        ctx.Mode.Should().Be(Mode.Psk31);
        ctx.Name.Should().Be("Jose");
        ctx.Qth.Should().Be("San Juan");
        (ctx.FrequencyHz - _session.Snapshot.DialHz).Should().BeInRange(PartnerHz - 3, PartnerHz + 3);
        _session.Snapshot.Contact!.Outcome.Should().Be(ContactOutcome.Logged);
        var theirs = string.Join(' ', _session.Snapshot.Conversation.Where(l => !l.Mine).Select(l => l.Text));
        theirs.Should().StartWith("CQ CQ CQ DE KP4JRS").And.Contain("NAME JOSE").And.EndWith("SK");
    }

    [Fact]
    public void ApplyText_StationNamed_RaisesKeyboardHeard()
    {
        var heard = new List<(Mode Mode, TextHeard Text)>();
        _session.KeyboardHeard += (mode, list) => heard.AddRange(list.Select(h => (mode, h)));

        Hear("CQ CQ CQ DE KP4JRS KP4JRS KP4JRS PSE K\n");

        heard.Should().NotBeEmpty();
        heard.Should().OnlyContain(x => x.Mode == Mode.Psk31 && x.Text.Call == Partner);
        heard[0].Text.OffsetHz.Should().BeInRange(PartnerHz - 3, PartnerHz + 3);
    }

    [Fact]
    public void ToggleCq_Answered_ContactStartsOnTheirCall()
    {
        _session.SetTxOffset(1600);
        _session.ToggleCq();
        _rig.PttLog.Should().ContainSingle();
        _session.Snapshot.CallingCq.Should().BeTrue();
        SendOver();
        Sent.Should().Be("CQ CQ CQ DE W7LIT W7LIT W7LIT DN40 K|");

        Hear("W7LIT W7LIT DE KP4JRS KP4JRS K\n");

        var snap = _session.Snapshot;
        snap.CallingCq.Should().BeFalse();
        snap.Contact!.DxCall.Should().Be(Partner);
        snap.Contact.Flow.Should().Be(ContactFlow.CalledCq);
        snap.NextMacro.Should().Be(Macro.ExchangeKey);
    }

    [Fact]
    public void KeyEnter_TypedText_StaysOnAirUntilEnterOnEmptyLine()
    {
        _session.KeyEnter("hello").Should().BeNull();
        _session.Snapshot.KeyboardTx.Active.Should().BeTrue();
        _session.TypeKey('!').Should().BeTrue();

        _session.KeyEnter(string.Empty);
        _session.Snapshot.KeyboardTx.Active.Should().BeTrue();
        _session.KeyEnter(string.Empty);
        SendOver();

        Sent.Should().Be("hello!|");
        _rig.PttLog.Select(p => p.On).Should().Equal(true, false);
    }

    [Fact]
    public async Task AbandonAsync_DuringOver_ReleasesPttAndEndsContact()
    {
        Hear("CQ CQ CQ DE KP4JRS KP4JRS KP4JRS PSE K\n");
        _session.CallStation(Partner);
        _clock.Advance(TimeSpan.FromMilliseconds(300));
        _tx.Poll();

        await _session.AbandonAsync();

        _rig.PttLog.Select(p => p.On).Should().Equal(true, false);
        _session.Snapshot.Contact!.Outcome.Should().Be(ContactOutcome.Abandoned);
        _log.Written.Should().BeEmpty();
    }

    [Fact]
    public void KeyEnter_CallerSentNoName_ExchangeLeavesOutGreeting()
    {
        _session.Reconfigure(_config with { MyName = "Tony", MyQth = "Boise" });
        _session.SetTxOffset(1600);
        _session.ToggleCq();
        SendOver();
        Hear("W7LIT DE KP4JRS K\n");
        _session.Snapshot.NextMacro.Should().Be(Macro.ExchangeKey);

        const string f3 = "KP4JRS DE W7LIT UR 599 599 NAME Tony Tony QTH Boise HW? KP4JRS DE W7LIT KN";
        _session.Snapshot.MacroPreviews[Macro.ExchangeKey].Should().Be(f3);
        _session.KeyEnter(string.Empty).Should().BeNull();
        SendOver();
        Sent.Should().EndWith(f3 + "|");
    }

    [Fact]
    public void ToggleCq_AnswerSplitAcrossLines_ContactStarts()
    {
        _session.SetTxOffset(1600);
        _session.ToggleCq();
        SendOver();

        Hear("W7LIT DE\nKP4JRS KP4JRS K\n");

        _session.Snapshot.Contact!.DxCall.Should().Be(Partner);
        _session.Snapshot.NextMacro.Should().Be(Macro.ExchangeKey);
    }

    [Fact]
    public void KeyEnter_TypedLine_UnkeysOnceSentAndContactGoesOn()
    {
        Hear("CQ CQ CQ DE KP4JRS KP4JRS KP4JRS PSE K\n");
        _session.CallStation(Partner);
        SendOver();
        var start = _clock.UtcNow;

        _session.KeyEnter("hello").Should().BeNull();
        SendOver();

        // Back to receive as soon as the line has gone, not after the 20 s idle watchdog.
        (_clock.UtcNow - start).Should().BeLessThan(TimeSpan.FromSeconds(5));
        _rig.PttLog.Last().On.Should().BeFalse();
        _session.Snapshot.Contact!.Outcome.Should().Be(ContactOutcome.InProgress);
        _session.Snapshot.Fault.Should().BeNull();
    }

    [Fact]
    public void KeyEnter_TypingWhileLineGoesOut_OverStaysOpenUntilIdle()
    {
        Hear("CQ CQ CQ DE KP4JRS KP4JRS KP4JRS PSE K\n");
        _session.CallStation(Partner);
        SendOver();

        _session.KeyEnter("hello").Should().BeNull();
        _session.TypeKey('x').Should().BeTrue();
        SendOver();

        _session.Snapshot.Contact!.Outcome.Should().Be(ContactOutcome.InProgress);
        _session.Snapshot.Fault.Should().Contain("Back to receive");
    }

    [Fact]
    public void SendMacro_MisspeltField_RefusedWithReason()
    {
        _session.Reconfigure(_config with { Macros = [new Macro(5, "Me", "DE {MY_CALL} K")] });
        _session.SendMacro(5).Should().Contain("{MY_CALL} is not a field");
        _rig.PttLog.Should().BeEmpty();
    }

    [Fact]
    public void SendMacro_SlottedMode_DoesNothing()
    {
        _session.SetBand("20m", Mode.Ft8);
        _session.SendMacro(Macro.CqKey).Should().BeNull();
        _rig.PttLog.Should().BeEmpty();
    }

    [Fact]
    public void SendMacro_AnswerWhileReadingTheirCq_AnswersTheStationRead()
    {
        _keyboard.Listen(PartnerHz);
        Hear("CQ CQ CQ DE KP4JRS KP4JRS KP4JRS PSE K\n");
        _session.Snapshot.Reading!.Call.Should().Be(Partner);

        _session.SendMacro(Macro.AnswerKey).Should().BeNull();

        _session.Snapshot.Contact!.DxCall.Should().Be(Partner);
        _rig.PttLog.Select(p => p.On).Should().Equal(true);
        var v = _session.Keys.View;
        (v.Sent + v.Waiting).Should().StartWith("KP4JRS DE W7LIT W7LIT");
    }

    [Fact]
    public void SendMacro_AnswerWithNoSignalRead_RefusedWithoutKeying()
    {
        Hear("CQ CQ CQ DE KP4JRS KP4JRS KP4JRS PSE K\n");

        _session.SendMacro(Macro.AnswerKey).Should().Contain("needs a station");

        _session.Snapshot.Fault.Should().Contain("needs a station");
        _rig.PttLog.Should().BeEmpty();
    }

    [Fact]
    public void SendMacro_AnswerReadingAfterALoggedContact_AnswersTheNewStationNotTheOldOne()
    {
        Hear("CQ CQ CQ DE KP4JRS KP4JRS KP4JRS PSE K\n");
        _keyboard.Listen(PartnerHz);
        _session.CallStation(Partner).Should().BeTrue();
        SendOver();
        _session.LogNow();
        _session.Snapshot.Contact!.Outcome.Should().NotBe(ContactOutcome.InProgress);
        _rig.PttLog.Clear();

        // Nothing read now and the last partner is done: F2 must not answer them again.
        _keyboard.Listen(PartnerHz + 600);
        _session.SendMacro(Macro.AnswerKey).Should().Contain("needs a station");
        _rig.PttLog.Should().BeEmpty();
    }

    // Plays part of my over (the first 600 ms), as the radio's audio device would.
    private void SendPartOfOver()
    {
        for (var i = 0; i < 60; i++)
        {
            _clock.Advance(TimeSpan.FromMilliseconds(10));
            _tx.Poll();
            _session.Keys.Pump();
            _out.Pull(_tx.OutputSampleRate / 100);
        }
    }

    // Waits (without fixed sleeps) for a condition the transmitter reaches on its own, such as PTT released after Halt.
    private static void WaitFor(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException(because);
            Thread.Yield();
        }
    }

    [Fact]
    public void ToggleCq_PressedWhileCqGoesOut_StopsTransmittingNow()
    {
        _session.SetTxOffset(1600);
        _session.ToggleCq();
        SendPartOfOver();
        _session.Snapshot.CallingCq.Should().BeTrue();
        _session.Snapshot.NextMacro.Should().BeNull("Enter does not queue a second CQ behind the one going out");

        _session.ToggleCq();

        WaitFor(() => !_rig.Ptt, "Stop CQ releases PTT");
        _rig.PttLog.Select(p => p.On).Should().Equal(true, false);
        _tx.Transmitting.Should().BeFalse();
        var snap = _session.Snapshot;
        snap.CallingCq.Should().BeFalse("the button goes back to Call CQ");
        snap.CqListening.Should().BeFalse("a CQ the operator stopped is not waiting for answers");
        snap.KeyboardTx.Active.Should().BeFalse();
        snap.NextMacro.Should().Be(Macro.CqKey);
        snap.Fault.Should().BeNull();
    }

    [Fact]
    public void ToggleCq_StoppedCqThenAnswered_StartsNoContact()
    {
        _session.SetTxOffset(1600);
        _session.ToggleCq();
        SendPartOfOver();
        _session.ToggleCq();
        WaitFor(() => !_rig.Ptt, "Stop CQ releases PTT");

        Hear("W7LIT W7LIT DE KP4JRS KP4JRS K\n");

        _session.Snapshot.Contact.Should().BeNull();
        _rig.PttLog.Should().HaveCount(2, "nothing is sent on its own");
    }

    [Fact]
    public void ToggleCq_CqHasGoneOut_BackToReceiveAndListening()
    {
        _session.SetTxOffset(1600);
        _session.ToggleCq();
        SendOver();

        var snap = _session.Snapshot;
        snap.CallingCq.Should().BeFalse("a PSK CQ is one over, not a loop: the button says Call CQ again");
        snap.CqListening.Should().BeTrue();
        snap.NextMacro.Should().Be(Macro.CqKey);
        snap.KeyboardTx.Active.Should().BeFalse();
        _rig.PttLog.Select(p => p.On).Should().Equal(true, false);
    }

    [Fact]
    public void ToggleCq_AfterCqHasGoneOut_SendsAnotherCq()
    {
        _session.SetTxOffset(1600);
        _session.ToggleCq();
        SendOver();

        _session.ToggleCq();

        _session.Snapshot.CallingCq.Should().BeTrue();
        SendOver();
        Sent.Should().Be("CQ CQ CQ DE W7LIT W7LIT W7LIT DN40 K|", "a new CQ starts the conversation box afresh");
        _rig.PttLog.Select(p => p.On).Should().Equal(true, false, true, false);
        _session.Snapshot.CqListening.Should().BeTrue();
    }

    [Fact]
    public void ToggleCq_AnsweredAfterWindow_StartsNoContact()
    {
        _session.SetTxOffset(1600);
        _session.ToggleCq();
        SendOver();

        _clock.Advance(KeyboardContactEngine.CqAnswerWindow + TimeSpan.FromSeconds(1));
        _keyboard.Drain(); // the reader refreshes the screen at least once a second
        _session.Snapshot.CqListening.Should().BeFalse();
        Hear("W7LIT W7LIT DE KP4JRS KP4JRS K\n");

        _session.Snapshot.Contact.Should().BeNull();
        _session.Snapshot.CqListening.Should().BeFalse();
    }

    [Fact]
    public void StopCq_WhileListening_StopsListeningAndSendsNothing()
    {
        _session.SetTxOffset(1600);
        _session.ToggleCq();
        SendOver();

        _session.StopCq();

        _session.Snapshot.CqListening.Should().BeFalse();
        _session.Snapshot.CallingCq.Should().BeFalse();
        Hear("W7LIT W7LIT DE KP4JRS KP4JRS K\n");
        _session.Snapshot.Contact.Should().BeNull();
        _rig.PttLog.Should().HaveCount(2);
    }

    [Fact]
    public void StopCq_WhileCqGoesOut_ReleasesPtt()
    {
        _session.SetTxOffset(1600);
        _session.ToggleCq();
        SendPartOfOver();

        _session.StopCq();

        WaitFor(() => !_rig.Ptt, "Stop CQ releases PTT");
        _session.Snapshot.CallingCq.Should().BeFalse();
        _session.Snapshot.KeyboardTx.Active.Should().BeFalse();
    }

    [Fact]
    public void StopCq_NothingOut_StartsNothing()
    {
        _session.StopCq();

        _rig.PttLog.Should().BeEmpty();
        _session.Snapshot.CallingCq.Should().BeFalse();
        _session.Snapshot.CqListening.Should().BeFalse();
    }

    [Fact]
    public async Task ToggleCq_EscDuringCq_StillListensForAnswers()
    {
        _session.SetTxOffset(1600);
        _session.ToggleCq();
        SendPartOfOver();

        await _session.HoldAsync();

        WaitFor(() => !_rig.Ptt, "Esc releases PTT");
        _session.Snapshot.CallingCq.Should().BeFalse();
        _session.Snapshot.CqListening.Should().BeTrue("Esc stops the transmission; whoever heard the CQ can still answer");
        Hear("W7LIT W7LIT DE KP4JRS KP4JRS K\n");
        _session.Snapshot.Contact!.DxCall.Should().Be(Partner);
    }

    [Fact]
    public async Task HaltAsync_DuringCq_StopsListening()
    {
        _session.SetTxOffset(1600);
        _session.ToggleCq();
        SendPartOfOver();

        await _session.HaltAsync("test");

        _session.Snapshot.CallingCq.Should().BeFalse();
        _session.Snapshot.CqListening.Should().BeFalse();
    }

    [Fact]
    public async Task TuneAsync_ListeningAfterCq_NotRefused()
    {
        _session.SetTxOffset(1600);
        _session.ToggleCq();
        SendOver();
        _session.Snapshot.CqListening.Should().BeTrue();

        (await _session.TuneAsync(1)).Should().NotContain("only available while nothing else");
        await _session.HaltAsync();
    }

    [Fact]
    public void Snapshot_ListeningWindowEnded_ConversationBoxReadsTheClickedSignalAgain()
    {
        _session.SetTxOffset(1600);
        _session.ToggleCq();
        SendOver();
        Hear("CQ CQ CQ DE KP4JRS KP4JRS KP4JRS PSE K\n");
        _keyboard.Listen(PartnerHz);
        _session.Snapshot.Reading.Should().BeNull("while listening for answers the box holds what my CQ brings");

        _clock.Advance(KeyboardContactEngine.CqAnswerWindow);
        _keyboard.Drain(); // the reader refreshes the screen at least once a second

        _session.Snapshot.CqListening.Should().BeFalse();
        _session.Snapshot.Reading!.Call.Should().Be(Partner);
    }

    [Fact]
    public void ApplyText_CqLine_RawLineCountsAsCq()
    {
        Hear("CQ CQ CQ DE KP4JRS KP4JRS KP4JRS PSE K\n");

        _session.Snapshot.RawDecodes.Should().Contain(l => l.Decode.Text.Contains("KP4JRS", StringComparison.Ordinal))
            .And.OnlyContain(l => l.IsCq, "PSK text is not an FT8 message, so the CQ is read from the text");
    }

    [Fact]
    public void ApplyText_ExchangeLine_RawLineNotCq()
    {
        Hear("EA8TL DE KP4JRS GE OM UR 579 579 K\n");

        _session.Snapshot.RawDecodes.Should().NotBeEmpty().And.OnlyContain(l => !l.IsCq);
    }

    [Fact]
    public void SendMacro_RttyWithItsOwnMacros_UsesTheRttyList()
    {
        _session.Reconfigure(_config with
        {
            Mode = Mode.Rtty,
            Macros = [new Macro(1, "CQ", "cq de {MYCALL} k")],
            RttyMacros = [new Macro(6, "Odd", "DE {MY_CALL} K")],
        });
        _session.SetBand("20m", Mode.Rtty);

        _session.SendMacro(6).Should().Contain("{MY_CALL} is not a field", "F6 exists only in RTTY's own list");
        _session.Snapshot.Macros.Select(m => m.Key).Should().Equal(6);
        _rig.PttLog.Should().BeEmpty();
    }

    [Fact]
    public void SendMacro_PskWhileRttyHasItsOwn_UsesThePskList()
    {
        _session.Reconfigure(_config with
        {
            Mode = Mode.Psk31,
            Macros = [new Macro(1, "CQ", "cq de {MYCALL} k")],
            RttyMacros = [new Macro(6, "Odd", "DE {MY_CALL} K")],
        });

        _session.SendMacro(6).Should().Be("F6 has no macro. Set one in Settings > PSK and RTTY.");
        _session.Snapshot.Macros.Select(m => m.Key).Should().Equal(1);
    }

    [Fact]
    public void Snapshot_RttySharingPskMacros_ShowsTheSharedList()
    {
        _session.Reconfigure(_config with { Mode = Mode.Rtty, Macros = [new Macro(2, "Answer", "{CALL} DE {MYCALL} K")], RttyMacros = null });
        _session.SetBand("20m", Mode.Rtty);

        _session.Snapshot.Macros.Select(m => m.Key).Should().Equal(2);
    }
}
