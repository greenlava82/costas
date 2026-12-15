// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Globalization;
using Ft8Client.App.Engine;
using Ft8Client.Core;
using Ft8Client.Core.Contacts;
using Ft8Client.Core.Messages;
using Ft8Client.Core.Ranking;
using Ft8Client.Core.Time;
using Ft8Client.App.Localization;

namespace Ft8Client.App.ViewModels;

/// <summary>The top slot while in a contact.</summary>
public sealed class ContactPanelViewModel
{
    /// <summary>Shown in place of a report not exchanged yet.</summary>
    public const string NotYet = "--";

    private ContactPanelViewModel()
    {
    }

    /// <summary>"Contact in progress", "Calling", "Logged", "No reply".</summary>
    public string Caption { get; private init; } = string.Empty;

    /// <summary>DX call.</summary>
    public string Call { get; private init; } = string.Empty;

    /// <summary>Need tag beside the call.</summary>
    public string Need { get; private init; } = string.Empty;

    /// <summary>Need colour.</summary>
    public TextKind NeedKind { get; private init; }

    /// <summary>Name · place · distance.</summary>
    public string Subline { get; private init; } = string.Empty;

    /// <summary>Report sent in dB, "--" until sent.</summary>
    public string Sent { get; private init; } = string.Empty;

    /// <summary>Report received in dB, "--" until received.</summary>
    public string Received { get; private init; } = string.Empty;

    /// <summary>"You received", or "They sent" over their contest exchange.</summary>
    public string ReceivedLabel { get; private init; } = Loc.T("You received");

    /// <summary>True when Sent and Received are dB reports (not contest exchanges), so the unit is shown.</summary>
    public bool ShowsReports { get; private init; } = true;

    /// <summary>True when the contact is with a Fox (a Fox/Hound DXpedition) and worked the Hound way.</summary>
    public bool HoundMode { get; private init; }

    /// <summary>What Hound mode means for this contact right now, in one or two sentences. Empty outside Hound mode.</summary>
    public string HoundNote { get; private init; } = string.Empty;

    /// <summary>
    /// The Hound banner's headline while the contact runs: where the Fox is, where I transmit and for how long, such as
    /// "Fox at 612 Hz · You call at 1700 Hz, every slot · 1:24 left". Empty outside Hound mode and once it ends.
    /// </summary>
    public string HoundLine { get; private init; } = string.Empty;

    /// <summary>The Hound banner has a headline.</summary>
    public bool HasHoundLine => HoundLine.Length > 0;

    /// <summary>True while a Hound is still calling its Fox, so the 2-minute calling limit can be started again.</summary>
    public bool CanRestartHoundCall { get; private init; }

    /// <summary>Log now is enabled.</summary>
    public bool CanLogNow { get; private init; }

    /// <summary>The contact is still running.</summary>
    public bool Active { get; private init; }

    /// <summary>True when there are steps to show in the conversation strip.</summary>
    public bool HasSteps => Steps.Count > 0;

    /// <summary>True for the idle cards: no contact, so the card folds to one line and the band strip sits under it.</summary>
    public bool IsIdle { get; private init; }

    /// <summary>The card when no contact is running: nothing exchanged, no strip, contact buttons disabled.</summary>
    public static ContactPanelViewModel Idle => _idle.Value;

    private static readonly PerLanguage<ContactPanelViewModel> _idle = new(() => new()
    {
        Caption = Loc.T("Not in a contact"),
        Call = "—",
        IsIdle = true,
        Subline = Loc.T("Call a station in Next in line, or call CQ."),
        Sent = NotYet,
        Received = NotYet,
    });

    /// <summary>The idle card while Auto-call waits for a station it can call.</summary>
    public static ContactPanelViewModel IdleAutoCall => _idleAutoCall.Value;

    private static readonly PerLanguage<ContactPanelViewModel> _idleAutoCall = new(() => new()
    {
        Caption = Loc.T("Auto-call on"),
        Call = "—",
        IsIdle = true,
        Subline = Loc.T("Calls the next station in Next in line as soon as one can be called."),
        Sent = NotYet,
        Received = NotYet,
    });

