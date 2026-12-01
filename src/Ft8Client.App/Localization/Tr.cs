// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Avalonia.Markup.Xaml;

namespace Ft8Client.App.Localization;

/// <summary>
/// XAML text in the operator's language: <c>Text="{l:Tr 'Clock limit'}"</c>. The English text is the key, so the
/// markup still reads as the screen does in English. A text that starts with a brace, such as a
/// <c>StringFormat</c> beginning with <c>{0}</c>, is written with a leading <c>{}</c> so XAML does not read it as markup:
/// <c>StringFormat={l:Tr '{}{0} is open'}</c>. The <c>{}</c> is not part of the key.
/// </summary>
internal sealed class Tr : MarkupExtension
{
    /// <summary>Creates the extension for one English text.</summary>
    public Tr(string text) => Text = text.StartsWith("{}", StringComparison.Ordinal) ? text[2..] : text;

    /// <summary>The English text.</summary>
    public string Text { get; set; }

    /// <inheritdoc />
    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Text);
}
