// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core.Localization;
using Ft8Client.Core.Contests;
using Ft8Client.Core.Encoding;
using Ft8Client.Core.Messages;
using Ft8Client.Core.Stations;
using Ft8Client.Core.Time;

namespace Ft8Client.Core.Contacts;

/// <summary>
/// The contact state machine (docs/04-domain-logic.md, section 7). Pure: time comes in with every call and nothing
/// here touches the radio. It never starts a contact by itself: <see cref="CallStation"/>, <see cref="CallCq"/> and
/// <see cref="AnswerCaller"/> are operator commands. Not thread-safe; the session calls it from one worker.
/// </summary>
public sealed class ContactEngine
{
    /// <summary>Window in which a repeated sign-off gets one more reply.</summary>
    public static readonly TimeSpan LateWindow = TimeSpan.FromMinutes(2);

    /// <summary>Maximum stations kept in Waiting for you.</summary>
    public const int MaxWaiting = 5;

    /// <summary>How long a caller stays in Waiting for you, and how long a stopped contact can be resumed.</summary>
    public static readonly TimeSpan WaitingWindow = TimeSpan.FromMinutes(5);

    /// <summary>How long a Hound keeps calling a Fox that has not answered (as in WSJT-X, which stops after 2 minutes).</summary>
    public static readonly TimeSpan HoundCallLimit = TimeSpan.FromMinutes(2);

    /// <summary>Slots a Hound keeps sending its R-report without the Fox's RR73 (WSJT-X's timeout of 11 slots).</summary>
    public const int HoundReportSlots = 11;

    /// <summary>
    /// How long a dismissed caller stays hidden after its last call. Each call it keeps sending restarts this, so a station
    /// that keeps calling stays dismissed; one that goes quiet for this long and calls again is shown again.
    /// </summary>
    public static readonly TimeSpan DismissQuiet = TimeSpan.FromMinutes(2);

    private readonly List<WaitingCaller> _waiting = [];
    private readonly Dictionary<string, DateTime> _dismissed = new(StringComparer.Ordinal);
    private ContactSettings _settings;
    private string _myCall;
    private string _myGrid;
    private Contact? _c;
    private Contact? _finished;
    private bool _cqRunning;
    private SlotParity _cqParity;
    private DateTime _lastInputUtc;
    private Finished? _lastLogged;
    private Stopped? _stopped;
    private string? _extraMessage;
    private SlotParity _extraParity;
    private bool _lastBeforeWatchdog;
    private int _unansweredCqs;

    /// <summary>Creates the engine.</summary>
    public ContactEngine(string myCall, string myGrid, ContactSettings settings, DateTime nowUtc)
    {
        _myCall = Callsign.Normalize(myCall);
        _myGrid = Grid.Grid4(myGrid) ?? string.Empty;
        _settings = settings;
        _lastInputUtc = nowUtc;
    }

    /// <summary>Raised when a contact should be logged.</summary>
    public event Action<ContactLogEntry>? Logged;

    /// <summary>
    /// Raised (with the DX call) when a station I am calling as an ordinary CQ turns out to be a Fox and the contact carries
    /// on as a Hound contact, so my calls must move to 1000 Hz or above.
    /// </summary>
    public event Action<string>? HoundStarted;

    /// <summary>My next contest serial number (RTTY Roundup sent from outside the US and Canada). The session sets it from the contest log.</summary>
    public int NextSerial { get; set; } = 1;

    /// <summary>The contest being run, or null.</summary>
    public ContestInfo? Contest => ContestInfo.Of(_settings.Contest);

    /// <summary>True while calling CQ.</summary>
    public bool CallingCq => _cqRunning;

    /// <summary>Parity used for CQ.</summary>
    public SlotParity CqParity => _cqParity;

    /// <summary>
    /// CQs sent in a row with no answer (owner request 2026-11-22, from user feedback). Counts each CQ that went out;
    /// back to 0 when a message goes to a station (someone answered, or the operator called one) and when a new CQ run
    /// starts.
    /// </summary>
    public int UnansweredCqs => _unansweredCqs;

    /// <summary>Why transmitting stopped by itself (the watchdog), until the operator acts again.</summary>
    public string? StopReason { get; private set; }

    /// <summary>Stations that called me, oldest first.</summary>
    public IReadOnlyList<WaitingCaller> Waiting => _waiting;

    /// <summary>True while a contact is in progress.</summary>
    public bool InContact => _c is not null;

    /// <summary>The DX station of the contact in progress.</summary>
    public string? DxCall => _c?.DxCall;

    /// <summary>The DX station's audio offset, for the decoder's receive frequency.</summary>
    public int? DxOffsetHz => _c?.DxOffset;

    /// <summary>True while a <see cref="ContactFlow.Hound"/> contact (with a Fox) is in progress.</summary>
    public bool InHoundContact => _c?.Flow == ContactFlow.Hound;

    /// <summary>
    /// Tells the engine which stations run Fox/Hound, so a Fox's report that the operator answers from Waiting for you
    /// continues as a Hound contact. Null treats no station as a Fox.
    /// </summary>
    public Func<string, bool>? IsFox { get; set; }

    /// <summary>
    /// Tells whether a Fox runs SuperFox. A Hound that works one sends its R-report where it has been calling, not on
    /// the frequency of the Fox's signal (WSJT-X does not move a Hound in SuperFox mode).
    /// </summary>
    public Func<string, bool>? IsSuperFox { get; set; }

    /// <summary>The DX station's grid, if known.</summary>
    public string? DxGrid => _c?.DxGrid;

    /// <summary>QSO progress 0 to 5 for jt9 a-priori decoding.</summary>
    public int QsoProgress => _c is null ? 0 : (_c.Flow, _c.Phase) switch
    {
        (ContactFlow.AnswerCq or ContactFlow.Hound or ContactFlow.ContestAnswer, 0) => 1,
        (ContactFlow.ContestAnswer, _) => 4,
        (ContactFlow.CalledCq, 2) => 2,
        (ContactFlow.CalledCq, _) => 4,
        (_, 2) => 3,
        _ => 5,
    };

    /// <summary>The contact shown in the top slot: the one in progress, or the one that just ended.</summary>
    public ContactView? View => (_c ?? _finished) is { } c ? ViewOf(c) : null;

    /// <summary>Updates my station and settings.</summary>
    public void Configure(string myCall, string myGrid, ContactSettings settings)
    {
        _myCall = Callsign.Normalize(myCall);
        _myGrid = Grid.Grid4(myGrid) ?? string.Empty;
        _settings = settings;
    }

    /// <summary>
    /// True while a message after a finished contact (the operator's free text, or one more 73) is waiting for my next
    /// slot. Starting a contact drops it, so anything Costas starts by itself waits for it.
    /// </summary>
    public bool ExtraPending => _extraMessage is not null;

    /// <summary>True once the Tx watchdog time has passed with no operator input.</summary>
    public bool WatchdogExpired(DateTime nowUtc) => nowUtc - _lastInputUtc >= TimeSpan.FromMinutes(_settings.WatchdogMinutes);

    /// <summary>Records operator input (key or click) for the watchdog.</summary>
    public void OperatorActivity(DateTime nowUtc)
    {
        _lastInputUtc = nowUtc;
        _lastBeforeWatchdog = false;
        StopReason = null;
    }