    /// <summary>The idle card while calling CQ with no contact yet.</summary>
    public static ContactPanelViewModel IdleCallingCq => _idleCallingCq.Value;

    private static readonly PerLanguage<ContactPanelViewModel> _idleCallingCq = new(() => new()
    {
        Caption = Loc.T("Calling CQ"),
        Call = "—",
        IsIdle = true,
        Subline = Loc.T("Waiting for a station to answer."),
        Sent = NotYet,
        Received = NotYet,
    });

    /// <summary>PSK and RTTY: the idle card once my CQ has gone out and the radio is back on receive.</summary>
    public static ContactPanelViewModel CqListening => _cqListening.Value;

    private static readonly PerLanguage<ContactPanelViewModel> _cqListening = new(() => new()
    {
        Caption = Loc.T("CQ sent"),
        Call = "—",
        IsIdle = true,
        Subline = Loc.T("Back on receive. A station that answers in the next 2 minutes starts a contact. Call CQ sends another."),
        Sent = NotYet,
        Received = NotYet,
    });

    /// <summary>
    /// The idle card while calling CQ, with the CQs sent in a row that nobody answered: "Calling CQ · 5 with no answer".
    /// The same instance for 0.
    /// </summary>
    public static ContactPanelViewModel CallingCq(int unanswered) => unanswered <= 0 ? IdleCallingCq : new()
    {
        Caption = Loc.F("Calling CQ · {0} with no answer", unanswered),
        Call = "—",
        IsIdle = true,
        Subline = unanswered == 1 ? Loc.T("Waiting for a station to answer. 1 CQ sent so far with no answer.")
            : Loc.F("Waiting for a station to answer. {0} CQs in a row with no answer.", unanswered),
        Sent = NotYet,
        Received = NotYet,
    };

    /// <summary>The strip, one box per step in order.</summary>
    public IReadOnlyList<StepViewModel> Steps { get; private init; } = [];

