// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.App.ViewModels;
using Ft8Client.Rig;

namespace Ft8Client.App.Tests;

public class CatLogViewModelTests
{
    [Fact]
    public void Refresh_NoCatRadio_UnavailableWithAnExplanation()
    {
        var vm = new CatLogViewModel(() => null);
        vm.Refresh().Should().BeTrue();

        vm.Available.Should().BeFalse();
        vm.Text.Should().Contain("Station setup");
        vm.Summary.Should().BeEmpty();
    }

    [Fact]
    public void Refresh_EmptyLog_SaysNothingSent()
    {
        var vm = new CatLogViewModel(() => new CatTrace());
        vm.Refresh();

        vm.Available.Should().BeTrue();
        vm.Text.Should().Be("Nothing has been sent to the radio yet.");
    }

    [Fact]
    public void Refresh_Entries_OneLinePerExchangeAndACount()
    {
        var trace = new CatTrace(capacity: 100);
        trace.Add("control", "f", ["RPRT 0"], TimeSpan.Zero);
        trace.Add("control", "m", ["RPRT 0"], TimeSpan.Zero);
        var vm = new CatLogViewModel(() => trace);
        vm.Refresh();

        vm.Text.Split(Environment.NewLine).Should().HaveCount(2);
        vm.Text.Should().Contain("> f").And.Contain("> m");
        vm.Summary.Should().Be("2 of the last 100 lines, times in UTC");
    }

    [Fact]
    public void Refresh_NothingNew_ReportsNoChange()
    {
        var trace = new CatTrace();
        trace.Add("control", "f", ["RPRT 0"], TimeSpan.Zero);
        var vm = new CatLogViewModel(() => trace);
        vm.Refresh().Should().BeTrue();

        vm.Refresh().Should().BeFalse();
        trace.Add("control", "m", ["RPRT 0"], TimeSpan.Zero);
        vm.Refresh().Should().BeTrue();
    }

    [Fact]
    public void Refresh_Paused_KeepsTheTextUntilResumed()
    {
        var trace = new CatTrace();
        trace.Add("control", "f", ["RPRT 0"], TimeSpan.Zero);
        var vm = new CatLogViewModel(() => trace);
        vm.Refresh();
        vm.Paused = true;
        trace.Add("control", "m", ["RPRT 0"], TimeSpan.Zero);

        vm.Refresh().Should().BeFalse();
        vm.Text.Should().NotContain("> m");

        vm.Paused = false;
        vm.Text.Should().Contain("> m", "resuming shows what came in meanwhile");
    }

    [Fact]
    public void Refresh_RadioReplaced_FollowsTheNewOne()
    {
        var first = new CatTrace();
        first.Add("control", "f", ["RPRT 0"], TimeSpan.Zero);
        CatTrace? current = first;
        var vm = new CatLogViewModel(() => current);
        vm.Refresh();

        current = new CatTrace();
        vm.Refresh().Should().BeTrue("a new radio has a new log, even at the same version");
        vm.Text.Should().Be("Nothing has been sent to the radio yet.");

        current = null;
        vm.Refresh();
        vm.Available.Should().BeFalse();
    }

    [Fact]
    public void Clear_EmptiesTheLogEvenWhilePaused()
    {
        var trace = new CatTrace();
        trace.Add("control", "f", ["RPRT 0"], TimeSpan.Zero);
        var vm = new CatLogViewModel(() => trace);
        vm.Refresh();
        vm.Paused = true;

        vm.ClearCommand.Execute(null);

        trace.Snapshot().Should().BeEmpty();
        vm.Text.Should().Be("Nothing has been sent to the radio yet.");
        vm.Paused.Should().BeTrue();
    }

    [Fact]
    public void Clear_NoCatRadio_DoesNothing()
    {
        var vm = new CatLogViewModel(() => null);
        var act = () => vm.ClearCommand.Execute(null);
        act.Should().NotThrow();
    }
}