    /// <summary>
    /// Flow A: call a station (answering its CQ, or replying to its report if it called me first). When
    /// <paramref name="busyWith"/> names another station it is working right now, nothing is sent: the contact ends at
    /// once as <see cref="ContactOutcome.AnsweredOther"/> so the operator sees why, unless
    /// <see cref="ContactSettings.KeepCallingWhenBusy"/> is on, which calls it anyway. With <paramref name="fox"/> the
    /// station runs Fox/Hound: it is called as a Hound (<see cref="ContactFlow.Hound"/>), and since a Fox is always working
    /// someone, <paramref name="busyWith"/> is ignored. A call Costas starts itself (<paramref name="byOperator"/> false,
    /// "call when free") does not count as operator input for the watchdog.
    /// </summary>
    public void CallStation(string call, string? grid, int snr, SlotParity dxParity, int dxOffsetHz, DateTime nowUtc, string? busyWith = null,
                            bool fox = false, bool byOperator = true)
    {
        if (byOperator) OperatorActivity(nowUtc);
        call = Callsign.Normalize(call);
        _finished = null;
        _extraMessage = null;
        var flow = fox ? ContactFlow.Hound : Contest is not null ? ContactFlow.ContestAnswer : ContactFlow.AnswerCq;
        _c = new Contact(flow, call, Grid.Grid4(grid), SlotMath.Opposite(dxParity), Report.Clamp(snr), dxOffsetHz);
        if (flow == ContactFlow.ContestAnswer) _c.ExchangeSent = MyExchange(snr);
        _c.Steps.AddRange(StepsFor(_c));
        RemoveWaiting(call);
        _dismissed.Remove(call);
        if (_stopped is { } s && Callsign.EqualsCall(s.Contact.DxCall, call)) ForgetStopped();
        if (busyWith is not null && !fox && !_settings.KeepCallingWhenBusy)
        {
            _c.OtherCall = Callsign.Normalize(busyWith);
            _c.BusyAtStart = true;
            End(ContactOutcome.AnsweredOther, nowUtc, resume: false);
        }
    }

    /// <summary>
    /// Starts calling CQ in slots of the given parity. The contact that just ended leaves the top slot at once. A contact
    /// kept after Esc (<see cref="Hold"/>) is set aside: it leaves the top slot too, but its sign-off is still logged if
    /// it arrives while it could be resumed (nothing is sent for it).
    /// </summary>
    public void CallCq(SlotParity parity, DateTime nowUtc)
    {
        OperatorActivity(nowUtc);
        if (!_cqRunning) _unansweredCqs = 0;
        _cqRunning = true;
        _cqParity = parity;
        if (_c is { Held: true })
        {
            End(ContactOutcome.Abandoned, nowUtc, resume: false);
            _stopped = _stopped! with { ListenForSignoff = true };
        }
        if (_c is null) _finished = null;
    }

    /// <summary>Drops waiting callers whose call matches (a call just put on the block list). A contact in progress is kept.</summary>
    public void RemoveWaiting(Func<string, bool> match)
    {
        ArgumentNullException.ThrowIfNull(match);
        _waiting.RemoveAll(w => match(w.Call));
    }

    /// <summary>Stops calling CQ. A contact in progress continues.</summary>
    public void StopCq(DateTime nowUtc)
    {
        OperatorActivity(nowUtc);
        _cqRunning = false;
    }

    /// <summary>
    /// Answers a waiting caller now: report to a grid, R-report to a report. A station that replied after I stopped its
    /// contact resumes that contact, applying what it sent since.
    /// </summary>
    public bool AnswerCaller(string call, DateTime nowUtc)
    {
        OperatorActivity(nowUtc);
        var w = _waiting.FirstOrDefault(x => Callsign.EqualsCall(x.Call, call));
        if (w is null) return false;
        _finished = null;
        return Begin(w, nowUtc);
    }

    /// <summary>Marks a waiting caller to be answered when the current contact ends.</summary>
    public void AnswerAfterThisContact(string call, DateTime nowUtc)
    {
        OperatorActivity(nowUtc);
        var i = _waiting.FindIndex(x => Callsign.EqualsCall(x.Call, call));
        if (i >= 0) _waiting[i] = _waiting[i] with { AnswerAfter = true };
    }

    /// <summary>
    /// Takes a caller off Waiting for you without answering it. Nothing is sent. It stays off while it keeps calling and
    /// comes back only when it calls again after <see cref="DismissQuiet"/> without calling. Calling or answering it
    /// yourself ends the dismissal.
    /// </summary>
    public void DismissCaller(string call, DateTime nowUtc)
    {
        OperatorActivity(nowUtc);
        var w = _waiting.FirstOrDefault(x => Callsign.EqualsCall(x.Call, call));
        if (w is null) return;
        _waiting.Remove(w);
        _dismissed[Callsign.Normalize(w.Call)] = w.LastCalledUtc;
    }

    /// <summary>Sends the current step again in my next slot (or the final 73 again).</summary>
    public void Resend(DateTime nowUtc)
    {
        OperatorActivity(nowUtc);
        if (_c is not null)
        {
            _c.Held = false;
            _c.HeldUtc = null;
            _c.AwaitingReply = false;
            if (_c.StepTxCount > 0) _c.StepTxCount--; // an operator resend is not counted against the retry limit
        }
        else if (_finished is { } f && f.Logged && f.Flow != ContactFlow.Hound)
        {
            _extraMessage = Format(f, FinalIndex(f.Flow));
            _extraParity = f.MyParity;
        }
    }

    /// <summary>Logs the contact as it stands and ends it.</summary>
    public void LogNow(DateTime nowUtc)
    {
        OperatorActivity(nowUtc);
        if (_c is null)
        {
            if (_finished is { Logged: false } f && f.Outcome == ContactOutcome.Logged) DoLog(f, nowUtc);
            return;
        }
        if (!_c.Logged) DoLog(_c, nowUtc);
        End(ContactOutcome.Logged, nowUtc);
    }

    /// <summary>
    /// While a <see cref="ContactFlow.Hound"/> contact is still calling its Fox, starts the calling limit
    /// (<see cref="HoundCallLimit"/>) again from now, so the operator can keep calling without waiting for it to run out.
    /// Counts as operator input for the watchdog. Returns false, changing nothing, when there is no such limit running.
    /// </summary>
    public bool RestartHoundCallLimit(DateTime nowUtc)
    {
        if (_c is not { Flow: ContactFlow.Hound, Phase: 0, Outcome: ContactOutcome.InProgress, Held: false, StepStartedUtc: not null } c) return false;
        OperatorActivity(nowUtc);
        c.StepStartedUtc = nowUtc;
        return true;
    }

    /// <summary>Ends the contact immediately; logs nothing. Calling CQ stops too.</summary>
    public void Abandon(DateTime nowUtc)
    {
        OperatorActivity(nowUtc);
        _cqRunning = false;
        _extraMessage = null;
        if (_c is not null) End(ContactOutcome.Abandoned, nowUtc, resume: false);
    }

    /// <summary>Halt Tx: stops transmitting and sequencing (same as abandon).</summary>
    public void Halt(DateTime nowUtc) => Abandon(nowUtc);

    /// <summary>True while the contact is kept but nothing is sent (see <see cref="Hold"/>).</summary>
    public bool Holding => _c?.Held == true;

    /// <summary>
    /// How many slots after the one with the first Esc a kept contact waits for the DX station's sign-off before it
    /// closes by itself (owner decision 2026-11-24: about a minute on FT8). A sign-off after that still shows as a reply
    /// after stopping, which the operator can answer to log it.
    /// </summary>
    public const int HeldSlots = 4;

