// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.
namespace Ft8Client.App.Tests;

/// <summary>
/// Tests that switch the app's language. The language is one setting for the whole process, so these run on their own,
/// with no other test running beside them, and put English back when they finish.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LanguageCollection
{
    /// <summary>The collection's name.</summary>
    public const string Name = "Language";
}
