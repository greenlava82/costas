// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Ft8Client.App.Services;

namespace Ft8Client.App.Views;

/// <summary>
/// Holds a window's content and scales it, layout and all, by the window zoom. At 100 % there is no transform at all,
/// so text is drawn exactly as before.
/// </summary>
public sealed class ZoomHost : LayoutTransformControl
{
    /// <summary>The scale now applied: 1 at 100 %.</summary>
    public double Scale { get; private set; } = 1;

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        WindowZoom.Changed += Apply;
        Apply();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        WindowZoom.Changed -= Apply;
        base.OnDetachedFromVisualTree(e);
    }

    private void Apply()
    {
        var scale = WindowZoom.Scale;
        if (Math.Abs(scale - Scale) < 0.001 && (LayoutTransform is null) == (Math.Abs(scale - 1) < 0.001)) return;
        Scale = scale;
        LayoutTransform = Math.Abs(scale - 1) < 0.001 ? null : new ScaleTransform(scale, scale);
    }
}