    /// <summary>
    /// Stops transmitting but keeps the contact (the operator's first Esc): the DX station's replies are still read, so
    /// a sign-off that completes the contact is logged and ends it with nothing more sent. Resend or a step jump carries
    /// on transmitting; <see cref="Abandon"/> ends it.
    /// </summary>
    public void Hold(DateTime nowUtc)
    {
        OperatorActivity(nowUtc);
        _cqRunning = false;
        _extraMessage = null;
        if (_c is not null)
        {
            _c.Held = true;
            _c.HeldUtc ??= nowUtc;
        }
    }

    // A kept contact whose wait is over: closed as if abandoned, so a late sign-off is still offered as a reply after
    // stopping. Called once the slot's decodes are applied (and, as a backstop when no decodes come, at a slot start).
    private void ExpireHeld(DateTime slotStartUtc, Mode mode, DateTime nowUtc, int slots)
    {
        if (_c is not { Held: true, HeldUtc: { } held }) return;
        var len = ModeInfo.SlotLength(mode);
        if (slotStartUtc < SlotMath.SlotStart(held, mode) + slots * len) return;
        End(ContactOutcome.Abandoned, nowUtc, resume: false);
    }

    /// <summary>Manual override: jump the sequence to one of my upcoming steps.</summary>
    public bool JumpTo(int stepIndex, DateTime nowUtc)
    {
        OperatorActivity(nowUtc);
        if (_c is null || stepIndex < 0 || stepIndex >= _c.Steps.Count || !_c.Steps[stepIndex].Mine || stepIndex <= _c.Phase) return false;
        if (stepIndex == 0) return false;
        _c.Held = false;
        _c.HeldUtc = null;
        for (var i = _c.Phase; i < stepIndex; i++) _c.Steps[i] = _c.Steps[i] with { State = StepState.Done };
        SetPhase(_c, stepIndex);
        return true;
    }

    /// <summary>
    /// Applies the decodes of a received slot. Only messages from the DX station addressed to my call advance the
    /// contact; other messages to me go to Waiting for you.
    /// </summary>
    public void OnDecodes(DateTime slotStartUtc, Mode mode, IReadOnlyList<HeardMessage> heard, DateTime nowUtc)
    {
        var parity = SlotMath.Parity(slotStartUtc, mode);
        BecomeHound(heard);
        var toMe = new List<(HeardMessage H, ParsedMessage M)>();
        foreach (var h in heard)
        {
            if (h.Decode.LowConfidence) continue;
            foreach (var part in h.Message.Expand())
            {
                var m = FromFox(h, part);
                if (m.SenderCall is null || !m.IsAddressedTo(_myCall)) continue;
                if (m.To is { } t && !Callsign.EqualsCall(t.Call, _myCall)) continue;
                toMe.Add((h, m));
            }
        }
        DropMovedOn(heard, toMe, slotStartUtc);

        if (_c is not null)
        {
            foreach (var (h, m) in toMe.Where(x => Callsign.EqualsCall(x.M.SenderCall, _c.DxCall)))
            {
                Advance(_c, m, slotStartUtc, nowUtc, h);
                if (_c is null) break;
            }
            // Held: nothing more goes out, so a contact the DX's sign-off has just logged is finished.
            if (_c is { Held: true, Logged: true }) End(ContactOutcome.Logged, nowUtc, resume: false);
            // The last slot it waits for has been decoded with no sign-off: it closes.
            ExpireHeld(slotStartUtc, mode, nowUtc, HeldSlots);
        }
        else
        {
            LateSignoff(toMe, slotStartUtc);
        }

        // I answered its CQ and it has not replied to me, but it was heard working someone else: it picked another
        // caller, so stop calling it rather than keep sending into its contact. The operator can choose to keep calling
        // (KeepCallingWhenBusy), as WSJT-X does; the retry limit and the watchdog still end it.
        if (!_settings.KeepCallingWhenBusy && _c is { Flow: ContactFlow.AnswerCq or ContactFlow.ContestAnswer, Phase: 0, ReportReceived: null, ExchangeReceived: null } a &&
            AnsweredOther(a, heard) is { } other)
        {
            a.OtherCall = other;
            End(ContactOutcome.AnsweredOther, nowUtc);
        }

        // Answer the first caller to my CQ.
        if (_c is null && _cqRunning && parity != _cqParity)
        {
            var first = Contest is { } contest
                ? toMe.FirstOrDefault(x => ContestExchange.Read(contest, x.M) is { Roger: false })
                : toMe.FirstOrDefault(x => Opens(x.M.Kind));
            if (first.M is not null)
            {
                // Past the cap too: a caller to my CQ is answered even when the waiting list is full, and even if it was
                // dismissed earlier: calling CQ invites anyone.
                _dismissed.Remove(Callsign.Normalize(first.M.SenderCall!));
                AddWaiting(first.H, first.M, parity, slotStartUtc, ignoreCap: true);
                var w = _waiting.First(x => Callsign.EqualsCall(x.Call, first.M.SenderCall));
                StartFromCaller(w);
            }
        }

        if (_stopped is { } old && nowUtc - old.EndedUtc > WaitingWindow) ForgetStopped();
        foreach (var (h, m) in toMe)
        {
            if (_c is not null && Callsign.EqualsCall(m.SenderCall, _c.DxCall)) continue;
            if (StillDismissed(m.SenderCall!, slotStartUtc))
            {
                // A late sign-off of a stopped contact is still logged; it just does not come back to Calling you.
                if (_stopped is { } d && Callsign.EqualsCall(m.SenderCall, d.Contact.DxCall)
                    && d.LogsSignoffIn(slotStartUtc) && _settings.AutoLog && CompletesHeld(d.Contact, m))
                    LogSetAside(d.Contact, m, slotStartUtc, nowUtc);
                continue;
            }
            if (_lastLogged is { } l && Callsign.EqualsCall(m.SenderCall, l.DxCall) && nowUtc - l.LoggedUtc < LateWindow) continue;
            if (_stopped is { } s && Callsign.EqualsCall(m.SenderCall, s.Contact.DxCall))
            {
                if (s.LogsSignoffIn(slotStartUtc) && _settings.AutoLog && CompletesHeld(s.Contact, m))
                {
                    LogSetAside(s.Contact, m, slotStartUtc, nowUtc);
                    continue;
                }
                s.Late.Add((m, slotStartUtc, h));
                AddWaiting(h, m, parity, slotStartUtc, afterStop: true);
                continue;
            }
            AddWaiting(h, m, parity, slotStartUtc);
        }
        _waiting.RemoveAll(w => nowUtc - w.LastCalledUtc > WaitingWindow);
    }

