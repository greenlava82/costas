// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.App.ViewModels;
using Ft8Client.Data.Database;
using Ft8Client.Rig;
using Ft8Client.Rig.Find;
using Microsoft.Data.Sqlite;

namespace Ft8Client.App.Tests;

/// <summary>Station setup › Find my radio: what the search fills in.</summary>
public sealed class SetupFindRadioTests
{
    private static readonly HamlibModel[] Models =
    [
        new(1049, "Yaesu", "FT-710", "Stable"),
        new(3073, "Icom", "IC-7300", "Stable"),
        new(3085, "Icom", "IC-705", "Stable"),
        new(2037, "Kenwood", "TS-590SG", "Stable"),
    ];

    // A port with a radio behind it answering by a fixed table; everything else is silent.
    private sealed class Link(Func<byte[], byte[]> answer) : ISerialLink
    {
        public Task<byte[]> ExchangeAsync(byte[] send, Func<IReadOnlyList<byte>, bool> done, TimeSpan wait, CancellationToken ct) =>
            Task.FromResult(answer(send));

        public void Dispose() { }
    }

    private static Func<string, int, ISerialLink> Radio(string port, int baud, Func<byte[], byte[]> answer) =>
        (p, b) => p == port && b == baud ? new Link(answer) : new Link(_ => []);

    private static byte[] Text(byte[] send, string ask, string reply) =>
        System.Text.Encoding.ASCII.GetString(send).EndsWith(ask, StringComparison.Ordinal) ? System.Text.Encoding.ASCII.GetBytes(reply) : [];

    [Fact]
    public Task FindRadio_Yaesu_ChoosesMakeModelPortAndSpeed() => WithSetup(["COM1", "COM3"], Radio("COM3", 38400, s => Text(s, "ID;", "ID0800;")), async vm =>
    {
        await vm.FindRadioCommand.ExecuteAsync(null);

        vm.Manufacturer.Should().Be("Yaesu");
        vm.Model!.Number.Should().Be(1049);
        vm.Port.Should().Be("COM3");
        vm.Baud.Should().Be("38400");
        vm.HamlibConfig.Should().BeEmpty();
        vm.RadioChecks.Should().ContainSingle().Which.Text.Should().Be("Found Yaesu FT-710 on COM3 at 38400 baud.");
        vm.Busy.Should().BeFalse();
    });

    [Fact]
    public Task FindRadio_IcomOnChangedAddress_FillsCivAddress() => WithSetup(["COM5"],
        Radio("COM5", 115200, s => s[0] == 0xFE ? [0xFE, 0xFE, 0xE0, 0x70, 0x19, 0x00, 0xA4, 0xFD] : []), async vm =>
    {
        await vm.FindRadioCommand.ExecuteAsync(null);

        vm.Model!.Number.Should().Be(3085);
        vm.HamlibConfig.Should().Be("civaddr=0x70");
    });

    [Fact]
    public Task FindRadio_IcomOnFactoryAddress_ClearsAnOldCivAddress() => WithSetup(["COM5"],
        Radio("COM5", 19200, s => s[0] == 0xFE ? [0xFE, 0xFE, 0xE0, 0x94, 0x19, 0x00, 0x94, 0xFD] : []), async vm =>
    {
        vm.HamlibConfig = "civaddr=0x70";

        await vm.FindRadioCommand.ExecuteAsync(null);

        vm.Model!.Number.Should().Be(3073);
        vm.HamlibConfig.Should().BeEmpty();
    });

    [Fact]
    public Task FindRadio_OtherHamlibSettingsTyped_KeptAsTyped() => WithSetup(["COM5"],
        Radio("COM5", 19200, s => s[0] == 0xFE ? [0xFE, 0xFE, 0xE0, 0x70, 0x19, 0x00, 0x94, 0xFD] : []), async vm =>
    {
        vm.HamlibConfig = "civaddr=0x94,serial_handshake=None";

        await vm.FindRadioCommand.ExecuteAsync(null);

        vm.HamlibConfig.Should().Be("civaddr=0x94,serial_handshake=None", "settings the operator typed are not overwritten");
    });

