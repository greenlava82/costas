// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using FluentAssertions;
using Ft8Client.Rig;
using Ft8Client.Rig.Find;

namespace Ft8Client.Rig.Tests;

/// <summary>
/// Which Hamlib runs which radio (issue #252): the FTX-1 on the newer bundled Hamlib (third_party/hamlib47), every
/// other radio on the main one, and a Hamlib folder the operator chose for all of them.
/// </summary>
public sealed class HamlibModelsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "costas-hamlib-" + Guid.NewGuid().ToString("N"));
    private static readonly string Exe = OperatingSystem.IsWindows() ? "rigctld.exe" : "rigctld";

    public HamlibModelsTests() => Directory.CreateDirectory(App);

    private string App => Path.Combine(_root, "app");

    // An empty file standing in for a program: Find only looks for it.
    private string Put(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts, Exe]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, []);
        return path;
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    [Fact]
    public void Find_FtxOneWithNewerHamlibBundled_UsesTheNewerOne()
    {
        Put("app", "third_party", "hamlib", "bin");
        var newer = Put("app", "third_party", HamlibModels.NewerFolder, "bin");

        HamlibModels.Find("rigctld", null, RadioIds.FtxOneModel, App).Should().Be(newer);
    }

    [Theory]
    [InlineData(1049)] // FT-710: Hamlib 4.7.1 and later slow its mode reads to 2.5 s
    [InlineData(3073)]
    [InlineData(null)]
    public void Find_AnyOtherModel_UsesTheMainHamlib(int? model)
    {
        var main = Put("app", "third_party", "hamlib", "bin");
        Put("app", "third_party", HamlibModels.NewerFolder, "bin");

        HamlibModels.Find("rigctld", null, model, App).Should().Be(main);
    }

    [Fact]
    public void Find_FtxOneWithoutNewerHamlib_UsesTheMainOne()
    {
        // Linux builds, and a Windows copy from before the newer Hamlib was bundled: the main Hamlib (or the PATH) is
        // all there is, and Setup says when it is too old for the FTX-1.
        var main = Put("app", "third_party", "hamlib", "bin");

        HamlibModels.Find("rigctld", null, RadioIds.FtxOneModel, App).Should().Be(main);
    }

    [Fact]
    public void Find_HamlibFolderChosen_UsedForTheFtxOneToo()
    {
        Put("app", "third_party", "hamlib", "bin");
        Put("app", "third_party", HamlibModels.NewerFolder, "bin");
        var chosen = Put("mine", "bin");

        HamlibModels.Find("rigctld", Path.Combine(_root, "mine"), RadioIds.FtxOneModel, App).Should().Be(chosen);
        HamlibModels.Find("rigctld", Path.Combine(_root, "mine"), 1049, App).Should().Be(chosen);
    }

    [Fact]
    public void Find_DevelopmentBuild_FindsBundledFoldersAboveTheApp()
    {
        // A development build runs from bin/Release/net10.0 under the repository, where third_party sits.
        var newer = Put("third_party", HamlibModels.NewerFolder, "bin");
        Directory.CreateDirectory(Path.Combine(App, "bin", "Release"));

        HamlibModels.Find("rigctld", null, RadioIds.FtxOneModel, Path.Combine(App, "bin", "Release")).Should().Be(newer);
    }

    [Fact]
    public void WithNewerModels_AddsOnlyTheFtxOne()
    {
        IReadOnlyList<HamlibModel> main = [new(1049, "Yaesu", "FT-710", "Stable"), new(3073, "Icom", "IC-7300", "Stable")];
        HamlibModel[] newer = [new(1049, "Yaesu", "FT-710", "Stable"), new(1051, "Yaesu", "FTX-1", "Beta"), new(3092, "Icom", "IC-7760", "Stable"),
            new(9999, "Hamlib", "Something new", "Alpha")];

        HamlibModels.WithNewerModels(main, newer).Select(m => m.Number).Should().Equal(1049, 3073, 1051);
    }

    [Fact]
    public void WithNewerModels_MainAlreadyListsFtxOne_NotTwice()
    {
        // An operator's own Hamlib 4.7 as the main one: nothing is added.
        IReadOnlyList<HamlibModel> main = [new(1051, "Yaesu", "FTX-1", "Beta")];

        HamlibModels.WithNewerModels(main, [new(1051, "Yaesu", "FTX-1", "Beta")]).Should().ContainSingle();
    }

    [Fact]
    public void WithNewerModels_NewerListEmpty_MainUnchanged()
    {
        IReadOnlyList<HamlibModel> main = [new(1049, "Yaesu", "FT-710", "Stable")];

        HamlibModels.WithNewerModels(main, []).Should().Equal(main);
    }
}
