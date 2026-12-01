// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.VisualTree;
using Ft8Client.App.ViewModels;
using Ft8Client.App.Views;
using Ft8Client.Core.Services;

namespace Ft8Client.App.Tests;

/// <summary>
/// The status lights in the top bar (owner request 2026-11-30): a dot per connection, words only for what is retrying
/// or down, and the top bar kept on one line by dropping the words, then folding the dots into one.
/// </summary>
public class StatusLightsTests
{
    private static IndicatorViewModel Light(string label, ServiceHealth health) =>
        new(label, health switch { ServiceHealth.Ok => "ok", ServiceHealth.Degraded => "retrying", ServiceHealth.Down => "down", _ => "off" }, health, label + " detail");

    private static readonly IndicatorViewModel[] AllOk = [Light("Radio", ServiceHealth.Ok), Light("Audio", ServiceHealth.Ok), Light("QRZ", ServiceHealth.Ok)];

    [Fact]
    public void Attention_AllOkOrOff_NoWords()
    {
        StatusLights.Attention([.. AllOk, Light("eQSL", ServiceHealth.Off)]).Should().Be((string.Empty, ServiceHealth.Ok));
        StatusLights.Attention([]).Should().Be((string.Empty, ServiceHealth.Ok));
    }

    [Fact]
    public void Attention_OneRetrying_ItsWords()
    {
        StatusLights.Attention([.. AllOk, Light("eQSL", ServiceHealth.Degraded)]).Should().Be(("eQSL retrying", ServiceHealth.Degraded));
    }

    [Fact]
    public void Attention_DownAndRetrying_DownFirstWithCount()
    {
        var lights = new[] { Light("Radio", ServiceHealth.Ok), Light("eQSL", ServiceHealth.Degraded), Light("PSK Reporter", ServiceHealth.Down), Light("RBN", ServiceHealth.Degraded) };
        StatusLights.Attention(lights).Should().Be(("PSK Reporter down +2", ServiceHealth.Down));
    }

    [Fact]
    public void Attention_TwoDown_BarOrderBreaksTheTie()
    {
        var lights = new[] { Light("Radio", ServiceHealth.Down), Light("Audio", ServiceHealth.Down) };
        StatusLights.Attention(lights).Should().Be(("Radio down +1", ServiceHealth.Down));
    }

    [Theory]
    [InlineData(new[] { ServiceHealth.Ok, ServiceHealth.Off }, ServiceHealth.Ok)]
    [InlineData(new[] { ServiceHealth.Ok, ServiceHealth.Degraded }, ServiceHealth.Degraded)]
    [InlineData(new[] { ServiceHealth.Degraded, ServiceHealth.Down, ServiceHealth.Ok }, ServiceHealth.Down)]
    [InlineData(new[] { ServiceHealth.Off }, ServiceHealth.Off)]
    [InlineData(new ServiceHealth[0], ServiceHealth.Off)]
    public void Overall_WorstHealthWins(ServiceHealth[] healths, ServiceHealth expected)
    {
        StatusLights.Overall([.. healths.Select((h, i) => Light("S" + i, h))]).Should().Be(expected);
    }

    [Fact]
    public void Tip_EveryLightOnItsOwnLine()
    {
        StatusLights.Tip([Light("Radio", ServiceHealth.Ok), Light("eQSL", ServiceHealth.Degraded)])
            .Should().Be("Radio ok" + Environment.NewLine + "eQSL retrying");
        StatusLights.Tip([]).Should().Be("Connections");
    }

    [Theory]
    [InlineData(ServiceHealth.Off, false)]
    [InlineData(ServiceHealth.Ok, false)]
    [InlineData(ServiceHealth.Degraded, true)]
    [InlineData(ServiceHealth.Down, true)]
    public void NeedsAttention_RetryingOrDownOnly(ServiceHealth health, bool expected) =>
        Light("X", health).NeedsAttention.Should().Be(expected);

