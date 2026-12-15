// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ft8Client.App.Engine;
using Ft8Client.Core;
using Ft8Client.Core.Bands;
using Ft8Client.Core.Contacts;
using Ft8Client.Core.Geo;
using Ft8Client.Core.Logbook;
using Ft8Client.Core.Messages;
using Ft8Client.Core.Ranking;

namespace Ft8Client.App.ViewModels;

/// <summary>Commands the Operate view sends to the session.</summary>
public interface IOperateCommands
{
    /// <summary>Call a station.</summary>
    void Call(string call);

    /// <summary>Marks or unmarks a Watching station to be called once its current contact is over.</summary>
    void CallWhenFree(string call, bool on)
    {
    }

    /// <summary>Turns Auto-call (calling down Next in line, one station after another) on or off.</summary>
    void SetAutoCall(bool on)
    {
    }

    /// <summary>Answer a waiting caller now.</summary>
    void Answer(string call);

    /// <summary>Answer a waiting caller after this contact.</summary>
    void AnswerAfter(string call);

    /// <summary>Take a caller off Calling you without answering it.</summary>
    void DismissCaller(string call);

    /// <summary>Resend the current step.</summary>
    void Resend();

    /// <summary>Log now.</summary>
    void LogNow();

    /// <summary>Hound: start the 2-minute limit on calling the Fox again, before it runs out.</summary>
    void RestartHoundCall();

    /// <summary>Call CQ, or stop calling CQ.</summary>
    void ToggleCq();

    /// <summary>Sets the CQ modifier for my CQs (empty for a plain CQ) and saves it as the setting.</summary>
    void SetCqModifier(string modifier);

    /// <summary>
    /// Runs a contest (its CQ and exchange), asking for my exchange first when none is saved for it;
    /// <see cref="Core.Contests.ContestId.None"/> ends the contest.
    /// </summary>
    void SetContest(Core.Contests.ContestId contest);

    /// <summary>Opens the exchange dialog for the contest being run.</summary>
    void ChangeContestExchange();

    /// <summary>Saves the contest log as a Cabrillo file.</summary>
    void ExportCabrillo();

    /// <summary>Abandon the contact.</summary>
    void Abandon();

    /// <summary>Jump to a step.</summary>
    void JumpTo(int step);

    /// <summary>Look up a station (QRZ) for the details flyout.</summary>
    void Lookup(string call);

    /// <summary>Open the reach view.</summary>
    void OpenReach();

    /// <summary>Open the log.</summary>
    void OpenLog();

    /// <summary>Open the ranking settings.</summary>
    void OpenRankingSettings();

    /// <summary>Retry a failed upload.</summary>
    void RetryUpload(long qsoId);

    /// <summary>PSK and RTTY: sends the macro on function key <paramref name="key"/>.</summary>
    void SendMacro(int key)
    {
    }

    /// <summary>
    /// PSK and RTTY: Enter, with what is typed while receiving. <paramref name="onAir"/> is whether the screen showed an
    /// over on the air. Returns null, or why nothing was sent (the typed line is then kept).
    /// </summary>
    string? KeyboardEnter(string typed, bool onAir) => null;

    /// <summary>PSK and RTTY: a key typed while an over is on the air. False when it cannot be sent.</summary>
    bool KeyboardType(char c) => false;

    /// <summary>PSK and RTTY: read the signal at an audio offset in the conversation box, as a waterfall click does.</summary>
    void KeyboardListen(int hz)
    {
    }

    /// <summary>PSK and RTTY: Backspace while an over is on the air.</summary>
    void KeyboardBackspace()
    {
    }

    /// <summary>PSK and RTTY: uses a word from the conversation as part of the exchange.</summary>
    void Capture(Core.Keyboard.ExchangeField field, string word)
    {
    }

    /// <summary>Adds an entry to the Hunt list (station details). Nothing is called or sent.</summary>
    void Hunt(Core.Hunting.HuntTarget target)
    {
    }

    /// <summary>Puts a call on the block list (station details). Nothing is called or sent.</summary>
    void Block(Core.Blocking.BlockedCall entry)
    {
    }
}
