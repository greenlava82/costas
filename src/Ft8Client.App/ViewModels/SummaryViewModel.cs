// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Globalization;
using Ft8Client.Core;
using Ft8Client.Core.Bands;
using Ft8Client.Core.Neighbours;
using Ft8Client.Core.Ranking;
using Ft8Client.Core.Stations;
using Ft8Client.App.Localization;

namespace Ft8Client.App.ViewModels;

/// <summary>The idle top slot: band right now, heard from, my log on this band.</summary>
public sealed class SummaryViewModel
{
    private static readonly IReadOnlyDictionary<string, string> ContinentNames = new Dictionary<string, string>
    {
        ["NA"] = Loc.N("N. Am."), ["EU"] = Loc.N("Europe"), ["AS"] = Loc.N("Asia"), ["OC"] = Loc.N("Oceania"), ["SA"] = Loc.N("S. Am."), ["AF"] = Loc.N("Africa"),
    };

    /// <summary>
    /// Builds the panel. PSK and RTTY have no slots: pass <paramref name="keyboardActivity"/> (stations read per three
    /// minutes) and the caption counts those instead of decodes per slot.
    /// </summary>
    /// <param name="s">The band summary.</param>
    /// <param name="logEmpty">True when the log is empty.</param>
    /// <param name="keyboardActivity">For PSK and RTTY: stations read per three minutes.</param>
    public SummaryViewModel(BandSummary s, bool logEmpty, IReadOnlyList<SlotActivity>? keyboardActivity = null)
    {
        var band = BandPlan.Display(s.Band);
        Title = Loc.F("{0} right now", band);
        LogTitle = Loc.F("Your log on {0}", band);
        StationsHeard = s.StationsHeard.ToString(CultureInfo.InvariantCulture);
        Countries = s.Countries.ToString(CultureInfo.InvariantCulture);
        CallingCq = s.CallingCq.ToString(CultureInfo.InvariantCulture);
        YouNeed = s.YouNeed.ToString(CultureInfo.InvariantCulture);
        Caption = keyboardActivity is null
            ? Loc.F("{0} decodes in the last slot · {1} per slot over the past hour", s.DecodesLastSlot, s.DecodesPerSlotHour)
            : keyboardActivity.Count == 0
                ? Loc.T("Stations read are counted every three minutes.")
                : Loc.F("{0} stations read in the last three minutes · ", keyboardActivity[^1].Decodes)
                  + Loc.F("{0} per three minutes over the past hour", Math.Round(keyboardActivity.Average(a => a.Decodes)).ToString(CultureInfo.InvariantCulture));
        var max = Math.Max(1, s.HeardFrom.Values.DefaultIfEmpty(0).Max());
        Continents = BandSummary.ContinentOrder.Select(c => new ContinentBar(Loc.T(ContinentNames[c]), s.HeardFrom.GetValueOrDefault(c),
            48.0 * s.HeardFrom.GetValueOrDefault(c) / max, c)).ToList();
        StripTitle = Loc.F("{0} now", band);
        LogLine = Loc.F("{0} countries · {1}/50 states · {2} grids", s.LogCountriesWorked, s.StatesWorked, s.GridsWorked);
        LogCountries = Loc.F("{0} worked · {1} confirmed", s.LogCountriesWorked, s.LogCountriesConfirmed);
        var missing = s.StatesMissing.Count == 0 ? string.Empty
            : Loc.T(" · need ") + string.Join(", ", s.StatesMissing) + (s.StatesMoreMissing > 0 ? Loc.F(" and {0} more", s.StatesMoreMissing) : string.Empty);
        LogStates = Loc.F("{0} of 50{1}", s.StatesWorked, missing);
        LogGrids = Loc.F("{0} worked", s.GridsWorked);
        Tonight = Loc.F("{0} contacts · {1} new DXCC · {2} new band DXCC", s.TonightContacts, s.TonightNewCountries, s.TonightNewBands);
        LogNotice = logEmpty ? Loc.T("Your log is empty, so every station shows as a new call. Set up QRZ or import an ADIF file.") : null;
    }

    /// <summary>"20 m right now".</summary>
    public string Title { get; }

    /// <summary>"20 m now", the idle strip's title.</summary>
    public string StripTitle { get; }

    /// <summary>The log on this band in one line for the idle strip: "19 countries · 46/50 states · 142 grids".</summary>
    public string LogLine { get; }

    /// <summary>The log on this band in full, for the tooltip over <see cref="LogLine"/>.</summary>
    public string LogTip => LogTitle + Environment.NewLine + Loc.F("Countries: {0}", LogCountries) + Environment.NewLine + Loc.F("US states: {0}", LogStates)
        + Environment.NewLine + Loc.F("Grid squares: {0}", LogGrids);

    /// <summary>"Your log on 20 m".</summary>
    public string LogTitle { get; }

    /// <summary>Stations heard.</summary>
    public string StationsHeard { get; }

    /// <summary>Countries.</summary>
    public string Countries { get; }

    /// <summary>Calling CQ.</summary>
    public string CallingCq { get; }

    /// <summary>You need.</summary>
    public string YouNeed { get; }

    /// <summary>Decodes caption.</summary>
    public string Caption { get; }

    /// <summary>Heard from, by continent.</summary>
    public IReadOnlyList<ContinentBar> Continents { get; }

    /// <summary>Log countries row.</summary>
    public string LogCountries { get; }

    /// <summary>Log US states row.</summary>
    public string LogStates { get; }

    /// <summary>Log grids row.</summary>
    public string LogGrids { get; }

    /// <summary>Tonight row.</summary>
    public string Tonight { get; }

    /// <summary>One-line notice when the log is empty.</summary>
    public string? LogNotice { get; }

    /// <summary>True when the notice shows.</summary>
    public bool HasLogNotice => LogNotice is not null;
}