    /// <summary>
    /// What to send in the slot starting at <paramref name="slotStartUtc"/>, or null. Ends the contact as
    /// <see cref="ContactOutcome.NoReply"/> when the retry limit is reached, and stops everything when the watchdog expires.
    /// </summary>
    public TxPlan? PlanTransmission(DateTime slotStartUtc, Mode mode, DateTime nowUtc)
    {
        var parity = SlotMath.Parity(slotStartUtc, mode);
        var wantsTx = _c is not null || _cqRunning || _extraMessage is not null;
        if (!wantsTx) return null;

        var watchdogExpired = WatchdogExpired(nowUtc);
        if (watchdogExpired && (_c is not null ? Answered(_c) : _lastBeforeWatchdog))
        {
            // Owner decision 2026-10-20: a contact the other station is answering runs to its end (still bounded by
            // the retry limit), including a free text queued after it, so the watchdog never cuts it off halfway.
            // Nothing new starts after it.
            _cqRunning = false;
            _lastBeforeWatchdog = true;
        }
        else if (watchdogExpired)
        {
            _cqRunning = false;
            _extraMessage = null;
            if (_c is not null) End(ContactOutcome.Watchdog, nowUtc, resume: false);
            StopReason = Loc.T("Stopped by watchdog");
            return null;
        }

        if (_c is not null)
        {
            if (_c.Held)
            {
                // Backstop when the decodes stop coming (no audio): a slot later than the decode would have closed it.
                ExpireHeld(slotStartUtc, mode, nowUtc, HeldSlots + 2);
                return null;
            }
            if (parity != _c.MyParity) return null;
            if (_c.Phase >= _c.Steps.Count || !_c.Steps[_c.Phase].Mine) return null;
            if (_c.Flow == ContactFlow.Hound) return PlanHound(_c, slotStartUtc, mode, nowUtc);
            var isFinal = IsFinalCourtesy(_c, _c.Phase);
            if (!isFinal && _c.StepTxCount >= 1 + _settings.RetryLimit)
            {
                // The DX station's reply to my last attempt is in the slot that has just ended, and its decode is
                // usually applied after this slot starts: a sign-off in it still logs the contact.
                var answerSlot = slotStartUtc - ModeInfo.SlotLength(mode);
                End(ContactOutcome.NoReply, nowUtc);
                if (_stopped is { } s) _stopped = s with { SignoffSlotUtc = answerSlot };
                return _c is null ? PlanTransmission(slotStartUtc, mode, nowUtc) : null;
            }
            if (isFinal && _c.StepTxCount >= 1) return null;
            _c.AwaitingReply = false;
            return new TxPlan(slotStartUtc, _c.Steps[_c.Phase].Message, _c.DxCall, _c.DxOffset);
        }

        if (_extraMessage is not null && parity == _extraParity)
        {
            return new TxPlan(slotStartUtc, _extraMessage, _lastLogged?.DxCall ?? _finished?.DxCall, null);
        }

        if (_cqRunning && parity == _cqParity) return new TxPlan(slotStartUtc, CqMessage(), null, null);
        return null;
    }

    /// <summary>Records that a planned message went out (time on, logging on RR73 in flow B, 73 sent once).</summary>
    public void OnTransmitted(TxPlan plan, DateTime startedUtc)
    {
        if (_extraMessage is not null && plan.Message == _extraMessage)
        {
            _extraMessage = null;
            return;
        }
        if (plan.DxCall is null && plan.Message.StartsWith("CQ ", StringComparison.Ordinal))
        {
            _unansweredCqs++;
            return;
        }
        if (_c is null || plan.DxCall is null || !Callsign.EqualsCall(plan.DxCall, _c.DxCall)) return;
        var step = _c.Steps[_c.Phase];
        if (plan.Message != step.Message) return;
        _unansweredCqs = 0;
        _c.TimeOnUtc ??= startedUtc;
        if (_c.StepTxCount == 0) _c.StepStartedUtc = startedUtc;
        _c.StepTxCount++;
        _c.AwaitingReply = true;
        _c.Steps[_c.Phase] = step with { Count = step.Count + 1, TimeUtc = startedUtc };

        if (_c.Flow == ContactFlow.ContestAnswer && _c.Phase == 2)
        {
            // Contest, answering: logged when RR73 has been transmitted, as WSJT-X does; their 73 is not waited for.
            _c.Steps[2] = _c.Steps[2] with { State = StepState.Done };
            if (_settings.AutoLog) DoLog(_c, startedUtc);
            End(ContactOutcome.Logged, startedUtc);
        }
        else if (_c.Flow == ContactFlow.CalledCq && _c.Phase == 4)
        {
            // Flow B: logged when RR73 has been transmitted. DX's 73 is optional and not waited for.
            _c.Steps[4] = _c.Steps[4] with { State = StepState.Done };
            if (_settings.AutoLog) DoLog(_c, startedUtc);
            End(ContactOutcome.Logged, startedUtc);
        }
        else if (IsFinalCourtesy(_c, _c.Phase))
        {
            _c.Steps[_c.Phase] = _c.Steps[_c.Phase] with { State = StepState.Done };
            var parity = _c.MyParity;
            End(ContactOutcome.Logged, startedUtc);
            if (_c is null && OutgoingMessages.FreeTextAfter(_settings) is { } free)
            {
                // The operator's free text goes once, in my next slot, unless another contact has started.
                _extraMessage = free;
                _extraParity = parity;
            }
        }
    }

    /// <summary>Clears the ended contact from the top slot (one slot after it ended).</summary>
    public void ClearFinished() => _finished = null;

    // The DX station's sign-off that would have logged a held contact (see Advance and AdvanceHound).
    private static bool CompletesHeld(Contact c, ParsedMessage m) => c.Phase == 2 && (c.Flow == ContactFlow.Hound
        ? m.Kind == MessageKind.RogerBye
        : c.Flow is not (ContactFlow.CalledCq or ContactFlow.ContestAnswer) && m.Kind is MessageKind.RogerBye or MessageKind.Roger or MessageKind.Bye);

    // Logs a held contact that calling CQ set aside, without showing it in the top slot again or sending anything.
    private void LogSetAside(Contact c, ParsedMessage m, DateTime slotUtc, DateTime nowUtc)
    {
        MarkReceived(c, 3, m.Text, slotUtc);
        c.Outcome = ContactOutcome.Logged;
        DoLog(c, nowUtc);
        ForgetStopped();
        RemoveWaiting(c.DxCall);
    }

    private static bool IsFinalCourtesy(Contact c, int phase) => c.Flow is not (ContactFlow.CalledCq or ContactFlow.ContestAnswer) && phase == 4;

    // The index of my last message: RR73 when I answered in a contest, else the 73 (or RR73) at index 4.
    private static int FinalIndex(ContactFlow flow) => flow == ContactFlow.ContestAnswer ? 2 : 4;

    private bool Advance(Contact c, ParsedMessage m, DateTime slotUtc, DateTime nowUtc, HeardMessage? heard = null)
    {
        if (c.Flow == ContactFlow.Hound) return AdvanceHound(c, m, slotUtc, nowUtc, heard);
        if (c.Flow == ContactFlow.ContestAnswer) return AdvanceContestAnswer(c, m, slotUtc);
        if (c.Flow == ContactFlow.ContestRun && Contest is { } contest && ContestExchange.Read(contest, m) is { Roger: false })
        {
            // They sent their exchange again: they did not copy my R and exchange, so send it again.
            if (c.Phase == 2)
            {
                Count(c, 1, slotUtc);
                c.AwaitingReply = false;
            }
            return false;
        }
        if (c.Flow == ContactFlow.CalledCq)
        {
            switch (m.Kind)
            {
                case MessageKind.RogerReport when c.Phase == 2:
                    c.ReportReceived = m.Report;
                    MarkReceived(c, 3, m.Text, slotUtc);
                    SetPhase(c, 4);
                    return true;
                case MessageKind.RogerReport when c.Phase == 4:
                    Count(c, 3, slotUtc);
                    c.AwaitingReply = false;
                    return false;
                case MessageKind.GridReply or MessageKind.Bare when c.Phase == 2:
                    Count(c, 1, slotUtc); // they did not copy my report: resend it
                    c.AwaitingReply = false;
                    return false;
                default:
                    return false;
            }
        }

        // Flow A and flow B with the grid skipped.
        switch (m.Kind)
        {
            case MessageKind.Report when c.Phase == 0 && c.Flow == ContactFlow.AnswerCq:
                c.ReportReceived = m.Report;
                MarkReceived(c, 1, m.Text, slotUtc);
                SetPhase(c, 2);
                return true;
            case MessageKind.Report when c.Phase == 2:
                Count(c, 1, slotUtc); // they repeated their report: resend my R-report
                c.AwaitingReply = false;
                return false;
            case MessageKind.RogerBye or MessageKind.Roger or MessageKind.Bye when c.Phase == 2:
                MarkReceived(c, 3, m.Text, slotUtc);
                if (_settings.AutoLog) DoLog(c, nowUtc);
                SetPhase(c, 4);
                return true;
            case MessageKind.RogerBye or MessageKind.Roger or MessageKind.Bye when c.Phase == 4:
                Count(c, 3, slotUtc);
                if (c.StepTxCount >= 1)
                {
                    // A repeated sign-off after my 73: one more 73.
                    c.StepTxCount = 0;
                }
                return false;
            default:
                return false;
        }
    }

