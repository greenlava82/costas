// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Rig.Share;

/// <summary>What the shared CAT port does with one command from another program.</summary>
public enum CatShareAction
{
    /// <summary>Pass it to Costas's rigctld and relay the answer.</summary>
    Forward,

    /// <summary>Answer it here without asking the radio.</summary>
    Local,

    /// <summary>Refuse it: it would change the radio (transmit, frequency, mode, settings) or is not supported.</summary>
    Refuse,

    /// <summary>The program is done: close its connection.</summary>
    Quit,

    /// <summary>A blank line: nothing to do.</summary>
    Ignore,
}
