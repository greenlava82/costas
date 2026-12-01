// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Avalonia.Input;
using Ft8Client.App.Views;

namespace Ft8Client.App.Tests;

/// <summary>Window zoom levels and keys.</summary>
public class ZoomKeysTests
{
    [Fact]
    public void Levels_EightyToOneFifty_InStepsOfTen()
    {
        ZoomKeys.Levels.Should().Equal(80, 90, 100, 110, 120, 130, 140, 150);
    }

    [Theory]
    [InlineData(100, 100)]
    [InlineData(0, 80)]
    [InlineData(-50, 80)]
    [InlineData(79, 80)]
    [InlineData(500, 150)]
    [InlineData(104, 100)]
    [InlineData(105, 110)]
    [InlineData(126, 130)]
    public void Clamp_AnyValue_NearestLevel(int asked, int expected)
    {
        ZoomKeys.Clamp(asked).Should().Be(expected);
    }

    [Theory]
    [InlineData(Key.OemPlus, KeyModifiers.Control, 100, 110)]
    [InlineData(Key.OemPlus, KeyModifiers.Control | KeyModifiers.Shift, 100, 110)]
    [InlineData(Key.Add, KeyModifiers.Control, 120, 130)]
    [InlineData(Key.OemMinus, KeyModifiers.Control, 100, 90)]
    [InlineData(Key.Subtract, KeyModifiers.Control, 90, 80)]
    [InlineData(Key.D0, KeyModifiers.Control, 140, 100)]
    [InlineData(Key.NumPad0, KeyModifiers.Control, 80, 100)]
    public void Target_ZoomKey_NextLevel(Key key, KeyModifiers modifiers, int current, int expected)
    {
        ZoomKeys.Target(key, modifiers, current).Should().Be(expected);
    }

    [Fact]
    public void Target_AtTheEnds_StaysThere()
    {
        ZoomKeys.Target(Key.OemPlus, KeyModifiers.Control, 150).Should().Be(150);
        ZoomKeys.Target(Key.OemMinus, KeyModifiers.Control, 80).Should().Be(80);
    }

    [Fact]
    public void Target_OutOfRangeCurrent_StepsFromTheNearestLevel()
    {
        ZoomKeys.Target(Key.OemPlus, KeyModifiers.Control, 400).Should().Be(150);
        ZoomKeys.Target(Key.OemMinus, KeyModifiers.Control, 103).Should().Be(90);
    }

    [Theory]
    [InlineData(Key.OemPlus, KeyModifiers.None)]
    [InlineData(Key.OemMinus, KeyModifiers.Shift)]
    [InlineData(Key.OemPlus, KeyModifiers.Control | KeyModifiers.Alt)]
    [InlineData(Key.OemPlus, KeyModifiers.Control | KeyModifiers.Meta)]
    [InlineData(Key.D0, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData(Key.D1, KeyModifiers.Control)]
    [InlineData(Key.Q, KeyModifiers.Control)]
    public void Target_NotAZoomKey_Null(Key key, KeyModifiers modifiers)
    {
        ZoomKeys.Target(key, modifiers, 100).Should().BeNull();
    }
}
