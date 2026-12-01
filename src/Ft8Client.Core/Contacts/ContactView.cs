// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core.Localization;
using Ft8Client.Core.Time;

namespace Ft8Client.Core.Contacts;

/// <summary>What the top slot shows for a contact.</summary>
/// <param name="DxCall">DX call.</param>
/// <param name="DxGrid">DX grid, if known.</param>
/// <param name="Flow">How it started.</param>
/// <param name="Outcome">In progress or how it ended.</param>
/// <param name="ReportSent">Report sent, once sent.</param>
/// <param name="ReportReceived">Report received, once received.</param>
/// <param name="Steps">The conversation strip.</param>
/// <param name="Logged">True once logged.</param>
/// <param name="CanLogNow">True when both reports are exchanged and it is not logged yet.</param>
/// <param name="StatusText">One line for the bottom bar.</param>
public sealed record ContactView(string DxCall, string? DxGrid, ContactFlow Flow, ContactOutcome Outcome, int? ReportSent, int? ReportReceived,
                                 IReadOnlyList<ContactStep> Steps, bool Logged, bool CanLogNow, string StatusText)
{
    /// <summary>"Contact in progress", "Calling", "Logged", "No reply", "Stopped by watchdog", "Abandoned", "In another contact".</summary>
    public string Caption => Outcome switch
    {
        ContactOutcome.Logged => Logged ? Loc.T("Logged") : Loc.T("Complete, not logged"),
        ContactOutcome.NoReply => Loc.T("No reply"),
        ContactOutcome.Watchdog => Loc.T("Stopped by watchdog"),
        ContactOutcome.Abandoned => Loc.T("Abandoned"),
        ContactOutcome.AnsweredOther => Loc.T("In another contact"),
        _ => Logged ? Loc.T("Logged") : ReportReceived is null && ExchangeReceived is null && Steps.Count(s => !s.Mine && s.State == StepState.Done) == 0 ? Loc.T("Calling") : Loc.T("Contact in progress"),
    };

    /// <summary>The slot parity I transmit in during this contact.</summary>
    public SlotParity MyParity { get; init; }

    /// <summary>
    /// The mode the contact was made in, when it can differ from the mode now (a PSK or RTTY contact stays on the card
    /// after a mode change); null for the current mode.
    /// </summary>
    public Mode? Mode { get; init; }

    /// <summary>In a contest, my exchange once sent (such as <c>579 UT</c>); otherwise null.</summary>
    public string? ExchangeSent { get; init; }

    /// <summary>In a contest, their exchange once received; otherwise null.</summary>
    public string? ExchangeReceived { get; init; }

    /// <summary>True while the operator has stopped transmitting but kept the contact (first Esc).</summary>
    public bool Held { get; init; }

    /// <summary>The audio offset the DX station was last heard on, in hertz (for a Fox, the stream it sends on).</summary>
    public int? DxOffsetHz { get; init; }

    /// <summary>
    /// In a <see cref="ContactFlow.Hound"/> contact once the Fox has answered, the audio offset my R-report goes out on
    /// (the frequency the Fox answered on), in hertz; otherwise null.
    /// </summary>
    public int? HoundReplyOffsetHz { get; init; }

    /// <summary>True when the Fox runs SuperFox: my R-report goes out where I have been calling, not on the Fox's frequency.</summary>
    public bool SuperFox { get; init; }

    /// <summary>
    /// In a <see cref="ContactFlow.Hound"/> contact still calling the Fox, when the calling limit
    /// (<see cref="ContactEngine.HoundCallLimit"/>) runs out; null before the first call goes out and once the Fox answers.
    /// </summary>
    public DateTime? HoundCallEndsUtc { get; init; }
}