    // Contest, I answered a CQ: their R and exchange moves me to RR73; anything else waits (the retry limit applies).
    private bool AdvanceContestAnswer(Contact c, ParsedMessage m, DateTime slotUtc)
    {
        if (Contest is not { } contest || ContestExchange.Read(contest, m) is not { Roger: true } x) return false;
        if (c.Phase != 0) return false;
        c.ExchangeReceived = x.Exchange;
        MarkReceived(c, 1, m.Text, slotUtc);
        SetPhase(c, 2);
        return true;
    }

    // A Hound (WSJT-X mainwindow.cpp, hound_reply and the RR73 check before it): the Fox's report, alone or in a
    // multi-answer message, moves me to my R-report on the frequency it answered on, with its SNR as my report; a
    // repeated report keeps me sending it; RR73 logs and ends the contact with nothing more sent.
    private bool AdvanceHound(Contact c, ParsedMessage m, DateTime slotUtc, DateTime nowUtc, HeardMessage? heard)
    {
        switch (m.Kind)
        {
            case MessageKind.Report when c.Phase is 0 or 2:
                c.ReportReceived = m.Report;
                c.ReportReceivedUtc = slotUtc;
                if (heard is not null)
                {
                    c.TxOffset = IsSuperFox?.Invoke(c.DxCall) == true ? null : heard.Decode.OffsetHz;
                    c.ReportSent = Report.Clamp(heard.Decode.Snr);
                }
                c.Steps[2] = c.Steps[2] with { Message = OutgoingMessages.Report(c.DxCall, _myCall, "R" + Report.Format(c.ReportSent)) };
                if (c.Phase == 0)
                {
                    MarkReceived(c, 1, m.Text, slotUtc);
                    SetPhase(c, 2);
                    return true;
                }
                Count(c, 1, slotUtc); // it did not copy my R-report: keep sending it
                c.AwaitingReply = false;
                return false;
            case MessageKind.RogerBye when c.Phase == 2:
                MarkReceived(c, 3, m.Text, slotUtc);
                if (_settings.AutoLog) DoLog(c, nowUtc);
                c.Steps[2] = c.Steps[2] with { State = StepState.Done };
                c.Phase = 3;
                End(ContactOutcome.Logged, nowUtc, resume: false);
                return true;
            default:
                return false;
        }
    }

    // A station I am still calling as an ordinary CQ turns out to be a Fox (it was only heard calling CQ when I clicked
    // Call, and now shows a Fox's signs): carry on as a Hound, as if it had been recognised when I called it. My calls
    // so far stay counted, and the Hound's 2-minute calling limit starts now.
    private void BecomeHound(IReadOnlyList<HeardMessage> heard)
    {
        if (_c is not { Flow: ContactFlow.AnswerCq, Phase: 0, Outcome: ContactOutcome.InProgress, ReportReceived: null } a) return;
        if (IsFox?.Invoke(a.DxCall) != true && !FoxSigns.Senders(heard).Contains(a.DxCall)) return;
        var c = new Contact(ContactFlow.Hound, a.DxCall, a.DxGrid, a.MyParity, a.ReportSent, a.DxOffset)
        {
            TimeOnUtc = a.TimeOnUtc, Held = a.Held, AwaitingReply = a.AwaitingReply,
        };
        c.Steps.AddRange(StepsFor(c));
        c.Steps[0] = a.Steps[0];
        _c = c;
        HoundStarted?.Invoke(c.DxCall);
    }

    // Calling: up to HoundCallLimit from my first call. R-report: up to HoundReportSlots from the Fox's latest report.
    private TxPlan? PlanHound(Contact c, DateTime slotStartUtc, Mode mode, DateTime nowUtc)
    {
        var expired = c.Phase == 0
            ? c.StepStartedUtc is { } first && slotStartUtc - first >= HoundCallLimit
            : c.ReportReceivedUtc is { } rpt && slotStartUtc - rpt >= HoundReportSlots * ModeInfo.SlotLength(mode);
        if (expired)
        {
            End(ContactOutcome.NoReply, nowUtc, resume: false);
            // The Fox's slot that has just ended may still hold its RR73 to my last R-report (see PlanTransmission).
            if (c.Phase == 2 && _stopped is { } s) _stopped = s with { SignoffSlotUtc = slotStartUtc - ModeInfo.SlotLength(mode) };
            return null;
        }
        c.AwaitingReply = false;
        return new TxPlan(slotStartUtc, c.Steps[c.Phase].Message, c.DxCall, c.DxOffset, c.Phase == 2 ? c.TxOffset : null);
    }

    // In a Hound contact, a multi-answer message whose sender hash did not resolve is the Fox's: it is the station I am
    // working, and WSJT-X also reads these by position without checking the Fox's call.
    private ParsedMessage FromFox(HeardMessage h, ParsedMessage m) =>
        _c is { Flow: ContactFlow.Hound } c && h.Message.Kind == MessageKind.DxpeditionMulti && m.From is { Unresolved: true }
            ? m with { From = new CallToken(c.DxCall, Hashed: true, Unresolved: false) }
            : m;

    // The call the DX station started a contact with in these decodes, when it is not me.
    private string? AnsweredOther(Contact c, IReadOnlyList<HeardMessage> heard)
    {
        string? other = null;
        foreach (var h in heard)
        {
            if (h.Decode.LowConfidence) continue;
            foreach (var m in h.Message.Expand())
            {
                if (!Callsign.EqualsCall(m.SenderCall, c.DxCall)) continue;
                if (m.IsAddressedTo(_myCall)) return null; // it is also working me (a multi-stream DXpedition, say)
                // A report or a grid starts a contact; a sign-off (RR73, 73) only finishes an earlier one.
                if (m.To is { Unresolved: false } to &&
                    m.Kind is MessageKind.Report or MessageKind.RogerReport or MessageKind.GridReply or MessageKind.ContestExchange)
                    other ??= to.Call;
            }
        }
        return other;
    }

