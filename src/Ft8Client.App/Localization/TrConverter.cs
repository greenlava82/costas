// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Globalization;
using Avalonia.Data.Converters;

namespace Ft8Client.App.Localization;

/// <summary>
/// Shows a bound English text in the operator's language, for lists whose items are setting values ("none",
/// "decodes", "all"): the value stays English in settings, only what is shown changes.
/// </summary>
internal sealed class TrConverter : IValueConverter
{
    /// <summary>The one instance XAML uses.</summary>
    public static TrConverter Instance { get; } = new();

    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string s ? Loc.T(s) : value?.ToString() is { } t ? Loc.T(t) : value;

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
