// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.IO.Compression;

namespace Ft8Client.App.Services;

/// <summary>The support bundle: settings, the latest logs and the diagnostics values, with every secret value removed.</summary>
public static class DiagnosticsBundle
{
    /// <summary>
    /// Saves a new bundle in <paramref name="folder"/>, named by the UTC time. Never throws for a file problem: on failure
    /// <paramref name="error"/> says why and no file is left behind. A second save in the same second gets its own name.
    /// </summary>
    public static bool TrySave(string folder, DateTime utcNow, string settingsFile, string logsFolder, IEnumerable<(string Key, string Value)> rows,
                               IReadOnlyList<string> secrets, string? catLog, out string path, out string? error)
    {
        path = string.Empty;
        try
        {
            Directory.CreateDirectory(folder);
            path = NewPath(folder, utcNow);
            Write(path, settingsFile, logsFolder, rows, secrets, catLog);
            error = null;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException
                                       or System.Security.SecurityException)
        {
            error = e.Message;
            return false;
        }
    }

    /// <summary><c>diagnostics-yyyyMMdd-HHmmss.zip</c> in <paramref name="folder"/>, with <c>-2</c>, <c>-3</c>… added when that name is taken.</summary>
    public static string NewPath(string folder, DateTime utcNow)
    {
        var stem = $"diagnostics-{utcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture)}";
        var path = Path.Combine(folder, stem + ".zip");
        for (var n = 2; File.Exists(path) || Directory.Exists(path); n++) path = Path.Combine(folder, $"{stem}-{n}.zip");
        return path;
    }

    /// <summary>
    /// Writes the zip, replacing any file already at <paramref name="path"/>. It is built in a temporary file beside it and
    /// moved into place, so a failure part-way leaves no half-written bundle. <paramref name="catLog"/>, when given, goes in as <c>cat-log.txt</c>.
    /// </summary>
    public static void Write(string path, string settingsFile, string logsFolder, IEnumerable<(string Key, string Value)> rows, IReadOnlyList<string> secrets,
                             string? catLog = null)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
                WriteEntries(zip, settingsFile, logsFolder, rows, secrets, catLog);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* best effort: the move already failed or succeeded */ }
        }
    }

    private static void WriteEntries(ZipArchive zip, string settingsFile, string logsFolder, IEnumerable<(string Key, string Value)> rows, IReadOnlyList<string> secrets,
                                     string? catLog)
    {
        AddScrubbed(zip, settingsFile, "settings.json", secrets);
        if (Directory.Exists(logsFolder))
        {
            foreach (var f in Directory.EnumerateFiles(logsFolder).OrderByDescending(File.GetLastWriteTimeUtc).Take(3))
                AddScrubbed(zip, f, "logs/" + Path.GetFileName(f), secrets);
        }
        if (catLog is not null)
        {
            using var cw = new StreamWriter(zip.CreateEntry("cat-log.txt").Open());
            cw.Write(Scrub(catLog, secrets));
        }
        var e = zip.CreateEntry("diagnostics.txt");
        using var w = new StreamWriter(e.Open());
        foreach (var (k, v) in rows) w.WriteLine($"{k}: {Scrub(v, secrets)}");
    }

    /// <summary>Removes any secret value from text.</summary>
    public static string Scrub(string text, IEnumerable<string> secrets)
    {
        foreach (var s in secrets.Where(s => s.Length >= 4)) text = text.Replace(s, "[removed]", StringComparison.Ordinal);
        return text;
    }

    private static void AddScrubbed(ZipArchive zip, string file, string name, IReadOnlyList<string> secrets)
    {
        if (!File.Exists(file)) return;
        string text;
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var r = new StreamReader(fs)) text = r.ReadToEnd();
        var e = zip.CreateEntry(name);
        using var w = new StreamWriter(e.Open());
        w.Write(Scrub(text, secrets));
    }
}
