// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.App.ViewModels;
using Ft8Client.Data.Database;
using Microsoft.Data.Sqlite;

namespace Ft8Client.App.Tests;

public class RadioPowerSwitchTests
{
    [Fact]
    public async Task Setup_SavedChoices_ShownOnTheRadioStep()
    {
        await WithHost(host =>
        {
            host.Settings.Update(s =>
            {
                s.Profile.Rig.PowerOnAtStart = true;
                s.Profile.Rig.PowerOffAtClose = false;
            });

            var vm = new SetupViewModel(host);

            vm.PowerOnAtStart.Should().BeTrue();
            vm.PowerOffAtClose.Should().BeFalse();
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Setup_Defaults_BothOff()
    {
        await WithHost(host =>
        {
            var vm = new SetupViewModel(host);

            vm.PowerOnAtStart.Should().BeFalse();
            vm.PowerOffAtClose.Should().BeFalse();
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task PowerOffOnExit_Simulating_NeverSwitchesOff()
    {
        await WithHost(async host =>
        {
            host.Settings.Update(s => s.Profile.Rig.PowerOffAtClose = true);

            (await host.PowerOffOnExitAsync()).Should().BeFalse("a replayed recording has no radio to switch off");
        });
    }

    [Fact]
    public async Task PowerOffOnExit_SettingOff_DoesNothing()
    {
        await WithHost(async host =>
        {
            (await host.PowerOffOnExitAsync()).Should().BeFalse();
        });
    }

    private static async Task WithHost(Func<AppHost, Task> test)
    {
        var dir = Path.Combine(Path.GetTempPath(), "costas-power-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        SqliteDatabase? database = null;
        try
        {
            await using var host = await AppHost.StartAsync(TestHost.Args(dir));
            database = host.Database;
            await test(host);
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
