// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core.Localization;

namespace Ft8Client.Core.Tests.Localization;

/// <summary>Changes the process-wide translator, so it runs on its own, after the tests that read English.</summary>
[CollectionDefinition("Core language", DisableParallelization = true)]
public sealed class CoreLanguageCollection;

[Collection("Core language")]
public class LocTests
{
    private static readonly Dictionary<string, string> German = new(StringComparer.Ordinal)
    {
        ["Stopped by watchdog"] = "Vom Watchdog gestoppt",
        ["{0} min ago"] = "vor {0} Min.",
        ["Mar"] = "Mär",
        ["Mon"] = "Mo",
    };

    [Fact]
    public void T_NoTranslator_ReturnsTheEnglish()
    {
        Loc.Translator = null;
        Loc.T("Stopped by watchdog").Should().Be("Stopped by watchdog");
        Loc.F("{0} min ago", 5).Should().Be("5 min ago");
        Loc.N("Stopped by watchdog").Should().Be("Stopped by watchdog");
    }

    [Fact]
    public void T_WithTranslator_ReturnsTheTranslationOrTheEnglish()
    {
        try
        {
            Loc.Translator = e => German.GetValueOrDefault(e, e);
            Loc.T("Stopped by watchdog").Should().Be("Vom Watchdog gestoppt");
            Loc.F("{0} min ago", 5).Should().Be("vor 5 Min.");
            Loc.T("No such text").Should().Be("No such text");
            Loc.N("Stopped by watchdog").Should().Be("Stopped by watchdog", "N only marks a text; it is translated where it is shown");
        }
        finally
        {
            Loc.Translator = null;
        }
    }

    [Fact]
    public void Date_WithTranslator_UsesTheTranslatedDayAndMonthNames()
    {
        var day = new DateTime(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc);
        Loc.Translator = null;
        Loc.Date(day, "ddd d MMM yyyy").Should().Be("Mon 2 Mar 2026");
        try
        {
            Loc.Translator = e => German.GetValueOrDefault(e, e);
            Loc.Date(day, "ddd d MMM yyyy").Should().Be("Mo 2 Mär 2026");
        }
        finally
        {
            Loc.Translator = null;
        }
    }

    [Fact]
    public void Days_Always_CoverTheWeekAndMonthsTheYear()
    {
        Loc.Days.Should().HaveCount(7).And.StartWith("Sun");
        Loc.Months.Should().HaveCount(12).And.EndWith("Dec");
    }
}
