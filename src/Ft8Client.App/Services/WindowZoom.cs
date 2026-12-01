// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Ft8Client.App.Views;

namespace Ft8Client.App.Services;

/// <summary>
/// The zoom every Costas window shares (Settings › Appearance › Zoom, or Ctrl+Plus, Ctrl+Minus and Ctrl+0 in any window).
/// Each window's content sits in a <see cref="ZoomHost"/>. Dialogs and pop-out windows also grow or shrink with the zoom
/// so their content still fits; the main window keeps the size you gave it, as a web browser does. UI thread only.
/// </summary>
public static class WindowZoom
{
    private static readonly List<Window> Sized = [];

    /// <summary>The zoom now, in percent.</summary>
    public static int Percent { get; private set; } = ZoomKeys.Normal;

    /// <summary>The zoom now as a scale: 1 at 100 %.</summary>
    public static double Scale => Percent / 100.0;

    /// <summary>Raised on the UI thread after the zoom changes.</summary>
    public static event Action? Changed;

    /// <summary>
    /// Stores a zoom chosen with the keys (the app saves it to settings, which then calls <see cref="Set"/>). Unset, as
    /// in tests, the keys set the zoom directly.
    /// </summary>
    public static Action<int>? Save { get; set; }

    /// <summary>Sets the zoom, pulled into range, and rescales every open window.</summary>
    /// <param name="percent">The zoom in percent.</param>
    public static void Set(int percent)
    {
        var next = ZoomKeys.Clamp(percent);
        if (next == Percent) return;
        var ratio = next / (double)Percent;
        Percent = next;
        foreach (var window in Sized.ToList()) Resize(window, ratio);
        Changed?.Invoke();
    }

    /// <summary>
    /// Puts a window's content in a <see cref="ZoomHost"/> and lets the zoom keys work in it. Call at the end of the
    /// window's constructor.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="scaleSize">
    /// True for dialogs and pop-out windows, whose size follows the zoom; false for the main window, which keeps the size
    /// the operator gave it.
    /// </param>
    public static void Attach(Window window, bool scaleSize = true)
    {
        if (window.Content is Control content and not ZoomHost)
        {
            window.Content = null;
            window.Content = new ZoomHost { Child = content };
        }
        window.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        if (!scaleSize) return;
        Resize(window, Scale);
        Sized.Add(window);
        window.Opened += (_, _) => FitScreen(window);
        window.Closed += (_, _) => Sized.Remove(window);
    }

    /// <summary>Handles a zoom key; true when it was one.</summary>
    /// <param name="key">The key.</param>
    /// <param name="modifiers">The modifiers held.</param>
    public static bool Key(Key key, KeyModifiers modifiers)
    {
        if (ZoomKeys.Target(key, modifiers, Percent) is not { } target) return false;
        if (Save is { } save) save(target);
        else Set(target);
        return true;
    }

    private static void OnKey(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && Key(e.Key, e.KeyModifiers)) e.Handled = true;
    }

    private static void Resize(Window window, double ratio)
    {
        if (Math.Abs(ratio - 1) < 0.001) return;
        static double Times(double value, double ratio) => double.IsNaN(value) || double.IsInfinity(value) ? value : Math.Round(value * ratio);
        window.MinWidth = Times(window.MinWidth, ratio);
        window.MinHeight = Times(window.MinHeight, ratio);
        if (window.SizeToContent is not (SizeToContent.Width or SizeToContent.WidthAndHeight)) window.Width = Times(window.Width, ratio);
        if (window.SizeToContent is not (SizeToContent.Height or SizeToContent.WidthAndHeight)) window.Height = Times(window.Height, ratio);
        if (window.IsVisible) FitScreen(window);
    }

    // A dialog zoomed to 150 % on a small laptop screen must not open taller than the screen, with its buttons out of reach.
    private static void FitScreen(Window window)
    {
        if (window.Screens.ScreenFromWindow(window) is not { } screen) return;
        var area = screen.WorkingArea.Size.ToSize(screen.Scaling);
        if (!double.IsNaN(window.Width) && window.Width > area.Width) window.Width = area.Width;
        if (!double.IsNaN(window.Height) && window.Height > area.Height) window.Height = area.Height;
        if (window.MinWidth > area.Width) window.MinWidth = area.Width;
        if (window.MinHeight > area.Height) window.MinHeight = area.Height;
    }
}
