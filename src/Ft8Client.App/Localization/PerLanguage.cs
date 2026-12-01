// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.


namespace Ft8Client.App.Localization;

/// <summary>
/// A shared value built from translated text, such as an idle card or a list of choices. It is built again when the
/// language in use changes, so text made before the language was chosen never stays on screen; otherwise every caller
/// gets the same instance.
/// </summary>
/// <typeparam name="T">The value.</typeparam>
/// <param name="make">Builds the value in the language in use.</param>
internal sealed class PerLanguage<T>(Func<T> make) where T : class
{
    private readonly Lock _lock = new();
    private Translations? _for;
    private T? _value;

    /// <summary>The value in the language in use.</summary>
    public T Value
    {
        get
        {
            lock (_lock)
            {
                var current = Loc.Current;
                if (_value is null || !ReferenceEquals(_for, current))
                {
                    _value = make();
                    _for = current;
                }
                return _value;
            }
        }
    }
}
