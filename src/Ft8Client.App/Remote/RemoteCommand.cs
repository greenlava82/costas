// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.App.Remote;

/// <summary>A message from the remote page.</summary>
/// <param name="Type">
/// "ping", "call", "answer", "answerAfter", "dismiss" (take a caller off Calling you), "cq", "resend", "logNow", "houndRestart" (another 2 minutes calling a Fox), "jump", "abandon", "halt", "band", "offset",
/// "offsetAuto", "macro" (PSK and RTTY), "power", "tune" (start or stop Tune), "radio" (change a radio setting),
/// "radioView" (the phone opened or closed its Radio tab) or "show" (open a station's details; blank call closes them).
/// </param>
/// <param name="Call">The station, for call, answer and show.</param>
/// <param name="Step">The step index, for jump.</param>
/// <param name="Band">The band, "20m", for band.</param>
/// <param name="Mode">The mode, "FT8" or "FT4", for band.</param>
/// <param name="Hz">The Tx offset in hertz, for offset.</param>
/// <param name="Key">The function key, 1 for F1, for macro.</param>
/// <param name="Watts">The radio's power setting in watts, for power.</param>
/// <param name="Control">The setting, "preamp", for radio.</param>
/// <param name="Value">Its new value, for radio.</param>
/// <param name="On">True when the Radio tab opened, for radioView.</param>
public sealed record RemoteCommand(string Type, string? Call = null, int? Step = null, string? Band = null, string? Mode = null, int? Hz = null,
                                   int? Key = null, int? Watts = null, string? Control = null, int? Value = null, bool? On = null);
