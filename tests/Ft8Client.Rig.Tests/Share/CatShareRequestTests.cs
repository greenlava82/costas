// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.Rig.Share;

namespace Ft8Client.Rig.Tests.Share;

/// <summary>Which commands another program may send through the shared CAT port: reads only, never transmit or change.</summary>
public sealed class CatShareRequestTests
{
    [Theory]
    [InlineData("f", "\\get_freq", 1)]
    [InlineData("\\get_freq", "\\get_freq", 1)]
    [InlineData("m", "\\get_mode", 2)]
    [InlineData("t", "\\get_ptt", 1)]
    [InlineData("s", "\\get_split_vfo", 2)]
    [InlineData("v", "\\get_vfo", 1)]
    [InlineData("l STRENGTH", "\\get_level STRENGTH", 1)]
    [InlineData("\\get_level RFPOWER_METER", "\\get_level RFPOWER_METER", 1)]
    [InlineData("u TUNER", "\\get_func TUNER", 1)]
    [InlineData("\\get_vfo_info VFOA", "\\get_vfo_info VFOA", 5)]
    [InlineData("\\get_powerstat", "\\get_powerstat", 1)]
    [InlineData("2 0.5 14074000 USB", "\\power2mW 0.5 14074000 USB", 1)]
    [InlineData("\\dump_state", "\\dump_state", 0)]
    [InlineData("  f  \r", "\\get_freq", 1)]
    public void Parse_Read_ForwardedInLongFormWithItsAnswerLength(string line, string sent, int lines)
    {
        var r = CatShareRequest.Parse(line).Should().ContainSingle().Subject;

        r.Action.Should().Be(CatShareAction.Forward);
        r.Line.Should().Be(sent);
        r.Lines.Should().Be(lines);
        r.Extended.Should().BeFalse();
    }

    [Theory]
    [InlineData("T 1")]
    [InlineData("T1")]
    [InlineData("\\set_ptt 1")]
    [InlineData("+T 1")]
    [InlineData(";\\set_ptt 1")]
    [InlineData("|T 1")]
    [InlineData("F 14074000")]
    [InlineData("\\set_freq 7074000")]
    [InlineData("M USB 3000")]
    [InlineData("V VFOB")]
    [InlineData("S 1 VFOB")]
    [InlineData("L RFPOWER 1.0")]
    [InlineData("U TUNER 1")]
    [InlineData("\\set_vfo_opt 1")]
    [InlineData("\\set_powerstat 0")]
    [InlineData("\\set_trn ON")]
    [InlineData("\\set_conf itu_region 1")]
    [InlineData("\\stop_morse")]
    [InlineData("\\halt")]
    public void Parse_Change_RefusedAsRejectedAndNeverForwarded(string line)
    {
        var all = CatShareRequest.Parse(line);

        all.Should().ContainSingle().Which.Should().Match<CatShareRequest>(r => r.Action == CatShareAction.Refuse && r.Line == CatShareRequest.Rejected);
    }

    [Fact]
    public void Parse_EveryUpperCaseShortCommand_Refused()
    {
        for (var c = 'A'; c <= 'Z'; c++)
        {
            var r = CatShareRequest.Parse(c + " 1").Should().ContainSingle().Subject;
            // Q is rigctld's quit; every other capital sets something on the radio.
            r.Action.Should().Be(c == 'Q' ? CatShareAction.Quit : CatShareAction.Refuse, $"{c} is never passed to rigctld");
        }
    }

    [Theory]
    [InlineData("w FE FE 94 E0 1C 00 01 FD")] // send_cmd: raw CAT bytes could key the radio
    [InlineData("\\send_cmd 0xFE")]
    [InlineData("b CQ")] // send_morse
    [InlineData("\\send_morse CQ")]
    [InlineData("\\send_raw ICOM")]
    [InlineData("\\send_dtmf 123")]
    [InlineData("\\password secret")]
    [InlineData("\\pause 10")]
    [InlineData("y")]
    [InlineData("\\get_unknown_thing")]
    public void Parse_AnythingNotOnTheReadList_NotForwarded(string line)
    {
        var r = CatShareRequest.Parse(line).Should().ContainSingle().Subject;

        r.Action.Should().Be(CatShareAction.Refuse);
        r.Line.Should().BeOneOf(CatShareRequest.Rejected, CatShareRequest.NotAvailable);
    }