    [Fact]
    public Task ApplyLights_SameLights_ListLeftAlone() =>
        RadioControlsLayoutTests.RunAsync(1440, 900, (_, vm, window) =>
        {
            vm.HoldLightsForTests = true;
            vm.ApplyLights(AllOk);
            var changes = 0;
            void Count(object? s, NotifyCollectionChangedEventArgs e) => changes++;
            vm.Indicators.CollectionChanged += Count;
            try
            {
                vm.HoldLightsForTests = true;
                vm.ApplyLights([.. AllOk]);
                changes.Should().Be(0, "an unchanged set must not rebuild the open list (it flickered)");

                vm.HoldLightsForTests = true;

                vm.ApplyLights([AllOk[0], Light("Audio", ServiceHealth.Down), AllOk[2]]);
                changes.Should().Be(1, "only the light that changed is replaced");
                vm.Indicators[1].Health.Should().Be(ServiceHealth.Down);
                vm.StatusAttentionText.Should().Be("Audio down");
                vm.StatusAttentionHealth.Should().Be(ServiceHealth.Down);
                vm.StatusOverallHealth.Should().Be(ServiceHealth.Down);

                vm.HoldLightsForTests = true;

                vm.ApplyLights([AllOk[0]]);
                vm.Indicators.Should().Equal(AllOk[0]);
                vm.StatusAttentionText.Should().BeEmpty();
                vm.StatusLightsTip.Should().Be("Radio ok");

                vm.HoldLightsForTests = true;

                vm.ApplyLights([.. AllOk, Light("MQTT", ServiceHealth.Ok)]);
                vm.Indicators.Select(i => i.Label).Should().Equal("Radio", "Audio", "QRZ", "MQTT");
            }
            finally
            {
                vm.Indicators.CollectionChanged -= Count;
            }
        });

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(1440, 900)]
    [InlineData(1280, 720)]
    [InlineData(1100, 700)]
    public Task TopBar_AnyWidth_OneLineOrOneDot(int width, int height) =>
        RadioControlsLayoutTests.RunAsync(width, height, (_, vm, window) =>
        {
            vm.Tick();
            vm.HoldLightsForTests = true;
            vm.ApplyLights([.. AllOk, Light("eQSL", ServiceHealth.Degraded), Light("PSK Reporter", ServiceHealth.Ok)]);
            Settle(window);

            Lights(window).IsEffectivelyVisible.Should().BeTrue();
            var left = window.FindControl<StackPanel>("TopLeft")!;
            var right = window.FindControl<StackPanel>("TopRight")!;
            var oneDot = window.FindControl<Ellipse>("StatusOneDot")!;
            // Headless text is much wider than real text (the plain headless platform has no real fonts), so a bar can be
            // over-full however the lights fold; then they must be down to the one dot. Real fonts are checked in the
            // Skia previews on the pull request.
            if (!oneDot.IsVisible)
                (X(left, window) + left.Bounds.Width).Should().BeLessThanOrEqualTo(X(right, window) + 0.5, $"the top bar fits on one line at {width} px");
            if (width >= 1920)
            {
                window.FindControl<TextBlock>("StatusAttention")!.IsEffectivelyVisible.Should().BeTrue("a wide bar has room for the words");
                window.FindControl<ItemsControl>("StatusDots")!.IsEffectivelyVisible.Should().BeTrue();
            }
        });

    [Fact]
    public Task TopBar_Narrowed_WordsThenDotsFoldAndComeBack() =>
        RadioControlsLayoutTests.RunAsync(1920, 1080, (_, vm, window) =>
        {
            vm.Tick();
            vm.HoldLightsForTests = true;
            vm.ApplyLights([.. AllOk, Light("eQSL", ServiceHealth.Degraded)]);
            Settle(window);
            var words = window.FindControl<TextBlock>("StatusAttention")!;
            var dots = window.FindControl<ItemsControl>("StatusDots")!;
            var oneDot = window.FindControl<Ellipse>("StatusOneDot")!;
            words.IsEffectivelyVisible.Should().BeTrue();

            var bar = window.FindControl<DockPanel>("TopBar")!;
            var left = window.FindControl<StackPanel>("TopLeft")!;
            var right = window.FindControl<StackPanel>("TopRight")!;
            var wordsWidth = words.Bounds.Width;
            var natural = left.Bounds.Width + right.Bounds.Width;

            // Just too narrow for the words: they go, the dots stay.
            bar.Width = natural + 12 - 1;
            Settle(window);
            words.IsEffectivelyVisible.Should().BeFalse();
            dots.IsVisible.Should().BeTrue();
            oneDot.IsVisible.Should().BeFalse();

            // Too narrow for the dots as well: one dot in the worst colour.
            bar.Width = natural + 12 - wordsWidth - 6 - dots.Bounds.Width;
            Settle(window);
            dots.IsVisible.Should().BeFalse();
            oneDot.IsVisible.Should().BeTrue();
            vm.StatusOverallHealth.Should().Be(ServiceHealth.Degraded);

            // Room again: all back.
            bar.Width = double.NaN;
            Settle(window);
            words.IsEffectivelyVisible.Should().BeTrue();
            dots.IsVisible.Should().BeTrue();
            oneDot.IsVisible.Should().BeFalse();
        });

    [Fact]
    public Task TopBar_WordsAppearWhileRoomy_Shown() =>
        RadioControlsLayoutTests.RunAsync(1920, 1080, (_, vm, window) =>
        {
            vm.Tick();
            vm.HoldLightsForTests = true;
            vm.ApplyLights(AllOk);
            Settle(window);
            var words = window.FindControl<TextBlock>("StatusAttention")!;
            words.IsEffectivelyVisible.Should().BeFalse("nothing needs a look");

            vm.HoldLightsForTests = true;

            vm.ApplyLights([AllOk[0], Light("Audio", ServiceHealth.Down), AllOk[2]]);
            Settle(window);
            words.IsEffectivelyVisible.Should().BeTrue();
            words.Text.Should().Be("Audio down");
        });

    [Fact]
    public Task Lights_Click_ListsEveryConnectionWithDetail() =>
        RadioControlsLayoutTests.RunAsync(1440, 900, (_, vm, window) =>
        {
            vm.HoldLightsForTests = true;
            vm.ApplyLights([.. AllOk, Light("eQSL", ServiceHealth.Degraded)]);
            Settle(window);
            var lights = Lights(window);
            lights.Flyout!.ShowAt(lights);
            Settle(window);
            try
            {
                var flyoutContent = (Control)((Flyout)lights.Flyout).Content!;
                var shown = flyoutContent.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                shown.Should().Contain(["Connections", "Radio ok", "eQSL retrying", "eQSL detail"]);
                flyoutContent.GetVisualDescendants().OfType<Button>().Should().Contain(b => Equals(b.Content, "Open Diagnostics"));
            }
            finally
            {
                lights.Flyout.Hide();
            }
        });

    internal static Button Lights(Window window) => window.FindControl<Button>("StatusLightsButton")!;

    private static double X(Control c, Window window) => c.TranslatePoint(default, window)!.Value.X;

    // The fit runs on a posted job after a size change; settle twice so it has run and its result is laid out.
    private static void Settle(Window window)
    {
        RadioControlsLayoutTests.Settle(window);
        RadioControlsLayoutTests.Settle(window);
    }
}
