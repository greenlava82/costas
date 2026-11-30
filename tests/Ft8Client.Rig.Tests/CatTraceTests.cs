// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Rig.Tests;

public sealed class CatTraceTests
{
    private static readonly DateTime T0 = new(2026, 11, 30, 21, 59, 16, 120, DateTimeKind.Utc);

    [Fact]
    public void Add_SeveralCommands_KeptOldestFirst()
    {
        var t = new CatTrace(utcNow: () => T0);
        t.Add("control", "f", ["get_freq:", "Frequency: 14074000", "RPRT 0"], TimeSpan.FromMilliseconds(35));
        t.Add("meters", "l SWR", ["get_level: SWR", "1.2", "RPRT 0"], TimeSpan.FromMilliseconds(12));

        t.Snapshot().Select(e => e.Sent).Should().Equal("f", "l SWR");
        t.Snapshot()[0].Reply.Should().Be("get_freq: | Frequency: 14074000 | RPRT 0");
    }

    [Fact]
    public void Add_PastCapacity_DropsTheOldest()
    {
        var t = new CatTrace(capacity: 3);
        for (var i = 1; i <= 5; i++) t.Add("control", $"c{i}", ["RPRT 0"], TimeSpan.Zero);

        t.Snapshot().Select(e => e.Sent).Should().Equal("c3", "c4", "c5");
    }

    [Fact]
    public void Constructor_CapacityBelowOne_Throws()
    {
        var act = () => new CatTrace(capacity: 0);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Version_EveryChange_GoesUp()
    {
        var t = new CatTrace();
        var v0 = t.Version;
        t.Add("control", "f", [], TimeSpan.Zero);
        var v1 = t.Version;
        t.Note("rigctld", "hello");
        var v2 = t.Version;
        t.Clear();

        v1.Should().BeGreaterThan(v0);
        v2.Should().BeGreaterThan(v1);
        t.Version.Should().BeGreaterThan(v2);
        t.Snapshot().Should().BeEmpty();
    }

    [Fact]
    public void Text_Empty_SaysNothingWasSent()
    {
        new CatTrace().Text().Should().Be("Nothing has been sent to the radio yet.");
    }

    [Fact]
    public void Text_AnsweredCommand_ShowsSentReplyAndRoundTrip()
    {
        var e = new CatTraceEntry(T0, "control", "f", "get_freq: | Frequency: 14074000 | RPRT 0", TimeSpan.FromMilliseconds(34.6));
        e.Text().Should().Be("21:59:16.120 control  > f  < get_freq: | Frequency: 14074000 | RPRT 0  (35 ms)");
    }

    [Fact]
    public void Text_UnansweredCommand_ShowsWhy()
    {
        var e = new CatTraceEntry(T0, "reads", "t", string.Empty, TimeSpan.FromSeconds(5), "no answer in time");
        e.Text().Should().Be("21:59:16.120 reads    > t  ! no answer in time  (5000 ms)");
    }

    [Fact]
    public void Text_PartialReplyThenFailure_ShowsBoth()
    {
        var e = new CatTraceEntry(T0, "control", "f", "get_freq:", TimeSpan.FromMilliseconds(3), "rigctld closed the connection.");
        e.Text().Should().Be("21:59:16.120 control  > f  < get_freq:  ! rigctld closed the connection.  (3 ms)");
    }

    [Fact]
    public void Text_Note_ShowsTheTextAlone()
    {
        var t = new CatTrace(utcNow: () => T0);
        t.Note("rigctld", "rig_open: error = IO error");
        t.Text().Should().Be("21:59:16.120 rigctld  rig_open: error = IO error");
    }

    [Fact]
    public async Task Add_FromManyThreads_KeepsExactlyTheCapacity()
    {
        var t = new CatTrace(capacity: 500);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(n => Task.Run(() =>
        {
            for (var i = 0; i < 200; i++) t.Add($"c{n}", $"{i}", ["RPRT 0"], TimeSpan.Zero);
        })));

        t.Snapshot().Should().HaveCount(500);
    }
}