    /// <summary>Builds the panel from a snapshot.</summary>
    public static ContactPanelViewModel From(ContactView c, SessionSnapshot s, DateTime nowUtc, DistanceUnit units, string? qrzName)
    {
        var station = s.Stations.FirstOrDefault(x => Callsign.EqualsCall(x.Call, c.DxCall));
        var need = s.Rank.Line.Concat(s.Rank.Watching).Concat(s.Rank.Worked).FirstOrDefault(x => Callsign.EqualsCall(x.Station.Call, c.DxCall))?.Need;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(qrzName)) parts.Add(qrzName);
        if (station is not null) parts.Add(StationText.Where(station, units));
        // Why it stopped, on the card itself: "N8WCR answered K1ABC instead. Stopped calling."
        if (c.Outcome == ContactOutcome.AnsweredOther) parts = [c.StatusText];
        // A contact is always FT8 or FT4 for now; one left over after a switch to a keyboard mode keeps FT8 timing.
        if (!ModeInfo.IsSlotted(s.Mode)) s = s with { Mode = Mode.Ft8 };
        var slotLen = ModeInfo.SlotLength(s.Mode);
        var currentSlot = SlotMath.SlotStart(nowUtc, s.Mode);
        var txIndex = TransmittingIndex(c, s, currentSlot);
        var steps = new List<StepViewModel>();
        for (var i = 0; i < c.Steps.Count; i++)
        {
            var st = c.Steps[i];
            var who = st.Mine ? Loc.T("You") : c.DxCall;
            var count = st.Count > 1 ? $" ×{st.Count}" : string.Empty;
            StepLook look;
            string time;
            string status;
            if (i == txIndex)
            {
                // The engine counts a message as sent when it starts, so a step on the air now is marked done; show it as sending.
                look = StepLook.Transmitting;
                time = Time(st.TimeUtc ?? currentSlot);
                var left = currentSlot + ModeInfo.TxEnd(s.Mode) - nowUtc;
                status = Loc.F("Sending{0} · {1} s left", count, Math.Max(0, (int)Math.Ceiling(left.TotalSeconds)));
            }
            else
            {
                switch (st.State)
                {
                    case StepState.Done:
                        look = StepLook.Done;
                        time = Time(st.TimeUtc);
                        status = (st.Mine ? Loc.T("Sent") : Loc.T("Received")) + count;
                        break;
                    case StepState.Now when st.Mine:
                        look = StepLook.Waiting;
                        // Name the slot it will really go in: after a click too late in my own slot that is two slots on.
                        var due = NextOwnSlot(c.MyParity, s.Mode, currentSlot, nowUtc);
                        time = due == currentSlot + slotLen ? string.Empty : Time(due);
                        status = (due == currentSlot + slotLen ? Loc.T("Sending next slot") : due == currentSlot ? Loc.T("Sending this slot") : Loc.F("Sending at {0}", Time(due))) + count;
                        break;
                    case StepState.Now:
                        // The reply is due in the slot after my last transmission. While that transmission is still on the air the
                        // reply is not being waited for yet, so it is not highlighted.
                        look = txIndex >= 0 && txIndex < i ? StepLook.Upcoming : StepLook.Waiting;
                        time = Time(ExpectedReply(c, i, s.Mode, currentSlot, slotLen));
                        status = (look == StepLook.Waiting ? Loc.T("Waiting for reply") : Loc.T("Expected")) + count;
                        break;
                    default:
                        look = StepLook.Upcoming;
                        time = string.Empty;
                        status = st.Mine ? (i == c.Steps.Count - 1 || (i == c.Steps.Count - 2 && !c.Steps[^1].Mine) ? Loc.T("Then logged") : Loc.T("Next")) : Loc.T("Expected");
                        break;
                }
            }
            steps.Add(new StepViewModel(i, st.Mine, who, time, st.Message, status, look,
                st.Mine && st.State == StepState.Upcoming && c.Outcome == ContactOutcome.InProgress));
        }
        return new ContactPanelViewModel
        {
            Caption = c.Caption,
            Call = c.DxCall,
            Need = need is { } n ? StationText.Need(n.Tag, s.Band) : string.Empty,
            NeedKind = need is { } n2 ? StationRowViewModel.KindOf(n2.Tag) : TextKind.Normal,
            Subline = string.Join(" · ", parts),
            Sent = c.ExchangeSent ?? (c.ReportSent is { } rs ? Report.Format(rs) : NotYet),
            Received = c.ExchangeReceived ?? (c.ReportReceived is { } rr ? Report.Format(rr) : NotYet),
            ReceivedLabel = c.Flow is ContactFlow.ContestAnswer or ContactFlow.ContestRun ? Loc.T("They sent") : Loc.T("You received"),
            ShowsReports = c.Flow is not (ContactFlow.ContestAnswer or ContactFlow.ContestRun),
            CanLogNow = c.CanLogNow,
            HoundMode = c.Flow == ContactFlow.Hound,
            HoundNote = c.Flow == ContactFlow.Hound ? HoundNoteFor(c) : string.Empty,
            HoundLine = c.Flow == ContactFlow.Hound ? HoundLineFor(c, s, nowUtc) : string.Empty,
            CanRestartHoundCall = c is { Flow: ContactFlow.Hound, Outcome: ContactOutcome.InProgress, Held: false, HoundCallEndsUtc: not null },
            Active = c.Outcome == ContactOutcome.InProgress,
            Steps = [.. steps.Select((x, i) => x with
            {
                First = i == 0,
                Last = i == steps.Count - 1,
                NextReached = i + 1 < steps.Count && steps[i + 1].Reached,
            })],
        };
    }

    /// <summary>
    /// Builds the panel for the mode the contact is in: <see cref="FromKeyboard"/> for PSK and RTTY (RST reports, no
    /// slots), else <see cref="From"/>. The Operate card and the phone use this, so both show a contact the same way.
    /// </summary>
    public static ContactPanelViewModel For(ContactView c, SessionSnapshot s, DateTime nowUtc, DistanceUnit units, string? qrzName)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(s);
        return ModeInfo.IsKeyboard(c.Mode ?? s.Mode) ? FromKeyboard(c, s, units, qrzName) : From(c, s, nowUtc, units, qrzName);
    }

    /// <summary>
    /// Builds the panel for a PSK or RTTY contact (docs/09-keyboard-modes.md section 7): the same strip, moved on by
    /// macros sent and text read rather than by slots, with RST reports.
    /// </summary>
    public static ContactPanelViewModel FromKeyboard(ContactView c, SessionSnapshot s, DistanceUnit units, string? qrzName)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(s);
        var station = s.Stations.FirstOrDefault(x => Callsign.EqualsCall(x.Call, c.DxCall));
        var need = s.Rank.Line.Concat(s.Rank.Watching).Concat(s.Rank.Worked).FirstOrDefault(x => Callsign.EqualsCall(x.Station.Call, c.DxCall))?.Need;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(qrzName)) parts.Add(qrzName);
        if (station is not null) parts.Add(StationText.Where(station, units));
        // The name and QTH the log will take: read from their text or clicked (docs/09-keyboard-modes.md section 7).
        if (s.Received?.Name is { Length: > 0 } name) parts.Add(Loc.F("Name {0}", name));
        if (s.Received?.Qth is { Length: > 0 } qth) parts.Add($"QTH {qth}");
        var active = c.Outcome == ContactOutcome.InProgress;
        // The next step of mine is the one on the air while transmitting, else the one Enter sends.
        var mineNext = active ? Enumerable.Range(0, c.Steps.Count).FirstOrDefault(i => c.Steps[i] is { Mine: true, State: not StepState.Done }, -1) : -1;
        var steps = new List<StepViewModel>();
        for (var i = 0; i < c.Steps.Count; i++)
        {
            var st = c.Steps[i];
            var who = st.Mine ? Loc.T("You") : c.DxCall;
            StepLook look;
            string status;
            if (st.State == StepState.Done)
            {
                look = StepLook.Done;
                status = st.Mine ? Loc.T("Sent") : Loc.T("Received");
            }
            else if (i == mineNext && s.KeyboardTx.Active)
            {
                look = StepLook.Transmitting;
                status = Loc.F("Sending · {0} characters left", s.KeyboardTx.Waiting.Length);
            }
            else if (!active)
            {
                // An ended contact (abandoned, say) waits for nothing.
                look = StepLook.Upcoming;
                status = st.Mine ? Loc.T("Not sent") : Loc.T("Not received");
            }
            else if (st.State == StepState.Now)
            {
                look = StepLook.Waiting;
                status = st.Mine ? (i == mineNext && s.NextMacro is { } k ? Loc.F("Enter sends F{0}", k) : Loc.T("Next")) : Loc.T("Waiting for reply");
            }
            else
            {
                look = StepLook.Upcoming;
                status = st.Mine ? (i == c.Steps.Count - 1 ? Loc.T("Then logged") : Loc.T("Next")) : Loc.T("Expected");
            }
            steps.Add(new StepViewModel(i, st.Mine, who, Time(st.TimeUtc), st.Message, status, look, false));
        }
        return new ContactPanelViewModel
        {
            Caption = $"{ModeInfo.Name(c.Mode ?? s.Mode)} · {c.Caption}",
            Call = c.DxCall,
            Need = need is { } n ? StationText.Need(n.Tag, s.Band) : string.Empty,
            NeedKind = need is { } n2 ? StationRowViewModel.KindOf(n2.Tag) : TextKind.Normal,
            Subline = string.Join(" · ", parts),
            Sent = c.ReportSent is { } rs ? rs.ToString(CultureInfo.InvariantCulture) : NotYet,
            Received = c.ReportReceived is { } rr ? rr.ToString(CultureInfo.InvariantCulture) : NotYet,
            CanLogNow = c.CanLogNow,
            Active = active,
            Steps = [.. steps.Select((x, i) => x with
            {
                First = i == 0,
                Last = i == steps.Count - 1,
                NextReached = i + 1 < steps.Count && steps[i + 1].Reached,
            })],
        };
    }

    // The mine step on the air now: the one still to send, or the one the engine already counted as sent in this slot.
    private static int TransmittingIndex(ContactView c, SessionSnapshot s, DateTime currentSlot)
    {
        if (!s.Transmitting || s.TransmittingMessage is null) return -1;
        for (var i = c.Steps.Count - 1; i >= 0; i--)
        {
            var st = c.Steps[i];
            if (!st.Mine || !string.Equals(st.Message, s.TransmittingMessage, StringComparison.Ordinal)) continue;
            if (st.State == StepState.Now || (st.State == StepState.Done && st.TimeUtc >= currentSlot)) return i;
        }
        return -1;
    }

    // The start of the slot my next transmission can go in: this one while its Tx start is still ahead, else the next of my parity.
    private static DateTime NextOwnSlot(SlotParity mine, Mode mode, DateTime currentSlot, DateTime nowUtc)
    {
        if (SlotMath.Parity(currentSlot, mode) == mine && nowUtc < currentSlot + TimeSpan.FromMilliseconds(ModeInfo.TxStartMilliseconds(mode))) return currentSlot;
        var next = currentSlot + ModeInfo.SlotLength(mode);
        return SlotMath.Parity(next, mode) == mine ? next : next + ModeInfo.SlotLength(mode);
    }

    // The slot after my last transmission before this step, or the next slot when I have not sent yet.
    private static DateTime ExpectedReply(ContactView c, int index, Mode mode, DateTime currentSlot, TimeSpan slotLen)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            if (c.Steps[i] is { Mine: true, TimeUtc: { } sent }) return SlotMath.SlotStart(sent, mode) + slotLen;
        }
        return currentSlot + slotLen;
    }

    // Calling: that Costas keeps sending the call every slot until the Fox answers or the limit runs out (as WSJT-X
    // does); answered: where the R-report goes and that the Fox's RR73 ends it. The figures are in HoundLineFor.
    private static string HoundNoteFor(ContactView c)
    {
        if (c.Outcome == ContactOutcome.Logged) return Loc.F("Worked as a Hound: {0}'s RR73 logged the contact, so no 73 was sent.", c.DxCall);
        if (c.Outcome != ContactOutcome.InProgress) return Loc.F("{0} is a DXpedition Fox, worked the Hound way. Call it again to keep trying.", c.DxCall);
        return c.ReportReceived is null
            ? Loc.F("{0} is a DXpedition Fox working several stations at once. Costas sends your call every slot, above 1000 Hz where it listens, for up to {1:0} minutes. Leave it running: the Fox answers when it gets to you.", c.DxCall, ContactEngine.HoundCallLimit.TotalMinutes)
            : c.SuperFox
                ? Loc.F("{0} answered. Costas sends your report where you have been calling (a SuperFox does not move its Hounds); its RR73 logs the contact, and no 73 is sent.", c.DxCall)
                : Loc.F("{0} answered. Costas sends your report on the Fox's frequency; its RR73 logs the contact, and no 73 is sent.", c.DxCall);
    }

    // "Fox at 612 Hz · You call at 1700 Hz, every slot · 1:24 left", or, once answered,
    // "Fox answered at 612 Hz · Your report goes at 612 Hz · its RR73 logs it". Empty once the contact ends.
    private static string HoundLineFor(ContactView c, SessionSnapshot s, DateTime nowUtc)
    {
        if (c.Outcome != ContactOutcome.InProgress) return string.Empty;
        if (c.ReportReceived is not null)
        {
            if (c.SuperFox) return Loc.F("SuperFox answered · Your report goes at {0} Hz · Its RR73 logs it", s.TxOffsetHz);
            var at = c.HoundReplyOffsetHz ?? c.DxOffsetHz;
            return at is { } hz ? Loc.F("Fox answered at {0} Hz · Your report goes at {1} Hz · Its RR73 logs it", hz, hz) : Loc.T("Fox answered · Its RR73 logs it");
        }
        var parts = new List<string>();
        if (c.DxOffsetHz is { } fox) parts.Add(c.SuperFox ? Loc.F("SuperFox at {0} Hz", fox) : Loc.F("Fox at {0} Hz", fox));
        parts.Add(Loc.F("You call at {0} Hz, every slot", s.TxOffsetHz));
        var left = c.HoundCallEndsUtc is { } end ? end - nowUtc : ContactEngine.HoundCallLimit;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        parts.Add(Loc.F("{0}:{1:00} left", (int)left.TotalMinutes, left.Seconds));
        return string.Join(" · ", parts);
    }

    private static string Time(DateTime? t) => t?.ToString("HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty;
}
