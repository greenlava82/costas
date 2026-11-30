// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Data.Database;
using Ft8Client.Data.Log;
using Ft8Client.Data.Reference;
using Ft8Client.Data.Secrets;
using Ft8Client.Data.Settings;

namespace Ft8Client.Data.Tests;

public class DatabaseAndSettingsTests
{
    [Fact]
    public void Open_NewFile_MigratesToLatestAndUsesWal()
    {
        var dir = Directory.CreateTempSubdirectory("ft8db").FullName;
        var db = new SqliteDatabase(Path.Combine(dir, "x.db"));
        using var c = db.Open();
        SqliteDatabase.Version(c).Should().Be(SqliteDatabase.LatestVersion);
        Dapper.SqlMapper.ExecuteScalar<string>(c, "PRAGMA journal_mode;").Should().Be("wal");
        // Re-opening does not re-run migrations.
        _ = new SqliteDatabase(Path.Combine(dir, "x.db"));
    }

    [Fact]
    public void BandStats_RoundTripUtcTimes()
    {
        var db = SqliteDatabase.InMemory(out var keep);
        using var _ = keep;
        var repo = new BandStatRepository(db);
        var t = new DateTime(2026, 1, 4, 2, 53, 45, DateTimeKind.Utc);
        repo.Add(t, "20m", "FT8", 23);
        var rows = repo.Since("20m", "FT8", t.AddHours(-1));
        rows.Should().ContainSingle().Which.Should().Be((t, 23));
        rows[0].SlotStartUtc.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Spots_DedupeByReceiverBandAndFiveMinutes_KeepsStrongest()
    {
        var db = SqliteDatabase.InMemory(out var keep);
        using var _ = keep;
        var repo = new SpotRepository(db);
        var t = new DateTime(2026, 1, 4, 2, 50, 0, DateTimeKind.Utc);
        SpotRecord S(int snr, int minute) => new() { MyCall = "W7LIT", RxCall = "ZL2RPA", Band = "20m", Mode = "FT8", Snr = snr, TimeUtc = t.AddMinutes(minute) };
        repo.Add(S(-20, 0)).Should().BeTrue();
        repo.Add(S(-22, 1)).Should().BeFalse();
        repo.Add(S(-15, 2)).Should().BeTrue();
        repo.Add(S(-25, 6)).Should().BeTrue();
        repo.Since(t).Select(s => s.Snr).Should().Equal(-15, -25);
        repo.Prune(t.AddHours(25)).Should().Be(2);
    }

    [Fact]
    public void SettingsStore_SaveLoad_RoundTripsAndHasNoSecrets()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        var store = new SettingsStore(path);
        var s = new AppSettings();
        s.Profile.Callsign = "W7LIT";
        s.Profile.Grid = "DN40";
        s.Operating.Band = "40m";
        store.Save(s);

        var json = File.ReadAllText(path);
        json.Should().Contain("\"callsign\": \"W7LIT\"");
        json.Should().NotContainAny("password", "apiKey", "qrzKey", "logbookKey");
        var back = store.Load();
        back.Profile.Callsign.Should().Be("W7LIT");
        back.Operating.Band.Should().Be("40m");
        back.Schema.Should().Be(AppSettings.CurrentSchema);
    }

    [Fact]
    public void SettingsStore_OldPskCountryCache_UsesConfiguredGridAndDropsCacheOnSave()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        File.WriteAllText(path, """
            { "schema": 2, "profiles": [ { "id": "home", "callsign": "W7LIT", "grid": "JO62" } ],
              "pskReporter": { "myDxcc": 291, "myDxccCall": "W7LIT", "bandActivity": true } }
            """);
        var store = new SettingsStore(path);
        var settings = store.Load();
        settings.Profile.Grid.Should().Be("JO62");
        settings.PskReporter.BandActivity.Should().BeTrue();

        store.Save(settings);

