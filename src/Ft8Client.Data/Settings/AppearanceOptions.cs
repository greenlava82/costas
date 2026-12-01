// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Data.Settings;

/// <summary>Appearance.</summary>
public sealed class AppearanceOptions
{
    /// <summary><c>system</c>, <c>light</c> or <c>dark</c>.</summary>
    public string Theme { get; set; } = "system";

    /// <summary><c>classic</c>, <c>ocean</c>, <c>forest</c>, <c>amber</c>, <c>radio</c>, <c>retro</c>, <c>vintage</c> or <c>sdr</c>.</summary>
    public string Skin { get; set; } = "classic";

    /// <summary><c>miles</c> or <c>km</c>.</summary>
    public string Units { get; set; } = "miles";

    /// <summary>
    /// Operate layout: <c>automatic</c> (compact on a small window, roomy on a big one), <c>roomy</c> or <c>compact</c>.
    /// </summary>
    public string Layout { get; set; } = "automatic";

    /// <summary>
    /// The language of the app's own text: <c>system</c> (follow the computer's language, English when Costas has no
    /// translation for it), <c>en</c>, <c>de</c>, <c>nl</c> or <c>es</c>. Read once at start.
    /// </summary>
    public string Language { get; set; } = "system";

    /// <summary>
    /// Zoom for every Costas window, in percent: 100 is normal size, from 80 to 150 in steps of 10 (Ctrl+Plus, Ctrl+Minus
    /// and Ctrl+0 change it too).
    /// </summary>
    public int Zoom { get; set; } = 100;
}
