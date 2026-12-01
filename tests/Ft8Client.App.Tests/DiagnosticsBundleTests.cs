// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.IO.Compression;
using Ft8Client.App.Services;

namespace Ft8Client.App.Tests;

public class DiagnosticsBundleTests
{
    [Fact]
    public void Write_SecretsInSettingsLogsAndRows_RemovedEverywhere()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ft8d-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "logs"));
        try
        {
            const string key = "ABCD-1234-EF56-7890";
            const string password = "hunter2pass";
            File.WriteAllText(Path.Combine(dir, "settings.json"), $"{{\"stray\":\"{key}\"}}");
            File.WriteAllText(Path.Combine(dir, "logs", "app-1.log"), $"oops {password} and {key}\n");
            var zipPath = Path.Combine(dir, "bundle.zip");
            DiagnosticsBundle.Write(zipPath, Path.Combine(dir, "settings.json"), Path.Combine(dir, "logs"), [("Note", $"value {key}")], [key, password, "abc"]);

            using var zip = ZipFile.OpenRead(zipPath);
            zip.Entries.Select(e => e.FullName).Should().BeEquivalentTo("settings.json", "logs/app-1.log", "diagnostics.txt");
            foreach (var e in zip.Entries)
            {
                using var r = new StreamReader(e.Open());
                var text = r.ReadToEnd();
                text.Should().NotContain(key).And.NotContain(password);
                text.Should().Contain("[removed]");
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Write_CatLog_AddedAsItsOwnFileWithSecretsRemoved()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ft8d-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var zipPath = Path.Combine(dir, "bundle.zip");
            DiagnosticsBundle.Write(zipPath, Path.Combine(dir, "settings.json"), Path.Combine(dir, "logs"), [], ["secretpass"],
                "21:59:16.120 control  > f  < RPRT 0  (3 ms)\nrigctld started --password=secretpass");

            using var zip = ZipFile.OpenRead(zipPath);
            zip.Entries.Select(e => e.FullName).Should().BeEquivalentTo("cat-log.txt", "diagnostics.txt");
            using var r = new StreamReader(zip.GetEntry("cat-log.txt")!.Open());
            var text = r.ReadToEnd();
            text.Should().Contain("> f").And.NotContain("secretpass").And.Contain("[removed]");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Write_FileAlreadyExists_ReplacesItWithTheNewBundle()
    {
        var dir = NewDir();
        try
        {
            var zipPath = Path.Combine(dir, "bundle.zip");
            File.WriteAllText(zipPath, "an old file that is not a zip");

            DiagnosticsBundle.Write(zipPath, Path.Combine(dir, "settings.json"), Path.Combine(dir, "logs"), [("Note", "new")], []);

            using var zip = ZipFile.OpenRead(zipPath);
            ReadEntry(zip, "diagnostics.txt").Should().Contain("Note: new");
            Directory.GetFiles(dir).Should().ContainSingle("the temporary file is moved into place, not left beside it");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Write_SameNameTwice_SecondBundleReplacesTheFirst()
    {
        var dir = NewDir();
        try
        {
            var zipPath = Path.Combine(dir, "bundle.zip");
            DiagnosticsBundle.Write(zipPath, Path.Combine(dir, "settings.json"), Path.Combine(dir, "logs"), [("Run", "1")], []);
            DiagnosticsBundle.Write(zipPath, Path.Combine(dir, "settings.json"), Path.Combine(dir, "logs"), [("Run", "2")], []);

            using var zip = ZipFile.OpenRead(zipPath);
            ReadEntry(zip, "diagnostics.txt").Should().Contain("Run: 2").And.NotContain("Run: 1");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Write_FailsPartWay_LeavesNoFileBehindAndKeepsTheOldOne()
    {
        var dir = NewDir();
        try
        {
            var zipPath = Path.Combine(dir, "bundle.zip");
            File.WriteAllText(zipPath, "old");

            var act = () => DiagnosticsBundle.Write(zipPath, Path.Combine(dir, "settings.json"), Path.Combine(dir, "logs"), FailingRows(), []);

            act.Should().Throw<IOException>();
            File.ReadAllText(zipPath).Should().Be("old");
            Directory.GetFiles(dir).Should().ContainSingle("the half-written temporary file is removed");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void NewPath_NameFree_UsesTheUtcTime()
    {
        var dir = NewDir();
        try
        {
            DiagnosticsBundle.NewPath(dir, new DateTime(2026, 12, 1, 18, 43, 5, DateTimeKind.Utc))
                .Should().Be(Path.Combine(dir, "diagnostics-20261201-184305.zip"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void NewPath_NameTaken_AddsTheNextFreeNumber()
    {
        var dir = NewDir();
        try
        {
            var t = new DateTime(2026, 12, 1, 18, 43, 5, DateTimeKind.Utc);
            File.WriteAllText(Path.Combine(dir, "diagnostics-20261201-184305.zip"), "");
            File.WriteAllText(Path.Combine(dir, "diagnostics-20261201-184305-2.zip"), "");
            Directory.CreateDirectory(Path.Combine(dir, "diagnostics-20261201-184305-3.zip"));

            DiagnosticsBundle.NewPath(dir, t).Should().Be(Path.Combine(dir, "diagnostics-20261201-184305-4.zip"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void TrySave_TwiceInTheSameSecond_SavesTwoSeparateBundles()
    {
        var dir = NewDir();
        try
        {
            var t = new DateTime(2026, 12, 1, 18, 43, 5, DateTimeKind.Utc);
            var settings = Path.Combine(dir, "settings.json");
            File.WriteAllText(settings, "{}");

            DiagnosticsBundle.TrySave(dir, t, settings, Path.Combine(dir, "logs"), [("Click", "1")], [], null, out var first, out var e1).Should().BeTrue();
            DiagnosticsBundle.TrySave(dir, t, settings, Path.Combine(dir, "logs"), [("Click", "2")], [], null, out var second, out var e2).Should().BeTrue();

            e1.Should().BeNull();
            e2.Should().BeNull();
            first.Should().NotBe(second);
            using (var z1 = ZipFile.OpenRead(first)) ReadEntry(z1, "diagnostics.txt").Should().Contain("Click: 1");
            using (var z2 = ZipFile.OpenRead(second)) ReadEntry(z2, "diagnostics.txt").Should().Contain("Click: 2");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void TrySave_FolderMissing_CreatesIt()
    {
        var dir = NewDir();
        try
        {
            var folder = Path.Combine(dir, "not", "there");

            DiagnosticsBundle.TrySave(folder, DateTime.UtcNow, Path.Combine(dir, "settings.json"), Path.Combine(dir, "logs"), [], [], null, out var path, out var error)
                .Should().BeTrue();

            error.Should().BeNull();
            File.Exists(path).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void TrySave_FolderIsAFile_ReturnsFalseWithAReasonInsteadOfThrowing()
    {
        var dir = NewDir();
        try
        {
            var notAFolder = Path.Combine(dir, "file");
            File.WriteAllText(notAFolder, "x");

            var ok = DiagnosticsBundle.TrySave(notAFolder, DateTime.UtcNow, Path.Combine(dir, "settings.json"), Path.Combine(dir, "logs"), [], [], null,
                                               out _, out var error);

            ok.Should().BeFalse();
            error.Should().NotBeNullOrWhiteSpace();
            File.ReadAllText(notAFolder).Should().Be("x");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void TrySave_WriteFails_ReturnsFalseAndLeavesNoBundle()
    {
        var dir = NewDir();
        try
        {
            var ok = DiagnosticsBundle.TrySave(dir, DateTime.UtcNow, Path.Combine(dir, "settings.json"), Path.Combine(dir, "logs"), FailingRows(), [], null,
                                               out _, out var error);

            ok.Should().BeFalse();
            error.Should().Be("disk full");
            Directory.GetFileSystemEntries(dir).Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static string NewDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ft8d-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string ReadEntry(ZipArchive zip, string name)
    {
        using var r = new StreamReader(zip.GetEntry(name)!.Open());
        return r.ReadToEnd();
    }

    private static IEnumerable<(string Key, string Value)> FailingRows()
    {
        yield return ("First", "ok");
        throw new IOException("disk full");
    }
}
