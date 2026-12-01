// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.
using Ft8Client.App.Localization;

[assembly: AssemblyFixture(typeof(Ft8Client.App.Tests.EnglishForTests))]

namespace Ft8Client.App.Tests;

/// <summary>
/// Keeps the app's text in English for every test, whatever the computer's language: tests start the app in parallel
/// and check English text. Only the language tests (<see cref="LanguageCollection"/>) switch it, one at a time.
/// </summary>
public sealed class EnglishForTests
{
    /// <summary>Pins the language before the first test runs.</summary>
    public EnglishForTests() => Loc.PinForTests();
}
