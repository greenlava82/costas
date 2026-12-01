// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Avalonia.Headless;
using Ft8Client.App.Services;
using Ft8Client.App.ViewModels;
using Ft8Client.Data.Database;
using Ft8Client.Data.Settings;
using Microsoft.Data.Sqlite;

namespace Ft8Client.App.Tests;

/// <summary>RTTY's own macros, beside PSK's (Ham Digi comparison item 15).</summary>
public class RttyMacrosTests
{
    private static OperatingSettings Operating(bool separate, params (int Key, string Text)[] rtty) => new()
    {
        Macros = [new MacroOptions { Key = 1, Label = "CQ", Text = "cq cq de {MYCALL} k" }],
        SeparateRttyMacros = separate,
        RttyMacros = [.. rtty.Select(r => new MacroOptions { Key = r.Key, Label = $"F{r.Key}", Text = r.Text })],
    };

    [Fact]
    public void RttyMacros_Shared_Null()
    {
        SettingsMapper.RttyMacros(Operating(false, (1, "RYRY CQ DE {MYCALL} K"))).Should().BeNull();
    }

    [Fact]
    public void RttyMacros_Separate_TheStoredRttyList()
    {
        var m = SettingsMapper.RttyMacros(Operating(true, (1, "RYRY CQ DE {MYCALL} K")));
        m.Should().NotBeNull();
        m!.Single().Text.Should().Be("RYRY CQ DE {MYCALL} K");
    }

    [Fact]
    public void RttyMacros_SeparateButNoneStored_FallsBackToPsk()
    {
        SettingsMapper.RttyMacros(Operating(true, (2, "  ")))!.Single().Text.Should().Be("cq cq de {MYCALL} k");
    }

    [Fact]
    public void StoredRttyMacros_KeptEvenWhileShared()
    {
        SettingsMapper.StoredRttyMacros(Operating(false, (1, "RYRY CQ"))).Single().Text.Should().Be("RYRY CQ");
        SettingsMapper.StoredRttyMacros(Operating(false)).Should().BeEmpty();
    }

    [Fact]
    public void ToConfig_Separate_CarriesRttyMacros()
    {
        var s = new AppSettings();
        s.Operating.SeparateRttyMacros = true;
        s.Operating.RttyMacros = [new MacroOptions { Key = 1, Label = "CQ", Text = "RYRY CQ DE {MYCALL} K" }];

        var config = SettingsMapper.ToConfig(s);

        config.RttyMacros!.Single().Text.Should().Be("RYRY CQ DE {MYCALL} K");
    }

    [Fact]
    public void MacroCheck_PskList_NoRttyCharacterWarning()
    {
        var rows = new[] { new MacroEditViewModel(1, "Mail", "my mail is w7lit@example.org") };

        SettingsViewModel.MacroCheck(rows, "PSK").Should().BeNull("PSK's own macros never go out in RTTY");
        SettingsViewModel.MacroCheck(rows).Should().NotBeNull("a shared macro is also sent in RTTY");
    }

    [Fact]
    public void MacroCheck_RttyListEmpty_WarnsItFallsBackToPsk()
    {
        var check = SettingsViewModel.MacroCheck([new MacroEditViewModel(1, "", "")], "RTTY");

        check!.Value.Blocking.Should().BeFalse();
        check.Value.Text.Should().Contain("RTTY will use the PSK macros");
    }

    [Fact]
    public void MacroCheck_RttyListProblem_NamesTheList()
    {
        var check = SettingsViewModel.MacroCheck([new MacroEditViewModel(3, "Ex", "UR {RTS}")], "RTTY");

        check!.Value.Blocking.Should().BeTrue();
        check.Value.Text.Should().StartWith("RTTY F3 Ex:");
    }

    [Fact]
    public Task TurnOn_FirstTime_RttyListStartsAsACopyOfPsk() => WithSettings((host, vm) =>
    {
        vm.Macros[0].Text = "cq cq de {MYCALL} k";
        vm.SeparateRttyMacros = true;

        vm.MacrosHeading.Should().Be("PSK macros");
        vm.RttyMacros.Where(m => m.Text.Length > 0).Select(m => (m.Key, m.Text))
            .Should().Equal(vm.Macros.Where(m => m.Text.Length > 0).Select(m => (m.Key, m.Text)));
    });

