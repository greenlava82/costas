// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.


namespace Ft8Client.App.Localization;

/// <summary>One entry of Settings › Appearance › Language.</summary>
/// <param name="Setting">What is stored: <see cref="UiLanguage.SystemSetting"/> or a language code.</param>
/// <param name="Name">What the list shows.</param>
public sealed record LanguageChoice(string Setting, string Name)
{
    /// <summary>
    /// The choices: follow the computer, then each language under its own name, so someone who cannot read the current
    /// language still finds theirs.
    /// </summary>
    public static IReadOnlyList<LanguageChoice> All() =>
        [new(UiLanguage.SystemSetting, Loc.T("Same as this computer")), .. UiLanguage.All.Select(l => new LanguageChoice(l.Code, l.Name))];

    /// <inheritdoc />
    public override string ToString() => Name;
}
