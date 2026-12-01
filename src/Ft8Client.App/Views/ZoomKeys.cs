// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Avalonia.Input;

namespace Ft8Client.App.Views;

/// <summary>
/// Window zoom: the levels it steps through and the keys that change it. Ctrl+Plus (or Ctrl+=, or the number pad +) zooms
/// in, Ctrl+Minus zooms out and Ctrl+0 goes back to 100 %, as in a web browser. Ctrl with these keys types nothing, so they
/// work while a text box or the PSK and RTTY typing line has the keyboard.
/// </summary>
public static class ZoomKeys
{
    /// <summary>The smallest zoom, in percent.</summary>
    public const int Min = 80;

    /// <summary>The largest zoom, in percent. Above this the main window no longer fits a 1920-pixel screen.</summary>
    public const int Max = 150;

    /// <summary>The step between levels, in percent.</summary>
    public const int Step = 10;

    /// <summary>Normal size.</summary>
    public const int Normal = 100;

    /// <summary>The levels offered, smallest first.</summary>
    public static IReadOnlyList<int> Levels { get; } = [.. Enumerable.Range(0, (Max - Min) / Step + 1).Select(i => Min + i * Step)];

    /// <summary>The nearest level to <paramref name="percent"/>; anything out of range (a hand-edited settings file) is pulled in.</summary>
    /// <param name="percent">The zoom asked for.</param>
    public static int Clamp(int percent)
    {
        var p = Math.Clamp(percent, Min, Max);
        return Min + (int)Math.Round((p - Min) / (double)Step, MidpointRounding.AwayFromZero) * Step;
    }

    /// <summary>The zoom a key gives from <paramref name="current"/>, or null when the key is not a zoom key.</summary>
    /// <param name="key">The key.</param>
    /// <param name="modifiers">The modifiers held. Shift is allowed, since + is Shift+= on many keyboards.</param>
    /// <param name="current">The zoom now, in percent.</param>
    public static int? Target(Key key, KeyModifiers modifiers, int current)
    {
        if (!modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Alt) || modifiers.HasFlag(KeyModifiers.Meta)) return null;
        var now = Clamp(current);
        return key switch
        {
            Key.OemPlus or Key.Add => Math.Min(Max, now + Step),
            Key.OemMinus or Key.Subtract => Math.Max(Min, now - Step),
            Key.D0 or Key.NumPad0 when !modifiers.HasFlag(KeyModifiers.Shift) => Normal,
            _ => null,
        };
    }
}
