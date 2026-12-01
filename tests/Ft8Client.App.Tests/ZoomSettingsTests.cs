// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Avalonia.Headless;
using Ft8Client.App.ViewModels;
using Ft8Client.Data.Database;
using Ft8Client.Data.Settings;
using Microsoft.Data.Sqlite;

namespace Ft8Client.App.Tests;

/// <summary>Settings › Appearance › Zoom.</summary>
public class ZoomSettingsTests
{
    [Fact]
    public void Zoom_NewSettings_Normal()
    {
        new AppearanceOptions().Zoom.Should().Be(100);
    }

    [Fact]
    public void Zoom_OlderSettingsFileWithoutIt_Normal()
    {
        var dir = Path.Combine(Path.GetTempPath(), "costas-zoomfile-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, """{"Schema":5,"Appearance":{"Theme":"dark"}}""");
            var loaded = new SettingsStore(path).Load();
            loaded.Appearance.Theme.Should().Be("dark");
            loaded.Appearance.Zoom.Should().Be(100);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("100 %", 100)]
    [InlineData("130 %", 130)]
    [InlineData("80%", 80)]
    [InlineData("999 %", 150)]
    [InlineData("big", 100)]
    [InlineData(null, 100)]
    public void ZoomPercent_Text_Level(string? text, int expected)
    {
        SettingsViewModel.ZoomPercent(text).Should().Be(expected);
    }

    [Fact]
    public void ZoomChoices_EveryLevel_RoundTrips()
    {
        var choices = Views.ZoomKeys.Levels.Select(SettingsViewModel.ZoomText).ToList();
        choices.Should().Contain("100 %");
        choices.Select(SettingsViewModel.ZoomPercent).Should().Equal(Views.ZoomKeys.Levels);
    }

    [Fact]
    public Task Save_ZoomChosen_Stored() => WithSettings(400, (host, vm) =>
    {
        vm.Zoom.Should().Be("150 %", "a value out of range in the file shows as the nearest level");
        vm.ZoomChoices.Should().Contain(vm.Zoom);
        vm.Zoom = "120 %";
        vm.SaveCommand.Execute(null);

        vm.Message.Should().BeEmpty();
        host.Settings.Current.Appearance.Zoom.Should().Be(120);
    });

    [Fact]
    public Task Save_ZoomKeyPressedWhileSettingsOpen_NotUndone() => WithSettings(100, (host, vm) =>
    {
        // Ctrl+Plus with Settings open saves the zoom at once; saving other settings must not put the old zoom back.
        host.Settings.Update(s => s.Appearance.Zoom = 130);
        vm.Callsign = "K0GST";
        vm.SaveCommand.Execute(null);

        host.Settings.Current.Profile.Callsign.Should().Be("K0GST");
        host.Settings.Current.Appearance.Zoom.Should().Be(130);
    });

    private static async Task WithSettings(int zoom, Action<AppHost, SettingsViewModel> test)
    {
        var dir = Path.Combine(Path.GetTempPath(), "costas-zoom-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        var settings = new AppSettings { SetupComplete = true };
        settings.Profile.Callsign = "N0CALL";
        settings.Profile.Grid = "DN40";
        settings.Updates.CheckEnabled = false;
        settings.PskReporter.FeedEnabled = false;
        settings.Usage.Enabled = false;
        settings.Dxpeditions.Enabled = false;
        settings.Appearance.Zoom = zoom;
        new SettingsStore(Path.Combine(dir, "settings.json")).Save(settings);
        SqliteDatabase? database = null;
        try
        {
            await using var host = await AppHost.StartAsync(TestHost.Args(dir));
            database = host.Database;
            var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(ZoomSettingsTests).Assembly);
            await session.DispatchThenStop(host, () => test(host, new SettingsViewModel(host)), CancellationToken.None);
        }
        finally
        {
            if (database is not null)
            {
                using var connection = database.Open();
                SqliteConnection.ClearPool(connection);
            }
            AppearanceTests.DeleteWhenSettled(dir);
        }
    }
}
