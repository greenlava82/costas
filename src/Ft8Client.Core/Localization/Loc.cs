// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.
using System.Globalization;

namespace Ft8Client.Core.Localization;

/// <summary>
/// Text the operator reads, in their language. Code wraps each such text in <see cref="T"/> (or <see cref="F"/> when it
/// has values in it); the English text is the key. Core has no translations of its own: the app sets
/// <see cref="Translator"/> once at start, and until then (and in tests) every text is the English as written.
/// </summary>
/// <remarks>
/// Never wrap text that goes over the air, into a log, a logbook, a file another program reads, or a setting value:
/// only what the operator reads on screen.
/// </remarks>
public static class Loc
{
    private static Func<string, string> _translator = static english => english;

    /// <summary>Turns an English text into the operator's language. Null puts English back.</summary>
    public static Func<string, string>? Translator
    {
        get => _translator;
        set => _translator = value ?? (static english => english);
    }

    /// <summary>The operator's language's version of <paramref name="english"/>.</summary>
    /// <param name="english">The English text.</param>
    public static string T(string english) => _translator(english);

    /// <summary>
    /// The operator's language's version of a composite format (<c>"{0} stations"</c>), filled in with
    /// <paramref name="args"/>. Numbers are formatted for the computer's own culture, as everywhere else in the app.
    /// </summary>
    /// <param name="english">The English composite format.</param>
    /// <param name="args">The values for its placeholders.</param>
    public static string F(string english, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, _translator(english), args);

    /// <summary>Marks <paramref name="english"/> as text to translate later, where it is shown; returns it unchanged.</summary>
    /// <param name="english">The English text.</param>
    public static string N(string english) => english;

    /// <summary>
    /// <paramref name="value"/> in a date <paramref name="format"/> such as <c>"ddd d MMM"</c>, with the short day
    /// (<c>ddd</c>) and month (<c>MMM</c>) names in the operator's language. The app runs without the system's culture
    /// data (invariant globalization), so the names come from the translations ("Mon", "Jan") rather than from .NET.
    /// </summary>
    /// <param name="value">The date and time.</param>
    /// <param name="format">A .NET custom format; <c>ddd</c> and <c>MMM</c> are the only names it may use.</param>
    public static string Date(DateTime value, string format)
    {
        var f = format.Replace("ddd", "'" + T(Days[(int)value.DayOfWeek]) + "'", StringComparison.Ordinal)
            .Replace("MMM", "'" + T(Months[value.Month - 1]) + "'", StringComparison.Ordinal);
        return value.ToString(f, CultureInfo.InvariantCulture);
    }

    /// <summary>Short day names, Sunday first as <see cref="DayOfWeek"/> counts.</summary>
    public static IReadOnlyList<string> Days { get; } = [N("Sun"), N("Mon"), N("Tue"), N("Wed"), N("Thu"), N("Fri"), N("Sat")];

    /// <summary>Short month names, January first.</summary>
    public static IReadOnlyList<string> Months { get; } =
        [N("Jan"), N("Feb"), N("Mar"), N("Apr"), N("May"), N("Jun"), N("Jul"), N("Aug"), N("Sep"), N("Oct"), N("Nov"), N("Dec")];
}
