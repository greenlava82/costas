// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Rig;

/// <summary>
/// One line of the CAT log: a command Costas sent and what came back, or a note such as a line rigctld wrote on its own.
/// </summary>
/// <param name="TimeUtc">When the exchange ended.</param>
/// <param name="Channel">Which connection it went over: <c>control</c>, <c>meters</c>, <c>reads</c>, or <c>rigctld</c> for its own messages.</param>
/// <param name="Sent">The command as sent, without the line ending; empty for a note.</param>
/// <param name="Reply">The reply lines joined with <c> | </c>, or the note's text.</param>
/// <param name="RoundTrip">How long the radio took to answer; zero for a note.</param>
/// <param name="Error">Why the command failed (no answer, connection closed), or null when it was answered.</param>
public sealed record CatTraceEntry(DateTime TimeUtc, string Channel, string Sent, string Reply, TimeSpan RoundTrip, string? Error = null)
{
    /// <summary>The entry as one line of text: <c>21:59:16.120 control  &gt; f  &lt; get_freq: | Frequency: 14074000 | RPRT 0  (35 ms)</c>.</summary>
    public string Text()
    {
        var time = TimeUtc.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
        if (Sent.Length == 0) return $"{time} {Channel,-8} {Reply}";
        var ms = ((int)Math.Round(RoundTrip.TotalMilliseconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var answer = Error is null ? $"< {Reply}" : Reply.Length == 0 ? $"! {Error}" : $"< {Reply}  ! {Error}";
        return $"{time} {Channel,-8} > {Sent}  {answer}  ({ms} ms)";
    }
}
