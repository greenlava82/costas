// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.App.Engine;
using Ft8Client.App.Remote;
using Ft8Client.Core;
using Ft8Client.Core.Contacts;
using Ft8Client.Core.Geo;
using Ft8Client.Core.Messages;
using Ft8Client.Core.Ranking;
using Ft8Client.Core.Stations;
using Ft8Client.Data.Log;

namespace Ft8Client.App.Tests;

public class RemoteContactMapTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 21, 14, 37, DateTimeKind.Utc);

    private static ContactView Contact(string call, string? grid) =>
        new(call, grid, ContactFlow.AnswerCq, ContactOutcome.InProgress, null, null,
            [new ContactStep(true, call + " W7LIT DN40", StepState.Now, 0, null)], false, false, string.Empty);

    private static SessionSnapshot Snap(string myGrid, ContactView contact, params Station[] stations) => new()
    {
        MyCall = "W7LIT",
        MyGrid = myGrid,
        Band = "20m",
        Mode = Mode.Ft8,
        DialHz = 14_074_000,
        Contact = contact,
        Stations = stations,
    };

    private static RemoteContactMap? Map(SessionSnapshot s, RemoteContext? ctx = null) =>
        RemoteStateBuilder.Build(s, Now, ctx ?? new RemoteContext(), "you", null).Contact!.Map;

    [Fact]
    public void ContactMap_BothGrids_CarriesBothEndsDistanceAndBearings()
    {
        var m = Map(Snap("DN40", Contact("JA1ABC", "PM95")))!;

        var me = Grid.ToLatLon("DN40")!.Value;
        var them = Grid.ToLatLon("PM95")!.Value;
        var bearing = GreatCircle.BearingDegrees(me, them);
        m.Me.Should().Equal(Math.Round(me.Lat, 2), Math.Round(me.Lon, 2));
        m.Them.Should().Equal(Math.Round(them.Lat, 2), Math.Round(them.Lon, 2));
        (m.MyGrid, m.TheirGrid).Should().Be(("DN40", "PM95"));
        m.Distance.Should().Be(StationText.Distance(GreatCircle.DistanceKm(me, them), DistanceUnit.Miles)).And.EndWith(" mi");
        m.ShortPath.Should().Be($"{bearing}°");
        m.LongPath.Should().Be($"{(bearing + 180) % 360}°");
    }

    [Fact]
    public void ContactMap_KilometresSetting_DistanceInKilometres()
    {
        var m = Map(Snap("DN40", Contact("JA1ABC", "PM95")), new RemoteContext { Units = DistanceUnit.Kilometres })!;

        m.Distance.Should().EndWith(" km");
    }

    [Fact]
    public void ContactMap_NoGridEitherEnd_IsNull()
    {
        Map(Snap("", Contact("JA1ABC", null))).Should().BeNull();
    }

    [Fact]
    public void ContactMap_TheirGridNotKnown_OnlyMyEndAndNoPathFigures()
    {
        var m = Map(Snap("DN40", Contact("JA1ABC", null)))!;

        m.Me.Should().NotBeNull();
        m.Them.Should().BeNull("no position is guessed from the call sign");
        (m.TheirGrid, m.Distance, m.ShortPath, m.LongPath).Should().Be(("", "", "", ""));
    }

    [Fact]
    public void ContactMap_MyGridNotSet_OnlyTheirEnd()
    {
        var m = Map(Snap("", Contact("JA1ABC", "PM95")))!;

        m.Me.Should().BeNull();
        m.Them.Should().NotBeNull();
        m.Distance.Should().BeEmpty();
    }

    [Fact]
    public void ContactMap_NoExchangeGrid_UsesTheHeardStationsGrid()
    {
        var heard = new Station { Call = "DL1ABC", Grid = "JO62" };

        Map(Snap("DN40", Contact("DL1ABC", null), heard))!.TheirGrid.Should().Be("JO62");
    }

    [Fact]
    public void ContactMap_ExchangeGrid_WinsOverHeardStationAndQrz()
    {
        var heard = new Station { Call = "DL1ABC", Grid = "JO62" };
        var ctx = new RemoteContext { QrzLookup = _ => new CallsignCacheEntry { Call = "DL1ABC", Grid = "JN58" } };

        Map(Snap("DN40", Contact("DL1ABC", "JO31"), heard), ctx)!.TheirGrid.Should().Be("JO31");
    }

    [Fact]
    public void ContactMap_OnlyQrzKnowsTheGrid_UsesQrzAndTheirLocalTime()
    {
        var ctx = new RemoteContext { QrzLookup = _ => new CallsignCacheEntry { Call = "DL1ABC", Grid = "jn58", GmtOffset = 1, ObservesDst = false } };

        var m = Map(Snap("DN40", Contact("DL1ABC", null)), ctx)!;

        m.TheirGrid.Should().Be("JN58");
        m.TheirTime.Should().Be("22:14 local (UTC+1)");
    }

    [Fact]
    public void ContactMap_Sun_WholeDegreesSoTheMapIsNotRedrawnEverySecond()
    {
        var a = Map(Snap("DN40", Contact("JA1ABC", "PM95")))!;
        var b = RemoteStateBuilder.Build(Snap("DN40", Contact("JA1ABC", "PM95")), Now.AddSeconds(20), new RemoteContext(), "you", null).Contact!.Map!;

        a.Sun.Should().OnlyContain(x => x == Math.Round(x));
        b.Sun.Should().Equal(a.Sun);
    }
}
