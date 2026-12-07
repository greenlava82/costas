// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Text;
using Ft8Client.Rig.Find;

namespace Ft8Client.Rig.Tests.Find;

/// <summary>Find my radio: telling radios apart from their own answers, and asking nothing but questions.</summary>
public sealed class RadioFinderTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(10);

    private static Task<RadioIdentity?> Ask(Func<byte[], byte[]> radio, List<byte[]>? sent = null) =>
        RadioFinder.AskAsync(new FakeRadioLink(radio, sent ?? []), Wait, TestContext.Current.CancellationToken);

    private static byte[] IcomReply(byte from, byte id, bool echo = true)
    {
        var bytes = new List<byte>();
        if (echo) bytes.AddRange(RadioFinder.IcomQuestion());
        bytes.AddRange([0xFE, 0xFE, 0xE0, from, 0x19, 0x00, id, 0xFD]);
        return [.. bytes];
    }

    private static Func<byte[], byte[]> Icom(byte from, byte id, bool echo = true) =>
        send => send[0] == 0xFE ? IcomReply(from, id, echo) : [];

    [Theory]
    [InlineData("ID0800;", "FT-710", 1049)]
    [InlineData("ID0840;", "FTX-1", 1051)]
    [InlineData("ID0670;", "FT-991A", 1035)]
    [InlineData("ID0761;", "FTDX10", 1042)]
    [InlineData("ID0681;", "FTDX101D", 1040)]
    [InlineData("ID0135;", "FT-891", 1036)]
    [InlineData("ID0650;", "FT-891", 1036)]
    public async Task AskAsync_YaesuId_ModelAndHamlibNumber(string reply, string name, int model)
    {
        var r = await Ask(FakeRadioLink.Text(("ID;", reply)));

        r.Should().NotBeNull();
        r!.Make.Should().Be("Yaesu");
        r.Name.Should().Be(name);
        r.HamlibModel.Should().Be(model);
        r.CivAddress.Should().BeNull();
        r.HamlibConfig.Should().BeEmpty();
    }

    [Theory]
    [InlineData("ID021;", "TS-590S", 2031)]
    [InlineData("ID023;", "TS-590SG", 2037)]
    [InlineData("ID019;", "TS-2000", 2014)]
    [InlineData("ID024;", "TS-890S", 2041)]
    public async Task AskAsync_KenwoodId_ModelAndHamlibNumber(string reply, string name, int model)
    {
        var r = await Ask(FakeRadioLink.Text(("ID;", reply)));

        r!.Make.Should().Be("Kenwood");
        r.Name.Should().Be(name);
        r.HamlibModel.Should().Be(model);
    }

    [Fact]
    public async Task AskAsync_AnswerAfterAnErrorForTheLoneSemicolon_StillRead()
    {
        var r = await Ask(FakeRadioLink.Text(("ID;", "?;ID0800;")));

        r!.Name.Should().Be("FT-710");
    }

    [Theory]
    [InlineData("OM AP-S----4---;", "K4", 2047)]
    [InlineData("OM APXSHLFT--02;", "KX3", 2045)]
    [InlineData("OM APXSHLFT--01;", "KX2", 2044)]
    [InlineData("OM APXSHLFTR--;", "K3S", 2043)]
    [InlineData("OM APX-HLFT---;", "K3", 2029)]
    public async Task AskAsync_Elecraft_ToldApartByOptions(string om, string name, int model)
    {
        var r = await Ask(FakeRadioLink.Text(("ID;", "ID017;"), ("OM;", om)));

        r!.Make.Should().Be("Elecraft");
        r.Name.Should().Be(name);
        r.HamlibModel.Should().Be(model);
    }

    [Fact]
    public async Task AskAsync_Id17WithoutOptionsButK2Answer_ElecraftK2()
    {
        var r = await Ask(FakeRadioLink.Text(("ID;", "ID017;"), ("K2;", "K20;")));

        r!.Name.Should().Be("K2");
        r.HamlibModel.Should().Be(RadioIds.K2Model);
    }

    [Fact]
    public async Task AskAsync_Id17AnsweringNeither_KenwoodTs570D()
    {
        var r = await Ask(FakeRadioLink.Text(("ID;", "ID017;")));

        r!.Make.Should().Be("Kenwood");
        r.Name.Should().Be("TS-570D");
    }

    [Theory]
    [InlineData("ID9999;", "Yaesu")]
    [InlineData("ID099;", "Kenwood")]
    public async Task AskAsync_UnknownId_NamesTheRadioWithoutAModel(string reply, string make)
    {
        var r = await Ask(FakeRadioLink.Text(("ID;", reply)));

        r!.Make.Should().Be(make);
        r.HamlibModel.Should().BeNull();
        r.Name.Should().Contain(reply[2..^1]);
    }

    [Fact]
    public async Task AskAsync_IcomOnFactoryAddress_ModelAndNoHamlibSetting()
    {
        var r = await Ask(Icom(0x94, 0x94));

        r!.Make.Should().Be("Icom");
        r.Name.Should().Be("IC-7300");
        r.HamlibModel.Should().Be(3073);
        r.CivAddress.Should().Be(0x94);
        r.HamlibConfig.Should().BeEmpty();
    }

    [Fact]
    public async Task AskAsync_IcomOnChangedAddress_CivAddressSetting()
    {
        var r = await Ask(Icom(0x88, 0xA4, echo: false));

        r!.Name.Should().Be("IC-705");
        r.CivAddress.Should().Be(0x88);
        r.HamlibConfig.Should().Be("civaddr=0x88");
        r.Label.Should().Contain("CI-V address 88h");
    }

    [Fact]
    public async Task AskAsync_IcomRefusingTheQuestion_KnownByItsAddress()
    {
        var r = await Ask(send => send[0] == 0xFE ? [0xFE, 0xFE, 0xE0, 0x76, 0xFA, 0xFD] : []);

        r!.Name.Should().Be("IC-7200");
        r.CivAddress.Should().Be(0x76);
    }

    [Fact]
    public async Task AskAsync_UnknownIcomId_NamesTheIdWithoutAModel()
    {
        var r = await Ask(Icom(0x42, 0x42));

        r!.Make.Should().Be("Icom");
        r.HamlibModel.Should().BeNull();
        r.Name.Should().Contain("42h");
    }

    [Fact]
    public async Task AskAsync_NothingAnswers_Null()
    {
        (await Ask(_ => [])).Should().BeNull();
    }

    [Fact]
    public async Task AskAsync_OnlyEcho_Null()
    {
        (await Ask(send => send)).Should().BeNull("a CI-V bus echoing the question back is not a radio");
    }

    [Fact]
    public void IcomQuestion_OnlyReadTransceiverIdFrames()
    {
        var q = RadioFinder.IcomQuestion();

        q.Length.Should().Be(7 * RadioIds.IcomAddresses.Count);
        for (var i = 0; i < q.Length; i += 7)
        {
            q.Skip(i).Take(7).Should().Equal(new byte[] { 0xFE, 0xFE, (byte)RadioIds.IcomAddresses[i / 7], 0xE0, 0x19, 0x00, 0xFD });
        }
        RadioIds.IcomAddresses[0].Should().Be(0x00, "the broadcast address goes first");
        RadioIds.IcomAddresses.Should().Contain(0x94);
    }

    [Fact]
    public void ReadIcomAnswer_IncompleteFrame_Null()
    {
        RadioFinder.ReadIcomAnswer([0xFE, 0xFE, 0xE0, 0x94, 0x19, 0x00]).Should().BeNull();
    }

    [Fact]
    public void ReadIcomAnswer_ExtraPreambleAndNoise_Read()
    {
        RadioFinder.ReadIcomAnswer([0x00, 0xFE, 0xFE, 0xFE, 0xE0, 0x94, 0x19, 0x00, 0x94, 0xFD]).Should().Be((0x94, 0x94));
    }

    [Fact]
    public async Task FindAsync_RadioOnSecondPortAtLastSpeed_FoundThereAndEveryLinkClosed()
    {
        var links = new List<FakeRadioLink>();
        var sent = new List<byte[]>();
        var tried = new List<(string, int)>();
        var r = await RadioFinder.FindAsync(["COM1", "COM3"], [38400, 4800], (port, baud) =>
        {
            var link = new FakeRadioLink(port == "COM3" && baud == 4800 ? FakeRadioLink.Text(("ID;", "ID0570;")) : _ => [], sent);
            links.Add(link);
            return link;
        }, new SyncProgress(tried), null, TestContext.Current.CancellationToken, Wait);

        r!.Name.Should().Be("FT-991");
        r.Port.Should().Be("COM3");
        r.Baud.Should().Be(4800);
        r.Label.Should().Be("Yaesu FT-991 on COM3 at 4800 baud");
        tried.Should().Equal(("COM1", 38400), ("COM1", 4800), ("COM3", 38400), ("COM3", 4800));
        links.Should().OnlyContain(l => l.Disposed);
    }

    [Fact]
    public async Task FindAsync_PortInUse_SkippedOnceAndSearchGoesOn()
    {
        var skipped = new List<(string Port, string Why)>();
        var opens = 0;
        var r = await RadioFinder.FindAsync(["COM1", "COM2"], [38400, 19200], (port, _) =>
        {
            opens++;
            if (port == "COM1") throw new UnauthorizedAccessException("Access to the path 'COM1' is denied.");
            return new FakeRadioLink(Icom(0x94, 0x94), []);
        }, null, skipped, TestContext.Current.CancellationToken, Wait);

        r!.Name.Should().Be("IC-7300");
        skipped.Should().ContainSingle().Which.Port.Should().Be("COM1");
        opens.Should().Be(2, "a port that will not open is not tried at its other speeds");
    }

    [Fact]
    public async Task FindAsync_PortFailsMidQuestion_SkippedAndSearchGoesOn()
    {
        var skipped = new List<(string Port, string Why)>();
        var r = await RadioFinder.FindAsync(["COM1", "COM2"], [38400], (port, _) =>
            new FakeRadioLink(port == "COM1" ? _ => throw new IOException("The device was unplugged.") : FakeRadioLink.Text(("ID;", "ID021;")), []),
            null, skipped, TestContext.Current.CancellationToken, Wait);

        r!.Name.Should().Be("TS-590S");
        skipped.Should().ContainSingle().Which.Why.Should().Contain("unplugged");
    }

    [Fact]
    public async Task FindAsync_NoRadio_NullAfterEveryPortAndSpeed()
    {
        var opens = 0;
        var r = await RadioFinder.FindAsync(["COM1", "COM2"], RadioFinder.Bauds, (_, _) =>
        {
            opens++;
            return new FakeRadioLink(_ => [], []);
        }, null, null, TestContext.Current.CancellationToken, Wait);

        r.Should().BeNull();
        opens.Should().Be(2 * RadioFinder.Bauds.Count);
    }

    [Fact]
    public async Task FindAsync_Cancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => RadioFinder.FindAsync(["COM1"], [38400], (_, _) => new FakeRadioLink(_ => [], []), null, null, cts.Token, Wait);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task FindAsync_FullSearch_SendsOnlyQuestions()
    {
        // Every kind of radio, and none: whatever happens, only ID, OM, K2 and the CI-V read-ID frames go out. None of
        // them tunes, switches or keys a radio (rule 1).
        var sent = new List<byte[]>();
        Func<byte[], byte[]>[] radios =
        [
            _ => [], FakeRadioLink.Text(("ID;", "ID017;")), FakeRadioLink.Text(("ID;", "ID0800;")), Icom(0x94, 0x94),
        ];
        foreach (var radio in radios)
            await RadioFinder.FindAsync(["COM1"], RadioFinder.Bauds, (_, _) => new FakeRadioLink(radio, sent), null, null, TestContext.Current.CancellationToken, Wait);

        var question = Convert.ToHexString(RadioFinder.IcomQuestion());
        string[] allowed = [Convert.ToHexString(Encoding.ASCII.GetBytes(";ID;")), Convert.ToHexString(Encoding.ASCII.GetBytes("OM;")),
            Convert.ToHexString(Encoding.ASCII.GetBytes("K2;")), question];
        sent.Select(Convert.ToHexString).Should().OnlyContain(s => allowed.Contains(s));
        sent.Select(Convert.ToHexString).Should().Contain([allowed[0], allowed[1], allowed[2], question], "every kind of question was asked");
    }

    [Fact]
    public async Task FindAsync_RealPortThatIsNotThere_SkippedWithReason()
    {
        var missing = OperatingSystem.IsWindows() ? "COM250" : "/dev/ttyCostasNotThere";
        var skipped = new List<(string Port, string Why)>();

        var r = await RadioFinder.FindAsync([missing], [38400], (port, baud) => new SerialLink(port, baud), null, skipped,
            TestContext.Current.CancellationToken, Wait);

        r.Should().BeNull();
        skipped.Should().ContainSingle().Which.Port.Should().Be(missing);
    }

    [Fact]
    public void Label_Kenwood_NoCivPart()
    {
        new RadioIdentity("Kenwood", "TS-590SG", 2037, "COM4", 115200).Label.Should().Be("Kenwood TS-590SG on COM4 at 115200 baud");
    }

    // Progress<T> reports on the thread pool; this one records in order, at once.
    private sealed class SyncProgress(List<(string, int)> into) : IProgress<(string Port, int Baud)>
    {
        public void Report((string Port, int Baud) value) => into.Add(value);
    }
}