    private void LateSignoff(List<(HeardMessage H, ParsedMessage M)> toMe, DateTime slotUtc)
    {
        if (_lastLogged is not { } l || slotUtc - l.LoggedUtc >= LateWindow) return;
        foreach (var (_, m) in toMe)
        {
            if (!Callsign.EqualsCall(m.SenderCall, l.DxCall) || l.Flow == ContactFlow.Hound) continue;
            if (l.Flow == ContactFlow.ContestAnswer)
            {
                // They sent R and their exchange again: my RR73 was not copied, so it goes once more.
                if (m is { Kind: MessageKind.ContestExchange, Roger: true })
                {
                    _extraMessage = Format(l.Contact, 2);
                    _extraParity = l.MyParity;
                }
                continue;
            }
            // After my RR73, their 73 is the normal answer, not a repeat.
            var signedOffRr73 = Format(l.Contact, 4).EndsWith(" RR73", StringComparison.Ordinal);
            if (l.Flow != ContactFlow.CalledCq && (m.Kind is MessageKind.RogerBye or MessageKind.Roger || (m.Kind == MessageKind.Bye && !signedOffRr73)))
            {
                _extraMessage = Format(l.Contact, 4);
                _extraParity = l.MyParity;
            }
            else if (l.Flow == ContactFlow.CalledCq && m.Kind == MessageKind.RogerReport)
            {
                _extraMessage = Format(l.Contact, 4);
                _extraParity = l.MyParity;
            }
        }
    }

    private void StartFromCaller(WaitingCaller w)
    {
        var parity = SlotMath.Opposite(w.Parity);
        _extraMessage = null;
        if (w.Kind == MessageKind.Report && IsFox?.Invoke(w.Call) == true)
        {
            // A Fox's report with no Hound contact running (I stopped calling it): my R-report on its frequency.
            var c = new Contact(ContactFlow.Hound, w.Call, w.Grid, parity, Report.Clamp(w.Snr), w.OffsetHz)
            {
                ReportReceived = w.Report, ReportReceivedUtc = w.LastCalledUtc,
                TxOffset = IsSuperFox?.Invoke(w.Call) == true ? null : w.OffsetHz,
            };
            c.Steps.AddRange(StepsFor(c));
            c.Steps[0] = c.Steps[0] with { State = StepState.Done };
            MarkReceived(c, 1, OutgoingMessages.FromDx(w.Call, _myCall, Report.Format(w.Report ?? 0)), w.LastCalledUtc);
            SetPhase(c, 2);
            _c = c;
        }
        else if (Contest is not null && (w.Exchange ?? (w.Kind == MessageKind.GridReply && Contest.Exchange == ContestExchangeKind.Grid ? w.Grid : null)) is { } theirs)
        {
            var c = new Contact(ContactFlow.ContestRun, w.Call, Grid.Grid4(w.Grid), parity, Report.Clamp(w.Snr), w.OffsetHz)
            {
                ExchangeReceived = theirs, ExchangeSent = MyExchange(w.Snr),
            };
            c.Steps.AddRange(StepsFor(c));
            c.Steps[0] = c.Steps[0] with { State = StepState.Done };
            MarkReceived(c, 1, w.LastMessage ?? $"{_myCall} {Dx(w.Call)} {theirs}", w.LastCalledUtc);
            SetPhase(c, 2);
            _c = c;
        }
        else if (w.Kind == MessageKind.Report)
        {
            var c = new Contact(ContactFlow.CalledCqSkippedGrid, w.Call, w.Grid, parity, Report.Clamp(w.Snr), w.OffsetHz) { ReportReceived = w.Report };
            c.Steps.AddRange(StepsFor(c));
            c.Steps[0] = c.Steps[0] with { State = StepState.Done };
            MarkReceived(c, 1, OutgoingMessages.FromDx(w.Call, _myCall, Report.Format(w.Report ?? 0)), w.LastCalledUtc);
            SetPhase(c, 2);
            _c = c;
        }
        else
        {
            var c = new Contact(ContactFlow.CalledCq, w.Call, w.Grid, parity, Report.Clamp(w.Snr), w.OffsetHz);
            c.Steps.AddRange(StepsFor(c));
            c.Steps[0] = c.Steps[0] with { State = StepState.Done };
            MarkReceived(c, 1, w.LastMessage ?? OutgoingMessages.FromDx(w.Call, _myCall, w.Grid ?? string.Empty), w.LastCalledUtc);
            SetPhase(c, 2);
            _c = c;
        }
        RemoveWaiting(w.Call);
        if (_stopped is { } s && Callsign.EqualsCall(s.Contact.DxCall, w.Call)) ForgetStopped();
    }

    private bool Begin(WaitingCaller w, DateTime nowUtc)
    {
        if (w.AfterStop && _stopped is { } s && Callsign.EqualsCall(s.Contact.DxCall, w.Call))
        {
            Resume(s, nowUtc);
            return true;
        }
        if (!Opens(w.Kind) && w.Kind != MessageKind.ContestExchange) return false;
        StartFromCaller(w);
        return true;
    }

    // Picks a stopped contact up where it ended and applies what the station sent since, as if it had arrived in time.
    private void Resume(Stopped s, DateTime nowUtc)
    {
        var c = s.Contact;
        _stopped = null;
        if (ReferenceEquals(_finished, c)) _finished = null;
        c.Outcome = ContactOutcome.InProgress;
        c.StepTxCount = 0;
        c.AwaitingReply = false;
        _extraMessage = null; // a free text or extra 73 queued meanwhile belonged to another station
        _c = c;
        foreach (var (m, slot, heard) in s.Late)
        {
            Advance(c, m, slot, nowUtc, heard);
            if (_c is null) break;
        }
        RemoveWaiting(c.DxCall);
    }

    // A stopped contact can no longer be resumed: its late replies become ordinary callers, or go if they are sign-offs.
    private void ForgetStopped()
    {
        if (_stopped is not { } s) return;
        _stopped = null;
        var i = _waiting.FindIndex(x => x.AfterStop && Callsign.EqualsCall(x.Call, s.Contact.DxCall));
        if (i < 0) return;
        if (Opens(_waiting[i].Kind) || _waiting[i].Exchange is not null)
            _waiting[i] = _waiting[i] with { AfterStop = false };
        else _waiting.RemoveAt(i);
    }

    private void End(ContactOutcome outcome, DateTime nowUtc, bool resume = true)
    {
        if (_c is null) return;
        _c.Outcome = outcome;
        if (outcome == ContactOutcome.Logged)
        {
            _lastLogged = new Finished(_c.DxCall, _c.Flow, _c.MyParity, _c.LoggedUtc ?? nowUtc, _c);
        }
        else
        {
            ForgetStopped();
            _stopped = new Stopped(_c, nowUtc, []);
        }
        _finished = _c;
        _c = null;
        if (_lastBeforeWatchdog)
        {
            resume = false;
            StopReason = Loc.T("Stopped by watchdog");
        }
        if (!resume) return;
        var next = _waiting.FirstOrDefault(w => w.AnswerAfter) ?? (outcome == ContactOutcome.Logged ? NextInTurn() : null);
        if (next is not null) Begin(next, nowUtc);
    }

    // Answer all in turn: the caller that has waited longest and sent something a contact can start from.
    private WaitingCaller? NextInTurn() => !_settings.AnswerAllInTurn ? null
        : _waiting.Where(w => !w.AfterStop && Opens(w.Kind))
                  .OrderBy(w => w.FirstCalledUtc).FirstOrDefault();