    [Fact]
    public void Parse_StrayWordsAfterARead_ParsedAsCommandsAndTheChangeRefused()
    {
        // rigctld would read "V VFOB" as set_vfo: it must not reach it tacked onto a read.
        var all = CatShareRequest.Parse("l STRENGTH V VFOB");

        all.Should().HaveCount(2);
        all[0].Line.Should().Be("\\get_level STRENGTH");
        all[1].Action.Should().Be(CatShareAction.Refuse);
        all[1].Line.Should().Be(CatShareRequest.Rejected);
    }

    [Fact]
    public void Parse_RefusedCommand_RestOfLineDropped()
    {
        var all = CatShareRequest.Parse("T 1 f");

        all.Should().ContainSingle().Which.Action.Should().Be(CatShareAction.Refuse, "nothing after a refused command is read as a command");
    }

    [Theory]
    [InlineData("f m")]
    [InlineData("fm")]
    public void Parse_TwoReadsOnOneLine_BothForwardedInOrder(string line)
    {
        CatShareRequest.Parse(line).Select(r => r.Line).Should().Equal("\\get_freq", "\\get_mode");
    }

    [Theory]
    [InlineData("+f", "+\\get_freq")]
    [InlineData("+\\get_freq", "+\\get_freq")]
    [InlineData("|f", "|\\get_freq")]
    [InlineData(";l STRENGTH", ";\\get_level STRENGTH")]
    [InlineData("+ f", "+\\get_freq")]
    public void Parse_ExtendedPrefix_KeptSoRigctldAnswersInThatFormat(string line, string sent)
    {
        var r = CatShareRequest.Parse(line).Should().ContainSingle().Subject;

        r.Line.Should().Be(sent);
        r.Extended.Should().BeTrue();
    }

    [Fact]
    public void Parse_GetInfoUnderscore_ReadNotPrefix()
    {
        CatShareRequest.Parse("_").Should().ContainSingle().Which.Line.Should().Be("\\get_info");
    }

    [Theory]
    [InlineData("\\chk_vfo", "0")]
    [InlineData("+\\chk_vfo", "ChkVFO: 0")]
    public void Parse_ChkVfo_AnsweredHereAsNoVfoMode(string line, string answer)
    {
        var r = CatShareRequest.Parse(line).Should().ContainSingle().Subject;

        r.Action.Should().Be(CatShareAction.Local);
        r.Line.Should().Be(answer);
    }

    [Theory]
    [InlineData("q")]
    [InlineData("Q")]
    [InlineData("\\quit")]
    [InlineData("f q f")]
    public void Parse_Quit_EndsTheLine(string line)
    {
        CatShareRequest.Parse(line)[^1].Action.Should().Be(CatShareAction.Quit);
        CatShareRequest.Parse(line).Count(r => r.Action == CatShareAction.Quit).Should().Be(1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("+")]
    public void Parse_Blank_NoCommands(string line)
    {
        CatShareRequest.Parse(line).Should().BeEmpty();
    }

    [Theory]
    [InlineData("l")]
    [InlineData("\\get_vfo_info")]
    [InlineData("l STR;T")]
    [InlineData("l STRENGTH\u0000")]
    public void Parse_MissingOrOddArgument_NotAvailable(string line)
    {
        var r = CatShareRequest.Parse(line).Should().ContainSingle().Subject;

        r.Action.Should().Be(CatShareAction.Refuse);
        r.Line.Should().Be(CatShareRequest.NotAvailable);
    }

    [Theory]
    [InlineData("f", false)]
    [InlineData("T", true)]
    [InlineData("get_freq", false)]
    [InlineData("dump_state", false)]
    [InlineData("set_ptt", true)]
    [InlineData("send_cmd", true)]
    [InlineData("halt", true)]
    public void IsChange_Command_TrueForAnythingButReads(string name, bool change)
    {
        CatShareRequest.IsChange(name).Should().Be(change);
    }
}
