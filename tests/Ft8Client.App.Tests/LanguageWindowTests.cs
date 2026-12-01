// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ft8Client.App.Localization;
using Ft8Client.App.ViewModels;
using Ft8Client.App.Views;
using Ft8Client.Data.Database;
using Ft8Client.Data.Settings;
using Microsoft.Data.Sqlite;

namespace Ft8Client.App.Tests;

[Collection(LanguageCollection.Name)]
public class LanguageWindowTests
{
    public static TheoryData<string> Translated => new(UiLanguage.All.Where(l => l != UiLanguage.English).Select(l => l.Code));

    [Theory]
    [MemberData(nameof(Translated))]
    public async Task Windows_EachLanguage_ShowNoEnglishThatHasATranslation(string code)
    {
        var language = UiLanguage.All.Single(l => l.Code == code);
        var tr = Translations.Load(language);
        var dir = Path.Combine(Path.GetTempPath(), "costas-language-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        var settings = new AppSettings { SetupComplete = true };
        settings.Updates.CheckEnabled = false;
        settings.PskReporter.FeedEnabled = false;
        settings.Usage.Enabled = false;
        settings.Dxpeditions.Enabled = false;
        new SettingsStore(Path.Combine(dir, "settings.json")).Save(settings);
        SqliteDatabase? database = null;
        Loc.Use(tr);
        try
        {
            await using var host = await AppHost.StartAsync(TestHost.Args(dir));
            database = host.Database;
            var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(LanguageWindowTests).Assembly);
            await session.DispatchThenStop(host, () =>
            {
                var english = new List<string>();
                var shown = new HashSet<string>(StringComparer.Ordinal);

                var main = new MainWindow { DataContext = new MainViewModel(host), Width = 1440, Height = 900 };
                main.Show();
                try
                {
                    var vm = (MainViewModel)main.DataContext!;
                    for (var tab = 0; tab < MainViewModel.PanelNames.Length; tab++)
                    {
                        vm.Tab = tab;
                        Settle(main);
                        Collect(main, tr, english, shown);
                    }
                }
                finally
                {
                    main.Close();
                }

                var settingsVm = new SettingsViewModel(host);
                var settingsWindow = new SettingsWindow { DataContext = settingsVm };
                settingsWindow.Show();
                try
                {
                    var pages = settingsWindow.FindControl<TabControl>("Pages")!;
                    foreach (var page in pages.Items.OfType<TabItem>().ToList())
                    {
                        pages.SelectedItem = page;
                        Settle(settingsWindow);
                        Collect(settingsWindow, tr, english, shown);
                    }

                    // The note under the language list: the language in use is machine-translated; another one waits for a restart.
                    settingsVm.Language = settingsVm.Languages.Single(l => l.Setting == code);
                    settingsVm.LanguageNote.Should().Be(Loc.F("{0} is a machine translation that a native speaker has not checked yet. Report a wrong or odd word with ☰ › Report a problem.", language.Name));
                    settingsVm.Language = settingsVm.Languages.Single(l => l.Setting == UiLanguage.English.Code);
                    settingsVm.LanguageNote.Should().Be(Loc.F("Costas switches to {0} the next time it starts.", "English"));
                    settingsVm.Languages[0].Name.Should().Be(tr.Get("Same as this computer"));
                }
                finally
                {
                    settingsWindow.Close();
                }

                var setupVm = new SetupViewModel(host);
                var setup = new SetupWindow { DataContext = setupVm };
                setup.Show();
                try
                {
                    for (var step = 0; step < setupVm.Steps.Count; step++)
                    {
                        setupVm.Step = step;
                        Settle(setup);
                        Collect(setup, tr, english, shown);
                    }
                }
                finally
                {
                    setup.Close();
                }

                // Country names come from the DXCC country file and stay as it spells them (Antarctica is both a continent
                // and a country).
                var countries = host.Countries.Entities.Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
                english.Distinct().Where(t => !countries.Contains(t)).Should().BeEmpty("every text with a {0} translation shows translated", code);
                shown.Should().Contain([tr.Get("Operate"), tr.Get("Appearance"), tr.Get("Language")], "the windows really are in {0}", code);
            }, CancellationToken.None);

            Loc.Date(new DateTime(2026, 3, 2), "ddd d MMM").Should().Be($"{tr.Get("Mon")} 2 {tr.Get("Mar")}");
        }
        finally
        {
            Loc.Use(Translations.English);
            if (database is not null)
            {
                using var connection = database.Open();
                SqliteConnection.ClearPool(connection);
            }
            AppearanceTests.DeleteWhenSettled(dir);
        }
    }

    private static void Settle(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    // Every text on screen: text blocks (buttons, labels and headers all draw through them), tooltips and the title.
    // A text that is the English of something with a translation means a text was not wrapped.
    private static void Collect(Window window, Translations tr, List<string> english, HashSet<string> shown)
    {
        var texts = new List<string?> { window.Title };
        foreach (var visual in window.GetVisualDescendants())
        {
            if (visual is TextBlock { Text: var text }) texts.Add(text);
            if (visual is Control control && ToolTip.GetTip(control) is string tip) texts.Add(tip);
        }
        foreach (var text in texts.OfType<string>().Where(t => t.Length > 0))
        {
            shown.Add(text);
            if (tr.Texts.TryGetValue(text, out var translated) && translated != text) english.Add(text);
        }
    }
}