    [Fact]
    public Task FindRadio_ModelNotInHamlibList_KeepsPortAndAsksForModel() => WithSetup(["COM2"], Radio("COM2", 9600, s => Text(s, "ID;", "ID021;")), async vm =>
    {
        await vm.FindRadioCommand.ExecuteAsync(null);

        vm.Manufacturer.Should().Be("Kenwood");
        vm.Model.Should().BeNull();
        vm.Port.Should().Be("COM2");
        vm.Baud.Should().Be("9600");
        vm.RadioChecks.Select(c => c.Text).Should().Contain(t => t.Contains("Choose the closest model"));
    });

    // Issue #252: the FTX-1 answers ID0840 and is Hamlib model 1051, listed from Hamlib 4.7 (bundled on Windows).
    [Fact]
    public Task FindRadio_FtxOne_ChoosesItsModel() => WithSetup(["COM4"], Radio("COM4", 38400, s => Text(s, "ID;", "ID0840;")), async vm =>
    {
        await vm.FindRadioCommand.ExecuteAsync(null);

        vm.Manufacturer.Should().Be("Yaesu");
        vm.Model!.Number.Should().Be(1051);
        vm.Port.Should().Be("COM4");
        vm.Baud.Should().Be("38400");
        vm.RadioChecks.Should().ContainSingle().Which.Text.Should().Be("Found Yaesu FTX-1 on COM4 at 38400 baud.");
    }, [.. Models, new(1051, "Yaesu", "FTX-1", "Beta")]);

    // An older Hamlib (a Linux distribution's 4.5 or 4.6) has no FTX-1: no other model drives it, so Setup names the
    // Hamlib it needs instead of offering the closest model.
    [Fact]
    public Task FindRadio_FtxOneWithOldHamlib_SaysItNeedsHamlib47() => WithSetup(["COM4"], Radio("COM4", 38400, s => Text(s, "ID;", "ID0840;")), async vm =>
    {
        await vm.FindRadioCommand.ExecuteAsync(null);

        vm.Manufacturer.Should().Be("Yaesu");
        vm.Model.Should().BeNull("no other model is picked in its place");
        vm.Port.Should().Be("COM4");
        var texts = vm.RadioChecks.Select(c => c.Text).ToList();
        texts.Should().Contain("Found Yaesu FTX-1 on COM4 at 38400 baud.");
        texts.Should().Contain(t => t.Contains("Hamlib 4.7 or newer", StringComparison.Ordinal)).And.NotContain(t => t.Contains("closest model", StringComparison.Ordinal));
    });

    [Fact]
    public Task FindRadio_NothingAnswers_SaysSoAndChangesNothing() => WithSetup(["COM1"], (_, _) => new Link(_ => []), async vm =>
    {
        await vm.FindRadioCommand.ExecuteAsync(null);

        vm.Model.Should().BeNull();
        vm.Port.Should().BeEmpty();
        vm.RadioChecks.Should().ContainSingle().Which.Text.Should().StartWith("No radio said which model it is.");
    });

    [Fact]
    public Task FindRadio_PortInUse_NamesIt() => WithSetup(["COM7"], (_, _) => throw new UnauthorizedAccessException("denied"), async vm =>
    {
        await vm.FindRadioCommand.ExecuteAsync(null);

        vm.RadioChecks.Select(c => c.Text).Should().Contain(t => t.StartsWith("COM7 could not be opened", StringComparison.Ordinal));
    });

    [Fact]
    public Task FindRadio_NoPorts_SaysCheckTheCable() => WithSetup([], (_, _) => new Link(_ => []), async vm =>
    {
        await vm.FindRadioCommand.ExecuteAsync(null);

        vm.RadioChecks.Should().ContainSingle().Which.Text.Should().StartWith("No serial ports were found.");
    });

    private static async Task WithSetup(IReadOnlyList<string> ports, Func<string, int, ISerialLink> open, Func<SetupViewModel, Task> test,
        IReadOnlyList<HamlibModel>? models = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "costas-findradio-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        SqliteDatabase? database = null;
        try
        {
            await using var host = await AppHost.StartAsync(TestHost.Args(dir));
            database = host.Database;
            var vm = new SetupViewModel(host);
            vm.UseModelsForTests(models ?? Models);
            vm.ListSerialPorts = () => ports;
            vm.OpenSerial = open;
            vm.FindWait = TimeSpan.FromMilliseconds(10);
            vm.TestAfterFind = false;
            vm.Port = string.Empty;
            vm.HamlibConfig = string.Empty;
            await test(vm);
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
