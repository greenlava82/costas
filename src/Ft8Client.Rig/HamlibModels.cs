// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Diagnostics;
using System.Text.RegularExpressions;
using Ft8Client.Rig.Find;

namespace Ft8Client.Rig;

/// <summary>The Hamlib model list from <c>rigctl -l</c>, for the searchable radio list.</summary>
public static partial class HamlibModels
{
    // The version column is a date (20230328.3); a long model name can run into it with a single space between.
    [GeneratedRegex(@"^\s*(\d+)\s+(.+?)\s{2,}(.+?)\s+(\d{8}\.\S+)\s+(\S+)\s+(\S+)\s*$")]
    private static partial Regex Line();

    /// <summary>Parses <c>rigctl -l</c> output.</summary>
    public static IReadOnlyList<HamlibModel> Parse(string output)
    {
        var list = new List<HamlibModel>();
        foreach (var line in output.Split('\n'))
        {
            var m = Line().Match(line);
            if (!m.Success) continue;
            list.Add(new HamlibModel(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), m.Groups[2].Value.Trim(), m.Groups[3].Value.Trim(), m.Groups[5].Value));
        }
        return list;
    }

    /// <summary>
    /// Hamlib's built-in test radios (Dummy, Dummy No VFO): nothing is keyed, so the app never sends transmit audio to
    /// the sound card while one is selected.
    /// </summary>
    public static bool IsTestModel(int? number) => number is 1 or 6;

    /// <summary>
    /// The models to offer in a radio list, sorted by manufacturer then model, with DXLab Commander added; test radios
    /// only in developer mode.
    /// </summary>
    public static IReadOnlyList<HamlibModel> ForPicker(IEnumerable<HamlibModel> models, bool includeTestModels) =>
        models.Where(m => includeTestModels || !IsTestModel(m.Number))
            .Where(m => !HamlibModel.IsDxLabCommander(m.Number))
            .Append(HamlibModel.DxLabCommander)
            .OrderBy(m => m.Manufacturer, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Model, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Runs <c>rigctl -l</c> from a Hamlib folder.</summary>
    public static async Task<IReadOnlyList<HamlibModel>> LoadAsync(string rigctlPath, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(rigctlPath, "-l") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi) ?? throw new RigException("rigctl did not start.");
        var output = await p.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        return Parse(output);
    }

    /// <summary>
    /// The bundled folder of the newer Hamlib (third_party/hamlib47), shipped beside the main one for the radios only it
    /// knows. Hamlib 4.7.1 and later slow every FT-710 mode read to 2.5 s when the radio's filter width is at Default
    /// (they ask for a roofing filter the FT-710 does not have and retry the refusal), so every other radio stays on the
    /// main Hamlib.
    /// </summary>
    public const string NewerFolder = "hamlib47";

    /// <summary>True for a model that runs on the newer bundled Hamlib: the Yaesu FTX-1, first listed in Hamlib 4.7.</summary>
    public static bool NeedsNewerHamlib(int model) => model == RadioIds.FtxOneModel;

    /// <summary>Finds rigctld or rigctl: configured folder (or its bin folder), bundled third_party/hamlib/bin, then PATH.</summary>
    public static string? Find(string exe, string? configuredDir) => Find(exe, configuredDir, null, AppContext.BaseDirectory);

    /// <summary>
    /// Finds rigctld or rigctl for <paramref name="model"/>: a Hamlib folder the operator chose is used for every model;
    /// otherwise a model only the newer Hamlib knows (<see cref="NeedsNewerHamlib"/>) uses the bundled
    /// third_party/hamlib47/bin when it is there, and everything else is found as <see cref="Find(string, string?)"/>.
    /// </summary>
    public static string? Find(string exe, string? configuredDir, int? model) => Find(exe, configuredDir, model, AppContext.BaseDirectory);

    internal static string? Find(string exe, string? configuredDir, int? model, string baseDirectory)
    {
        var name = OperatingSystem.IsWindows() ? exe + ".exe" : exe;
        if (string.IsNullOrWhiteSpace(configuredDir) && model is { } m && NeedsNewerHamlib(m) && Bundled(name, NewerFolder, baseDirectory) is { } newer)
            return newer;
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(configuredDir))
        {
            // The Hamlib download unpacks to a folder with the programs in bin; accept either folder.
            candidates.Add(Path.Combine(configuredDir, name));
            candidates.Add(Path.Combine(configuredDir, "bin", name));
        }
        candidates.AddRange(BundledCandidates(name, "hamlib", baseDirectory));
        foreach (var p in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(p, name));
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// rigctl of the newer bundled Hamlib, when Costas has one and the operator has not chosen a Hamlib folder; its
    /// radio list adds the models only it knows (see <see cref="WithNewerModels"/>).
    /// </summary>
    public static string? FindNewerRigctl(string? configuredDir) =>
        string.IsNullOrWhiteSpace(configuredDir) ? Bundled(OperatingSystem.IsWindows() ? "rigctl.exe" : "rigctl", NewerFolder, AppContext.BaseDirectory) : null;

    /// <summary>
    /// The main Hamlib's radio list with the models from the newer Hamlib's list that only it should drive
    /// (<see cref="NeedsNewerHamlib"/>) and the main list does not have.
    /// </summary>
    public static IReadOnlyList<HamlibModel> WithNewerModels(IReadOnlyList<HamlibModel> main, IEnumerable<HamlibModel> newer) =>
        [.. main, .. newer.Where(n => NeedsNewerHamlib(n.Number) && main.All(m => m.Number != n.Number))];

    private static string? Bundled(string name, string folder, string baseDirectory) => BundledCandidates(name, folder, baseDirectory).FirstOrDefault(File.Exists);

    // third_party/<folder>/bin beside the app or in a folder above it (a development build runs from bin/Debug/...).
    private static IEnumerable<string> BundledCandidates(string name, string folder, string baseDirectory)
    {
        var dir = new DirectoryInfo(baseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent) yield return Path.Combine(dir.FullName, "third_party", folder, "bin", name);
    }
}
