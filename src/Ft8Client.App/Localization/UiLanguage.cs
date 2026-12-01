// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.App.Localization;

/// <summary>A language the app's own text can be shown in.</summary>
/// <param name="Code">The ISO 639-1 code, as stored in settings ("en", "de").</param>
/// <param name="Name">The language's name in that language ("Deutsch").</param>
/// <param name="MachineTranslated">True while its translation is machine-made and waiting for a native speaker's review.</param>
internal sealed record UiLanguage(string Code, string Name, bool MachineTranslated)
{
    /// <summary>The setting that follows the computer's language.</summary>
    public const string SystemSetting = "system";

    /// <summary>English, the language Costas is written in.</summary>
    public static UiLanguage English { get; } = new("en", "English", false);

    /// <summary>German.</summary>
    public static UiLanguage German { get; } = new("de", "Deutsch", true);

    /// <summary>Dutch.</summary>
    public static UiLanguage Dutch { get; } = new("nl", "Nederlands", true);

    /// <summary>Spanish.</summary>
    public static UiLanguage Spanish { get; } = new("es", "Español", true);

    /// <summary>Every language built in, English first.</summary>
    public static IReadOnlyList<UiLanguage> All { get; } = [English, German, Dutch, Spanish];

    /// <summary>
    /// The language for a setting: a code picks that language, <see cref="SystemSetting"/> (or anything unknown) follows
    /// the computer's language <paramref name="systemCode"/> (see <see cref="SystemLanguage"/>), and a computer in a
    /// language Costas has no translation for gets English.
    /// </summary>
    public static UiLanguage Resolve(string? setting, string? systemCode) =>
        Find(setting) ?? Find(systemCode) ?? English;

    private static UiLanguage? Find(string? code) =>
        All.FirstOrDefault(l => string.Equals(l.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase));
}