    private void DoLog(Contact c, DateTime nowUtc)
    {
        if (c.Logged) return;
        c.Logged = true;
        c.LoggedUtc = nowUtc;
        var contest = c.Flow is ContactFlow.ContestAnswer or ContactFlow.ContestRun;
        if (contest && Contest is { } info && ContestExchange.SendsSerial(info, _settings.ContestExchange)) NextSerial++;
        var grid = c.DxGrid ?? (Contest?.Exchange == ContestExchangeKind.Grid ? Grid.Grid4(c.ExchangeReceived) : null);
        Logged?.Invoke(new ContactLogEntry(c.DxCall, grid, contest ? null : c.ReportSent, c.ReportReceived, c.TimeOnUtc ?? nowUtc, nowUtc,
            contest ? c.ExchangeSent : null, contest ? c.ExchangeReceived : null));
    }

    private static void SetPhase(Contact c, int phase)
    {
        if (c.Phase < c.Steps.Count && c.Steps[c.Phase].Count > 0) c.Steps[c.Phase] = c.Steps[c.Phase] with { State = StepState.Done };
        c.Phase = phase;
        c.StepTxCount = 0;
        c.StepStartedUtc = null;
        c.AwaitingReply = false;
    }

    // True once the other station has sent me something in this contact.
    private static bool Answered(Contact c) => c.Steps.Exists(s => !s.Mine && s.State == StepState.Done);

    private static void MarkReceived(Contact c, int index, string text, DateTime utc) =>
        c.Steps[index] = c.Steps[index] with { Message = text, State = StepState.Done, Count = c.Steps[index].Count + 1, TimeUtc = utc };

    private static void Count(Contact c, int index, DateTime utc) =>
        c.Steps[index] = c.Steps[index] with { Count = c.Steps[index].Count + 1, TimeUtc = utc };

    // A station replying after I stopped its contact is always kept, whatever it sent, so the operator sees it.
    private void AddWaiting(HeardMessage h, ParsedMessage m, SlotParity parity, DateTime slotUtc, bool afterStop = false, bool ignoreCap = false)
    {
        var call = m.SenderCall!;
        var i = _waiting.FindIndex(x => Callsign.EqualsCall(x.Call, call));
        if (i >= 0)
        {
            var w = _waiting[i];
            _waiting[i] = w with
            {
                LastCalledUtc = slotUtc, Snr = h.Decode.Snr, Parity = parity, OffsetHz = h.Decode.OffsetHz,
                Kind = m.Kind is MessageKind.GridReply or MessageKind.Report or MessageKind.ContestExchange ? m.Kind : w.Kind,
                Exchange = ContestFrom(m) ?? w.Exchange,
                Grid = m.Grid ?? w.Grid, Report = m.Report ?? w.Report,
                AfterStop = w.AfterStop || afterStop, LastMessage = m.Text,
            };
            return;
        }
        if (!afterStop && !ignoreCap && _waiting.Count >= MaxWaiting) return;
        var exchange = ContestFrom(m);
        if (!afterStop && exchange is null && m.Kind is not (MessageKind.GridReply or MessageKind.Report or MessageKind.RogerReport or MessageKind.Bare)) return;
        _waiting.Add(new WaitingCaller(call, m.Grid, h.Decode.Snr, m.Kind == MessageKind.RogerReport ? MessageKind.Report : m.Kind,
            m.Report, parity, h.Decode.OffsetHz, slotUtc, slotUtc, AfterStop: afterStop, LastMessage: m.Text, Exchange: exchange));
    }

    // Their exchange when it opens a contest contact with me (no R), in the contest being run.
    private string? ContestFrom(ParsedMessage m) => Contest is { } c && ContestExchange.Read(c, m) is { Roger: false } x ? x.Exchange : null;

    private string MyExchange(int snr) => Contest is { } c ? ContestExchange.Mine(c, _settings.ContestExchange, _myGrid, snr, NextSerial) : string.Empty;

    private void RemoveWaiting(string call) => _waiting.RemoveAll(x => Callsign.EqualsCall(x.Call, call));

    // A waiting caller heard calling CQ, or starting or finishing a contact with another call, in a later slot has moved
    // on: what it sent me is stale, so answering it would send an old report (or resume a stopped contact it has left).
    // It leaves Waiting for you, and a stopped contact with it is forgotten; calling it again starts afresh. A Fox
    // always works other Hounds while its report to me stands, so it is left alone.
    private void DropMovedOn(IReadOnlyList<HeardMessage> heard, List<(HeardMessage H, ParsedMessage M)> toMe, DateTime slotUtc)
    {
        if (_waiting.Count == 0) return;
        foreach (var h in heard)
        {
            if (h.Decode.LowConfidence) continue;
            foreach (var m in h.Message.Expand())
            {
                if (m.SenderCall is not { } call) continue;
                var w = _waiting.FirstOrDefault(x => Callsign.EqualsCall(x.Call, call));
                if (w is null || slotUtc <= w.LastCalledUtc) continue;
                if (toMe.Exists(x => Callsign.EqualsCall(x.M.SenderCall, call)) || IsFox?.Invoke(call) == true) continue;
                var elsewhere = m.Kind == MessageKind.Cq || (m.To is { Unresolved: false } to && !Callsign.EqualsCall(to.Call, _myCall));
                if (!elsewhere) continue;
                _waiting.Remove(w);
                if (_stopped is { } st && Callsign.EqualsCall(st.Contact.DxCall, call)) ForgetStopped();
            }
        }
    }

    // True while a dismissed station keeps calling within DismissQuiet of its last call; each call restarts the wait.
    private bool StillDismissed(string call, DateTime slotUtc)
    {
        var key = Callsign.Normalize(call);
        if (!_dismissed.TryGetValue(key, out var last)) return false;
        if (slotUtc - last > DismissQuiet)
        {
            _dismissed.Remove(key);
            return false;
        }
        _dismissed[key] = slotUtc;
        return true;
    }

    private string CqMessage() => OutgoingMessages.Cq(_myCall, _myGrid, _settings);

    // A message a contact can start from when it calls me: a grid, a report, or my call and theirs alone (what a
    // station with a compound call sends, as WSJT-X answers a CQ from one).
    private static bool Opens(MessageKind k) => k is MessageKind.GridReply or MessageKind.Report or MessageKind.Bare;

    private static string Dx(string call) => MessagePacker.IsStandardCall(call) ? call : $"<{call}>";

    private string Format(Contact c, int index) => c.Steps.Count > index ? c.Steps[index].Message : OutgoingMessages.Final(c.DxCall, _myCall, _settings);

