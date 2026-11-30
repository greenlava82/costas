// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Integrations.HrdLog;

/// <summary>The outcome of one upload and a line for the operator (never a credential).</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="Message">One short line for the status bar.</param>
public sealed record HrdLogUploadResult(HrdLogOutcome Outcome, string Message);
