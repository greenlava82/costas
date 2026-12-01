// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core.Services;
using Ft8Client.App.Localization;

namespace Ft8Client.App.ViewModels;

/// <summary>
/// The status lights in the top bar (owner request 2026-11-30): a dot per connection, and words only for what needs a
/// look. Everything is still in the tooltip and in the list the lights open.
/// </summary>
public static class StatusLights
{
    /// <summary>
    /// The words beside the dots: empty when nothing needs a look, the worst one's text ("QRZ down") when one or more do,
    /// with "+2" for the others so the top bar never grows by more than one item's words.
    /// </summary>
    public static (string Text, ServiceHealth Health) Attention(IReadOnlyList<IndicatorViewModel> indicators)
    {
        var needing = indicators.Where(i => i.NeedsAttention).ToList();
        if (needing.Count == 0) return (string.Empty, ServiceHealth.Ok);
        // Down before retrying; the bar's order (Radio, Audio, ...) breaks a tie, so the radio speaks first.
        var worst = needing.FirstOrDefault(i => i.Health == ServiceHealth.Down) ?? needing[0];
        var text = needing.Count == 1 ? worst.Text : $"{worst.Text} +{needing.Count - 1}";
        return (text, worst.Health);
    }

    /// <summary>The one dot that stands for them all on a narrow top bar: down, else retrying, else ok, else off.</summary>
    public static ServiceHealth Overall(IReadOnlyList<IndicatorViewModel> indicators) =>
        indicators.Any(i => i.Health == ServiceHealth.Down) ? ServiceHealth.Down
        : indicators.Any(i => i.Health == ServiceHealth.Degraded) ? ServiceHealth.Degraded
        : indicators.Any(i => i.Health == ServiceHealth.Ok) ? ServiceHealth.Ok
        : ServiceHealth.Off;

    /// <summary>The tooltip and screen-reader name: every light, one per line.</summary>
    public static string Tip(IReadOnlyList<IndicatorViewModel> indicators) =>
        indicators.Count == 0 ? Loc.T("Connections") : string.Join(Environment.NewLine, indicators.Select(i => i.Text));
}