    private List<ContactStep> StepsFor(Contact c)
    {
        var dx = Dx(c.DxCall);
        var me = _myCall;
        var rpt = Report.Format(c.ReportSent);
        var cq = CqMessage();
        var final = OutgoingMessages.Final(c.DxCall, me, _settings);
        ContactStep Mine(string m) => new(true, m, StepState.Upcoming, 0, null);
        ContactStep Theirs(string m) => new(false, m, StepState.Upcoming, 0, null);
        string Heard(string rest) => OutgoingMessages.FromDx(c.DxCall, me, rest);
        string MyReport(string r) => OutgoingMessages.Report(c.DxCall, me, r);
        return c.Flow switch
        {
            ContactFlow.AnswerCq =>
            [
                Mine(OutgoingMessages.Reply(c.DxCall, me, _myGrid, _settings)), Theirs(Heard("±NN")), Mine(MyReport($"R{rpt}")), Theirs(Heard("RR73")),
                Mine(final),
            ],
            ContactFlow.Hound =>
            [
                Mine(OutgoingMessages.Reply(c.DxCall, me, _myGrid, _settings)), Theirs(Heard("±NN")), Mine(MyReport($"R{rpt}")), Theirs(Heard("RR73")),
            ],
            ContactFlow.ContestAnswer =>
            [
                Mine($"{dx} {me} {c.ExchangeSent}"), Theirs($"{me} {dx} R {TheirExchangeHint()}"), Mine($"{dx} {me} RR73"), Theirs($"{me} {dx} 73"),
            ],
            ContactFlow.ContestRun =>
            [
                Mine(cq), Theirs($"{me} {dx} {c.ExchangeReceived}"), Mine($"{dx} {me} R {c.ExchangeSent}"), Theirs($"{me} {dx} RR73"),
                Mine($"{dx} {me} 73"),
            ],
            ContactFlow.CalledCq =>
            [
                Mine(cq), Theirs(Heard(c.DxGrid ?? string.Empty)), Mine(MyReport(rpt)), Theirs(Heard("R±NN")),
                Mine(OutgoingMessages.Signoff(c.DxCall, me, _settings.Signoff)), Theirs(Heard("73")),
            ],
            _ =>
            [
                Mine(cq), Theirs(Heard("±NN")), Mine(MyReport($"R{rpt}")), Theirs(Heard("RR73")), Mine(final),
            ],
        };
    }

    // What their exchange looks like, for the step not yet received.
    private string TheirExchangeHint() => Contest?.Exchange switch
    {
        ContestExchangeKind.Roundup => "5x9 ST",
        ContestExchangeKind.FieldDay => "nX SEC",
        _ => "GRID",
    };

    private ContactView ViewOf(Contact c)
    {
        var steps = new List<ContactStep>(c.Steps.Count);
        for (var i = 0; i < c.Steps.Count; i++)
        {
            var s = c.Steps[i];
            if (c.Outcome == ContactOutcome.InProgress)
            {
                var nowIndex = c.AwaitingReply && i == c.Phase + 1 ? i : !c.AwaitingReply && i == c.Phase ? i : -1;
                if (nowIndex == i) s = s with { State = StepState.Now };
                else if (i == c.Phase && c.AwaitingReply && s.Count > 0) s = s with { State = StepState.Done };
            }
            else if (i == c.Phase && s.Count > 0)
            {
                s = s with { State = StepState.Done };
            }
            steps.Add(s);
        }
        var isContest = c.Flow is ContactFlow.ContestAnswer or ContactFlow.ContestRun;
        var sentAny = c.Steps.Any(s => s.Mine && s.Count > 0 &&
            s.Message.Contains(isContest ? c.ExchangeSent ?? "\u0000" : Report.Format(c.ReportSent), StringComparison.Ordinal));
        var status = c.Outcome switch
        {
            ContactOutcome.InProgress when c.Held => Loc.F("Transmitting stopped. Still listening to {0}; Ctrl+R carries on, Esc abandons.", c.DxCall),
            ContactOutcome.InProgress when c.AwaitingReply => Loc.F("Waiting for {0}.", c.DxCall),
            ContactOutcome.InProgress => Loc.F("Transmitting to {0}.", c.DxCall),
            ContactOutcome.Logged => Loc.F("Logged {0}.", c.DxCall),
            ContactOutcome.NoReply when c.Flow == ContactFlow.Hound && c.Phase == 0 =>
                Loc.F("{0} did not answer in {1:0} minutes. Call it again to keep trying.", c.DxCall, HoundCallLimit.TotalMinutes),
            ContactOutcome.NoReply => Loc.F("No reply from {0}.", c.DxCall),
            ContactOutcome.Watchdog => Loc.T("Stopped by watchdog."),
            ContactOutcome.AnsweredOther when c.BusyAtStart => Loc.F("{0} is in a contact with {1}. Not calling.", c.DxCall, c.OtherCall),
            ContactOutcome.AnsweredOther => c.OtherCall is null ? Loc.F("{0} answered someone else. Stopped calling.", c.DxCall) : Loc.F("{0} answered {1} instead. Stopped calling.", c.DxCall, c.OtherCall),
            _ => Loc.F("Stopped calling {0}.", c.DxCall),
        };
        var received = isContest ? c.ExchangeReceived is not null : c.ReportReceived is not null;
        return new ContactView(c.DxCall, c.DxGrid, c.Flow, c.Outcome, sentAny && !isContest ? c.ReportSent : null, c.ReportReceived, steps, c.Logged,
            !c.Logged && sentAny && received, status)
        {
            MyParity = c.MyParity, Held = c.Held && c.Outcome == ContactOutcome.InProgress,
            ExchangeSent = isContest && sentAny ? c.ExchangeSent : null, ExchangeReceived = isContest ? c.ExchangeReceived : null,
            DxOffsetHz = c.DxOffset,
            HoundReplyOffsetHz = c.Flow == ContactFlow.Hound && c.Phase > 0 ? c.TxOffset : null,
            SuperFox = c.Flow == ContactFlow.Hound && IsSuperFox?.Invoke(c.DxCall) == true,
            HoundCallEndsUtc = c is { Flow: ContactFlow.Hound, Phase: 0, StepStartedUtc: { } first } ? first + HoundCallLimit : null,
        };
    }

    private sealed class Contact(ContactFlow flow, string dxCall, string? dxGrid, SlotParity myParity, int reportSent, int dxOffset)
    {
        public ContactFlow Flow { get; } = flow;

        public string DxCall { get; } = dxCall;

        public string? DxGrid { get; } = dxGrid;

        public SlotParity MyParity { get; } = myParity;

        public int ReportSent { get; set; } = reportSent;

        public int DxOffset { get; } = dxOffset;

        public int? ReportReceived { get; set; }

        public DateTime? ReportReceivedUtc { get; set; }

        public int? TxOffset { get; set; }

        public DateTime? StepStartedUtc { get; set; }

        public List<ContactStep> Steps { get; } = [];

        public int Phase { get; set; }

        public int StepTxCount { get; set; }

        public bool AwaitingReply { get; set; }

        public DateTime? TimeOnUtc { get; set; }

        public bool Logged { get; set; }

        public bool Held { get; set; }

        /// <summary>When the operator's first Esc kept the contact (see <see cref="Hold"/>); null while not held.</summary>
        public DateTime? HeldUtc { get; set; }

        public DateTime? LoggedUtc { get; set; }

        public ContactOutcome Outcome { get; set; } = ContactOutcome.InProgress;

        public string? OtherCall { get; set; }

        public string? ExchangeSent { get; set; }

        public string? ExchangeReceived { get; set; }

        public bool BusyAtStart { get; set; }
    }

    private sealed record Finished(string DxCall, ContactFlow Flow, SlotParity MyParity, DateTime LoggedUtc, Contact Contact);

    // ListenForSignoff: a held contact set aside by calling CQ, logged if the DX station's sign-off arrives.
    // SignoffSlotUtc: the DX station's slot that answered my last attempt when the retry limit (or the Hound R-report
    // limit) ended the contact; a sign-off decoded from that slot arrived in time and is logged.
    private sealed record Stopped(Contact Contact, DateTime EndedUtc, List<(ParsedMessage Message, DateTime SlotUtc, HeardMessage Heard)> Late,
                                  bool ListenForSignoff = false, DateTime? SignoffSlotUtc = null)
    {
        public bool LogsSignoffIn(DateTime slotUtc) => ListenForSignoff || SignoffSlotUtc == slotUtc;
    }

    private string Format(Finished f, int index) => Format(f.Contact, index);
}