        File.ReadAllText(path).Should().NotContain("myDxcc");
        store.Load().Profile.Grid.Should().Be("JO62");
    }

    [Fact]
    public void SettingsStore_SavedBeforeMetersInComment_TurnsItOn()
    {
        new AppSettings().Operating.MetersInComment.Should().BeTrue();
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        File.WriteAllText(path, """{ "schemaVersion": 4, "operating": { "band": "20m", "autoLog": true } }""");

        new SettingsStore(path).Load().Operating.MetersInComment.Should().BeTrue("existing installs get the new default");
    }

    [Fact]
    public void SettingsStore_MetersInCommentTurnedOff_StaysOff()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        var store = new SettingsStore(path);
        var s = new AppSettings();
        s.Operating.MetersInComment = false;
        store.Save(s);

        store.Load().Operating.MetersInComment.Should().BeFalse();
    }

    [Fact]
    public void SettingsStore_SchemaZero_MigratesCallAndDropsSecrets()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        File.WriteAllText(path, """{ "callsign": "W7LIT", "grid": "DN40", "qrzPassword": "hunter2", "operating": { "band": "15m" } }""");
        var s = new SettingsStore(path).Load();
        s.Profile.Callsign.Should().Be("W7LIT");
        s.Profile.Grid.Should().Be("DN40");
        s.Operating.Band.Should().Be("15m");
        new SettingsStore(path).Save(s);
        File.ReadAllText(path).Should().NotContain("hunter2");
    }

    [Fact]
    public void SettingsStore_SchemaTwo_MovesLotwAccountIntoEveryProfile()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        File.WriteAllText(path, """
            { "schema": 2, "profiles": [ { "id": "home", "callsign": "W7LIT" }, { "id": "park", "callsign": "W7LIT/P" } ],
              "lotw": { "enabled": true, "username": "w7lit", "downloadHours": 6, "tqslPath": "C:\\TQSL\\tqsl.exe",
                        "stationLocation": "Home QTH", "uploadOnComplete": true, "userList": false } }
            """);
        var store = new SettingsStore(path);
        var s = store.Load();

        s.Schema.Should().Be(AppSettings.CurrentSchema);
        foreach (var p in s.Profiles)
        {
            p.Lotw.Enabled.Should().BeTrue(p.Id);
            p.Lotw.Username.Should().Be("w7lit", "every profile was using the shared account");
            p.Lotw.StationLocation.Should().Be("Home QTH");
            p.Lotw.UploadOnComplete.Should().BeTrue();
        }
        s.Lotw.DownloadHours.Should().Be(6, "the station's own LoTW settings stay shared");
        s.Lotw.TqslPath.Should().Be(@"C:\TQSL\tqsl.exe");
        s.Lotw.UserList.Should().BeFalse();

        store.Save(s);
        var back = store.Load();
        back.Profiles[1].Lotw.Username.Should().Be("w7lit");
    }

    [Fact]
    public void SettingsStore_SchemaThree_MovesContestExchangesIntoEveryProfile()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        File.WriteAllText(path, """
            { "schema": 3, "profiles": [ { "id": "home", "callsign": "W7LIT" }, { "id": "op", "callsign": "K0GST", "contestExchanges": { "FieldDay": "1D ID" } } ],
              "operating": { "contest": "RttyRoundup", "contestExchanges": { "RttyRoundup": "ID", "FieldDay": "2A ID" } } }
            """);
        var store = new SettingsStore(path);
        var s = store.Load();

        s.Schema.Should().Be(AppSettings.CurrentSchema);
        s.Profiles[0].ContestExchanges.Should().Equal(new Dictionary<string, string> { ["RttyRoundup"] = "ID", ["FieldDay"] = "2A ID" });
        s.Profiles[1].ContestExchanges.Should().Equal(new Dictionary<string, string> { ["FieldDay"] = "1D ID" }, "a profile's own exchanges are kept");
        s.Operating.Contest.Should().Be("RttyRoundup", "which contest is running stays shared");

        store.Save(s);
        System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!["operating"]!.AsObject().ContainsKey("contestExchanges").Should().BeFalse();
        store.Load().Profiles[0].ContestExchanges["RttyRoundup"].Should().Be("ID");
    }

    [Fact]
    public void SettingsStore_SchemaTwoWithoutLotw_ProfilesStartWithLotwOff()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        File.WriteAllText(path, """{ "schema": 2, "profiles": [ { "id": "home", "callsign": "W7LIT" } ] }""");
        var s = new SettingsStore(path).Load();
        s.Profile.Lotw.Enabled.Should().BeFalse();
        s.Profile.Lotw.Username.Should().BeNull();
    }

    [Fact]
    public void SettingsStore_SchemaOne_DropsBandLevelsWalkedDownToSilence()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        File.WriteAllText(path, """
            { "schema": 1, "profiles": [ { "id": "home", "audio": { "txGainDb": -8,
              "txGainByBand": { "20m": -40, "40m": -12.5, "17m": -28.5 } } },
              { "id": "away", "audio": { "txGainByBand": { "20m": -40 } } } ] }
            """);
        var s = new SettingsStore(path).Load();
        s.Schema.Should().Be(AppSettings.CurrentSchema);
        s.Profiles[0].Audio.TxGainByBand.Should().Equal(new Dictionary<string, double> { ["40m"] = -12.5 });
        s.Profiles[1].Audio.TxGainByBand.Should().BeEmpty(); // no level of its own: measured from the default
    }

    [Fact]
    public void SettingsStore_SchemaTwo_KeepsLowBandLevels()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        File.WriteAllText(path, """{ "schema": 2, "profiles": [ { "id": "home", "audio": { "txGainByBand": { "20m": -40 } } } ] }""");
        new SettingsStore(path).Load().Profile.Audio.TxGainByBand.Should().ContainKey("20m");
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)] // developer mode off: it was getting releases, and still does
    [InlineData(true, false, false)]
    public void SettingsStore_SchemaFour_MovesDevelopmentBuildsToUpdates(bool developerMode, bool developmentBuilds, bool follows)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        File.WriteAllText(path, $$"""{ "schema": 4, "developer": { "enabled": {{(developerMode ? "true" : "false")}}, "developmentBuilds": {{(developmentBuilds ? "true" : "false")}} } }""");
        var s = new SettingsStore(path).Load();
        s.Schema.Should().Be(AppSettings.CurrentSchema);
        s.Updates.DevelopmentBuilds.Should().Be(follows);
        s.Developer.Enabled.Should().Be(developerMode);
    }

    [Fact]
    public void SettingsStore_Corrupt_ReturnsDefaultsAndKeepsCopy()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        File.WriteAllText(path, "{ not json");
        new SettingsStore(path).Load().Operating.Band.Should().Be("20m");
        File.Exists(path + ".bad").Should().BeTrue();
    }

    [Fact]
    public void SettingsStore_Corrupt_UsesBackupFromPreviousSave()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        var store = new SettingsStore(path);
        var s = new AppSettings();
        s.Operating.Band = "40m";
        store.Save(s);
        s.Operating.Band = "15m";
        store.Save(s); // the 40 m file becomes the backup
        File.WriteAllText(path, "{ not json");

        var loaded = store.Load();

        loaded.Operating.Band.Should().Be("40m");
        store.LoadProblem.Should().Contain("previous save");
        File.ReadAllText(path + ".bad").Should().Be("{ not json");
    }

    [Fact]
    public void SettingsStore_WrongValueType_ReturnsDefaultsInsteadOfThrowing()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        File.WriteAllText(path, """{ "schema": "two", "operating": { "band": 20 } }""");
        var store = new SettingsStore(path);

        store.Load().Operating.Band.Should().Be("20m");
        store.LoadProblem.Should().Contain("defaults");
    }

    [Fact]
    public void SettingsStore_CorruptTwice_KeepsEarlierBadCopy()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        File.WriteAllText(path, "{ first");
        new SettingsStore(path).Load();
        File.WriteAllText(path, "{ second");
        new SettingsStore(path).Load();

        File.ReadAllText(path + ".bad").Should().Be("{ second");
        File.ReadAllText(path + ".bad.1").Should().Be("{ first");
    }

    [Fact]
    public void SettingsStore_GoodFile_NoLoadProblem()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        var store = new SettingsStore(path);
        store.Save(new AppSettings());
        store.Load();
        store.LoadProblem.Should().BeNull();
        File.Exists(path + ".tmp").Should().BeFalse();
    }

    [Fact]
    public void InMemorySecretStore_SetGetDelete()
    {
        var s = new InMemorySecretStore();
        s.Set(SecretNames.QrzLogbookKey("home"), "k");
        s.Get(SecretNames.QrzLogbookKey("home")).Should().Be("k");
        s.Delete(SecretNames.QrzLogbookKey("home"));
        s.Get(SecretNames.QrzLogbookKey("home")).Should().BeNull();
    }

    [Fact]
    public void ReferenceData_Frequencies_HasDefaultsAndBandEdgeGuard()
    {
        var t = ReferenceData.LoadFrequencies();
        t.Find("20m", Core.Mode.Ft8)!.DialHz.Should().Be(14_074_000);
        t.Find("40m", Core.Mode.Ft4)!.DialHz.Should().Be(7_047_500);
        t.Bands(Core.Mode.Ft8).Should().HaveCount(11);
        t.TransmitAllowed("20m", Core.Mode.Ft8, 14_074_000, 1500, out _).Should().BeTrue();
        t.TransmitAllowed("30m", Core.Mode.Ft8, 10_148_000, 2000, out var reason).Should().BeFalse();
        reason.Should().Contain("outside");
    }

    [Fact]
    public void ReferenceData_InstallCountryFile_RejectsGarbage()
    {
        var paths = new AppPaths(Directory.CreateTempSubdirectory("ft8ref").FullName);
        ReferenceData.TryInstallCountryFile(paths, "nonsense", out _).Should().BeFalse();
        ReferenceData.TryInstallCountryFile(paths, ReferenceData.BundledCountryText(), out var f).Should().BeTrue();
        f!.Entities.Count.Should().BeGreaterThan(300);
        ReferenceData.LoadCountries(paths).Version.Should().Be(f.Version);
    }

    [Fact]
    public void ReferenceData_WorldOutline_LoadsBundledLandAndBorders()
    {
        var o = ReferenceData.LoadWorldOutline();
        o.Land.Count.Should().BeGreaterThan(100);
        o.Borders.Count.Should().BeGreaterThan(100);
    }

    [Fact]
    public void SettingsStore_WaterfallCallsigns_OnUntilSwitchedOffAndRemembered()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        // Settings saved before the switch existed have no value for it: the callsigns are shown.
        File.WriteAllText(path, """{ "schema": 2, "profiles": [ { "id": "home", "callsign": "W7LIT" } ], "window": { "waterfallHeight": 200 } }""");
        var store = new SettingsStore(path);
        var s = store.Load();
        s.Window.WaterfallCallsigns.Should().BeTrue();

        s.Window.WaterfallCallsigns = false;
        store.Save(s);

        store.Load().Window.WaterfallCallsigns.Should().BeFalse();
        store.Load().Window.WaterfallHeight.Should().Be(200);
    }

    [Fact]
    public void SettingsStore_OldFileWithoutKeyboardWaterfall_PskStartsTallFt8Kept()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        File.WriteAllText(path, """{ "schema": 2, "profiles": [ { "id": "home", "callsign": "W7LIT" } ], "window": { "waterfallHeight": 120 } }""");
        var store = new SettingsStore(path);

        var s = store.Load();

        s.Window.WaterfallHeightFor(keyboard: false).Should().Be(120);
        s.Window.WaterfallHeightFor(keyboard: true).Should().Be(WindowOptions.DefaultKeyboardWaterfallHeight);
    }

    [Fact]
    public void WindowOptions_SetWaterfallHeight_EachKindKeepsItsOwn()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("ft8set").FullName, "settings.json");
        var store = new SettingsStore(path);
        var s = store.Load();

        s.Window.SetWaterfallHeight(keyboard: true, 300);
        s.Window.SetWaterfallHeight(keyboard: false, 90);
        store.Save(s);

        var back = store.Load().Window;
        back.KeyboardWaterfallHeight.Should().Be(300);
        back.WaterfallHeight.Should().Be(90);
        back.WaterfallHeightFor(keyboard: true).Should().Be(300);
        back.WaterfallHeightFor(keyboard: false).Should().Be(90);
    }
}
