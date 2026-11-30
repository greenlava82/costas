// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Ft8Client.App.Services;
using Ft8Client.App.Views;

namespace Ft8Client.App.Tests;

/// <summary>
/// The zoom every window shares. The zoom is one value for the app, so each test changes it and puts it back inside a
/// single UI-thread call: no other test's window can lay out at the wrong zoom in between.
/// </summary>
public class WindowZoomTests
{
    [Fact]
    public Task EveryWindow_Constructed_ContentSitsInAZoomHost() => OnUiThread(() =>
    {
        var types = typeof(MainWindow).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Window)) && !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) is not null)
            .ToList();
        types.Should().HaveCountGreaterThanOrEqualTo(11);
        foreach (var type in types)
        {
            var window = (Window)Activator.CreateInstance(type)!;
            window.Content.Should().BeOfType<ZoomHost>(type.Name + " must call WindowZoom.Attach after InitializeComponent");
            ((ZoomHost)window.Content!).Child.Should().NotBeNull(type.Name);
        }
    });

    [Fact]
    public Task Attach_Twice_WrapsOnce() => OnUiThread(() =>
    {
        var window = new Window { Content = new TextBlock { Text = "x" } };
        WindowZoom.Attach(window);
        WindowZoom.Attach(window);
        ((ZoomHost)window.Content!).Child.Should().BeOfType<TextBlock>();
    });

    [Fact]
    public Task Set_DialogOpen_ScalesItsContentAndSize() => OnUiThread(() =>
    {
        var window = new Window { Width = 500, Height = 400, MinWidth = 300, MinHeight = 200, Content = new Border { Width = 100, Height = 50 } };
        WindowZoom.Attach(window);
        window.Show();
        var host = (ZoomHost)window.Content!;
        host.LayoutTransform.Should().BeNull("at 100 % nothing is transformed");

        WindowZoom.Set(120);

        WindowZoom.Percent.Should().Be(120);
        window.Width.Should().Be(600);
        window.Height.Should().Be(480);
        window.MinWidth.Should().Be(360);
        window.MinHeight.Should().Be(240);
        host.Scale.Should().BeApproximately(1.2, 0.0001);
        var scale = host.LayoutTransform.Should().BeOfType<ScaleTransform>().Subject;
        scale.ScaleX.Should().BeApproximately(1.2, 0.0001);
        scale.ScaleY.Should().BeApproximately(1.2, 0.0001);
        window.UpdateLayout();
        host.DesiredSize.Width.Should().BeApproximately(120, 0.5, "the content takes up 20 % more room");

        WindowZoom.Set(100);

        window.Width.Should().Be(500);
        window.Height.Should().Be(400);
        host.LayoutTransform.Should().BeNull();
        window.Close();
    });

    [Fact]
    public Task Attach_WhileZoomed_DialogOpensAtTheZoomedSize() => OnUiThread(() =>
    {
        WindowZoom.Set(150);
        var window = new Window { Width = 400, Height = 300, Content = new TextBlock() };
        WindowZoom.Attach(window);

        window.Width.Should().Be(600);
        window.Height.Should().Be(450);
    });

    [Fact]
    public Task Attach_MainWindow_KeepsItsSize() => OnUiThread(() =>
    {
        var window = new Window { Width = 1440, Height = 900, Content = new TextBlock() };
        WindowZoom.Attach(window, scaleSize: false);
        window.Show();

        WindowZoom.Set(130);

        window.Width.Should().Be(1440);
        window.Height.Should().Be(900);
        ((ZoomHost)window.Content!).Scale.Should().BeApproximately(1.3, 0.0001);
        window.Close();
    });

    [Fact]
    public Task Set_SizeToContentHeight_OnlyTheWidthScales() => OnUiThread(() =>
    {
        var window = new Window { Width = 480, SizeToContent = SizeToContent.Height, Content = new TextBlock() };
        WindowZoom.Attach(window);

        WindowZoom.Set(110);

        window.Width.Should().Be(528);
        window.SizeToContent.Should().Be(SizeToContent.Height);
        double.IsNaN(window.Height).Should().BeTrue("the height still follows the content");
    });

    [Fact]
    public Task Set_ClosedWindow_NotResized() => OnUiThread(() =>
    {
        var window = new Window { Width = 400, Height = 300, Content = new TextBlock() };
        WindowZoom.Attach(window);
        window.Show();
        window.Close();

        WindowZoom.Set(140);

        window.Width.Should().Be(400);
    });

    [Fact]
    public Task Set_OutOfRange_PulledIn() => OnUiThread(() =>
    {
        WindowZoom.Set(1000);
        WindowZoom.Percent.Should().Be(150);
        WindowZoom.Set(10);
        WindowZoom.Percent.Should().Be(80);
    });

    [Fact]
    public Task Key_NoSaver_SetsTheZoom() => OnUiThread(() =>
    {
        WindowZoom.Key(Key.OemPlus, KeyModifiers.Control).Should().BeTrue();
        WindowZoom.Percent.Should().Be(110);
        WindowZoom.Key(Key.D0, KeyModifiers.Control).Should().BeTrue();
        WindowZoom.Percent.Should().Be(100);
        WindowZoom.Key(Key.Q, KeyModifiers.Control).Should().BeFalse();
    });

    [Fact]
    public Task Key_WithSaver_SavesAndLeavesTheApplyingToTheSettings() => OnUiThread(() =>
    {
        var saved = new List<int>();
        WindowZoom.Save = saved.Add;
        try
        {
            WindowZoom.Key(Key.OemMinus, KeyModifiers.Control).Should().BeTrue();
            saved.Should().Equal(90);
            WindowZoom.Percent.Should().Be(100, "the settings change applies it");
        }
        finally
        {
            WindowZoom.Save = null;
        }
    });

    [Fact]
    public Task KeyDown_InAnAttachedWindow_Zooms() => OnUiThread(() =>
    {
        var box = new TextBox();
        var window = new Window { Width = 400, Height = 300, Content = box };
        WindowZoom.Attach(window);
        window.Show();
        box.Focus();

        window.KeyPressQwerty(PhysicalKey.Equal, RawInputModifiers.Control);

        WindowZoom.Percent.Should().Be(110);
        box.Text.Should().BeNullOrEmpty("a zoom key types nothing");
        window.Close();
    });

    private static async Task OnUiThread(Action test)
    {
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(WindowZoomTests).Assembly);
        await session.Dispatch(() =>
        {
            try
            {
                test();
            }
            finally
            {
                WindowZoom.Set(ZoomKeys.Normal);
            }
        }, CancellationToken.None);
    }
}
