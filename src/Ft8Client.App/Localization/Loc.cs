// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Globalization;

namespace Ft8Client.App.Localization;

/// <summary>
/// The app's text in the operator's language. Code wraps each text shown to the operator in <see cref="T"/> (or
/// <see cref="F"/> when it has values in it), and XAML uses <see cref="Tr"/>; the English text is the key. The language is
/// chosen once at start, before any window or view model exists, so changing it takes a restart.
/// </summary>
/// <remarks>
/// Never wrap text that goes over the air, into a log, a logbook, a file another program reads, or a setting value:
/// only what the operator reads on screen.
/// </remarks>
internal static class Loc
{
    private static Translations _current = Translations.English;

    /// <summary>The translations in use.</summary>
    public static Translations Current => _current;

    /// <summary>The language in use.</summary>
    public static UiLanguage Language => _current.Language;

    /// <summary>Switches the app's text to <paramref name="translations"/>. Called once at start.</summary>
    public static void Use(Translations translations) => _current = translations;

    /// <summary>The operator's language's version of <paramref name="english"/>.</summary>
    public static string T(string english) => _current.Get(english);

    /// <summary>
    /// Marks <paramref name="english"/> as text to translate without translating it here: for setting values that stay
    /// English in settings and are shown through <see cref="TrConverter"/> (gettext's <c>N_</c>).
    /// </summary>
    public static string N(string english) => english;

    /// <summary>
    /// The operator's language's version of a composite format (<c>"{0} stations"</c>), filled in with
    /// <paramref name="args"/>. Numbers are formatted for the computer's own culture, as everywhere else in the app.
    /// </summary>
    public static string F(string english, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, _current.Get(english), args);

    /// <summary>
    /// <paramref name="value"/> in a date <paramref name="format"/> such as <c>"ddd d MMM"</c>, with the short day
    /// (<c>ddd</c>) and month (<c>MMM</c>) names in the operator's language. Costas runs without the system's culture data
    /// (invariant globalization), so the names come from the translations ("Mon", "Jan") rather than from .NET.
    /// </summary>
    public static string Date(DateTime value, string format)
    {
        var f = format.Replace("ddd", "'" + T(Days[(int)value.DayOfWeek]) + "'", StringComparison.Ordinal)
            .Replace("MMM", "'" + T(Months[value.Month - 1]) + "'", StringComparison.Ordinal);
        return value.ToString(f, CultureInfo.InvariantCulture);
    }

    /// <summary>Short day names, Sunday first as <see cref="DayOfWeek"/> counts.</summary>
    internal static IReadOnlyList<string> Days { get; } = [Loc.N("Sun"), Loc.N("Mon"), Loc.N("Tue"), Loc.N("Wed"), Loc.N("Thu"), Loc.N("Fri"), Loc.N("Sat")];

    /// <summary>Short month names, January first.</summary>
    internal static IReadOnlyList<string> Months { get; } =
        [Loc.N("Jan"), Loc.N("Feb"), Loc.N("Mar"), Loc.N("Apr"), Loc.N("May"), Loc.N("Jun"), Loc.N("Jul"), Loc.N("Aug"), Loc.N("Sep"), Loc.N("Oct"), Loc.N("Nov"), Loc.N("Dec")];
}
