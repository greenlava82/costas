// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Reflection;
using System.Text.Json;

namespace Ft8Client.App.Localization;

/// <summary>
/// One language's translations, keyed by the English text (gettext style), so a text with no translation yet shows in
/// English rather than as a key. Loaded from the JSON file embedded for that language.
/// </summary>
internal sealed class Translations
{
    private readonly IReadOnlyDictionary<string, string> _texts;

    private Translations(UiLanguage language, IReadOnlyDictionary<string, string> texts)
    {
        Language = language;
        _texts = texts;
    }

    /// <summary>English: every text as written in the source.</summary>
    public static Translations English { get; } = new(UiLanguage.English, new Dictionary<string, string>(StringComparer.Ordinal));

    /// <summary>The language these are for.</summary>
    public UiLanguage Language { get; }

    /// <summary>Every English text that has a translation, and its translation.</summary>
    public IReadOnlyDictionary<string, string> Texts => _texts;

    /// <summary>The translation of <paramref name="english"/>, or the English itself when there is none.</summary>
    public string Get(string english) =>
        _texts.TryGetValue(english, out var t) && !string.IsNullOrEmpty(t) ? t : english;

    /// <summary>The translations embedded for <paramref name="language"/> (English has none: it is the source).</summary>
    public static Translations Load(UiLanguage language)
    {
        if (language.Code == UiLanguage.English.Code) return English;
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName(language))
            ?? throw new InvalidOperationException($"No translations are built in for {language.Code}.");
        return Parse(language, stream);
    }

    /// <summary>Reads a translation file: one JSON object of English text to translated text.</summary>
    public static Translations Parse(UiLanguage language, Stream json)
    {
        var map = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
        return new Translations(language, new Dictionary<string, string>(map, StringComparer.Ordinal));
    }

    /// <summary>The manifest name of a language's embedded file.</summary>
    public static string ResourceName(UiLanguage language) => $"Ft8Client.App.Localization.{language.Code}.json";

}
