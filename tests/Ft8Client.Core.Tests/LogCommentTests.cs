// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Core.Messages;

namespace Ft8Client.Core.Tests;

public class LogCommentTests
{
    [Fact]
    public void Format_BothReports_MatchesOtherLoggers()
    {
        LogComment.Format(Mode.Ft8, -1, -13).Should().Be("FT8 Sent: -01 Rcvd: -13");
    }

    [Fact]
    public void Format_PositiveReportsFt4_SignedAndNamed()
    {
        LogComment.Format(Mode.Ft4, 5, 0).Should().Be("FT4 Sent: +05 Rcvd: +00");
    }

    [Fact]
    public void Format_NoReportReceived_LeavesOutRcvd()
    {
        LogComment.Format(Mode.Ft8, -8, null).Should().Be("FT8 Sent: -08");
    }

    [Fact]
    public void Format_Rtty_PlainRst()
    {
        LogComment.Format(Mode.Rtty, 599, 579).Should().Be("RTTY Sent: 599 Rcvd: 579");
    }

    [Fact]
    public void Rst_Psk31_PlainNumber()
    {
        LogComment.Rst(Mode.Psk31, 599).Should().Be("599");
    }

    [Theory]
    [InlineData(50.0, 1.25, "Pwr: 50W SWR: 1.3")]
    [InlineData(49.6, 1.0, "Pwr: 50W SWR: 1.0")]
    [InlineData(100.0, null, "Pwr: 100W")]
    [InlineData(null, 2.04, "SWR: 2.0")]
    [InlineData(0.0, 1.5, "SWR: 1.5")]
    [InlineData(-5.0, 0.9, null)]
    [InlineData(null, null, null)]
    [InlineData(double.NaN, double.PositiveInfinity, null)]
    public void Meters_Readings_FormatsOnlyPlausibleParts(double? watts, double? swr, string? expected)
    {
        LogComment.Meters(watts, swr).Should().Be(expected);
    }


    [Theory]
    [InlineData("FT8 Sent: -01 Rcvd: -13", "Pwr: 50W", "FT8 Sent: -01 Rcvd: -13 Pwr: 50W")]
    [InlineData("FT8 Sent: -01", null, "FT8 Sent: -01")]
    [InlineData("", "SWR: 1.2", "SWR: 1.2")]
    [InlineData(null, "SWR: 1.2", "SWR: 1.2")]
    [InlineData(null, null, null)]
    public void WithMeters_Comment_AppendsWhenThereIsSomething(string? comment, string? meters, string? expected)
    {
        LogComment.WithMeters(comment, meters).Should().Be(expected);
    }
}
