// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.App.Remote;

/// <summary>The contact card on the phone.</summary>
/// <param name="Caption">"Calling", "Contact in progress", "Logged", "Abandoned".</param>
/// <param name="Call">DX call.</param>
/// <param name="Need">Need tag, or blank.</param>
/// <param name="Subline">Name · place · distance.</param>
/// <param name="Sent">Report sent, "--" until sent.</param>
/// <param name="Received">Report received, "--" until received.</param>
/// <param name="Active">The contact is still running.</param>
/// <param name="CanLogNow">Log now is allowed.</param>
/// <param name="Steps">The conversation strip.</param>
public sealed record RemoteContact(string Caption, string Call, string Need, string Subline, string Sent, string Received, bool Active, bool CanLogNow,
                                   IReadOnlyList<RemoteStep> Steps)
{
    /// <summary>True when the contact is with a Fox and worked the Hound way; the phone shows a Hound mode chip.</summary>
    public bool Hound { get; init; }

    /// <summary>The Hound banner headline ("Fox at 612 Hz · You call at 1700 Hz, every slot · 1:24 left"), or blank.</summary>
    public string HoundLine { get; init; } = string.Empty;

    /// <summary>What Hound mode means for this contact right now, or blank.</summary>
    public string HoundNote { get; init; } = string.Empty;

    /// <summary>True while a Hound is still calling its Fox, so the phone offers another 2 minutes.</summary>
    public bool CanRestartHound { get; init; }

    /// <summary>Where the two ends are, for the contact map; null when neither grid is known.</summary>
    public RemoteContactMap? Map { get; init; }
}