    [Fact]
    public Task Save_SeparateLists_EachStoredAndUsedByTheSession() => WithSettings((host, vm) =>
    {
        vm.SeparateRttyMacros = true;
        vm.RttyMacros[0].Text = "RYRYRY CQ CQ DE {MYCALL} {MYCALL} K";
        vm.SaveCommand.Execute(null);

        vm.Message.Should().BeEmpty();
        var o = host.Settings.Current.Operating;
        o.SeparateRttyMacros.Should().BeTrue();
        o.RttyMacros.Single(m => m.Key == 1).Text.Should().Be("RYRYRY CQ CQ DE {MYCALL} {MYCALL} K");
        o.Macros.Single(m => m.Key == 1).Text.Should().NotStartWith("RYRY", "the PSK list is untouched");
    });

    [Fact]
    public Task Save_SwitchedBackOff_RttyListKeptForNextTime() => WithSettings((host, vm) =>
    {
        vm.SeparateRttyMacros = true;
        vm.RttyMacros[0].Text = "RYRY CQ DE {MYCALL} K";
        vm.SaveCommand.Execute(null);

        var again = new SettingsViewModel(host);
        again.SeparateRttyMacros.Should().BeTrue();
        again.RttyMacros[0].Text.Should().Be("RYRY CQ DE {MYCALL} K");
        again.SeparateRttyMacros = false;
        again.SaveCommand.Execute(null);

        host.Settings.Current.Operating.SeparateRttyMacros.Should().BeFalse();
        SettingsMapper.RttyMacros(host.Settings.Current.Operating).Should().BeNull();
        var third = new SettingsViewModel(host);
        third.MacrosHeading.Should().Be("Macros");
        third.RttyMacros[0].Text.Should().Be("RYRY CQ DE {MYCALL} K", "turning the switch on again brings them back");
    });

    [Fact]
    public Task RemoveAndAdd_RttyRow_ChangesOnlyTheRttyList() => WithSettings((host, vm) =>
    {
        vm.SeparateRttyMacros = true;
        var pskCount = vm.Macros.Count;
        vm.AddRttyMacroCommand.Execute(null);
        vm.RttyMacros.Should().HaveCount(6);
        vm.RemoveMacroCommand.Execute(vm.RttyMacros[^1]);
        vm.RttyMacros.Should().HaveCount(5);
        vm.RemoveMacroCommand.Execute(vm.RttyMacros[0]);

        vm.RttyMacros[0].Text.Should().BeEmpty();
        vm.Macros.Should().HaveCount(pskCount);
        vm.Macros[0].Text.Should().NotBeEmpty();
    });

    [Fact]
    public Task RestoreRttyMacros_PutsTheDefaultsBackInTheRttyListOnly() => WithSettings((host, vm) =>
    {
        vm.SeparateRttyMacros = true;
        vm.Macros[0].Text = "cq de {MYCALL} k";
        vm.RttyMacros[0].Text = "RYRY";
        vm.RestoreRttyMacrosCommand.Execute(null);

        vm.RttyMacros.Select(m => m.Text).Should().Equal(Core.Keyboard.Macro.Defaults.Select(m => m.Text));
        vm.Macros[0].Text.Should().Be("cq de {MYCALL} k");
    });

    private static async Task WithSettings(Action<AppHost, SettingsViewModel> test)
    {
        var dir = Path.Combine(Path.GetTempPath(), "costas-rttymacros-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        var settings = new AppSettings { SetupComplete = true };
        settings.Profile.Callsign = "N0CALL";
        settings.Profile.Grid = "DN40";
        settings.Updates.CheckEnabled = false;
        settings.PskReporter.FeedEnabled = false;
        settings.Usage.Enabled = false;
        settings.Dxpeditions.Enabled = false;
        new SettingsStore(Path.Combine(dir, "settings.json")).Save(settings);
        SqliteDatabase? database = null;
        try
        {
            await using var host = await AppHost.StartAsync(TestHost.Args(dir));
            database = host.Database;
            var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(RttyMacrosTests).Assembly);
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
