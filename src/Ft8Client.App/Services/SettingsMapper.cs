// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.App.Engine;
using Ft8Client.Core;
using Ft8Client.Core.Bands;
using Ft8Client.Core.Keyboard;
using Ft8Client.Core.Contacts;
using Ft8Client.Core.Logbook;
using Ft8Client.Core.Ranking;
using Ft8Client.Core.Time;
using Ft8Client.Data.Settings;
using Ft8Client.Modems.Rtty;

namespace Ft8Client.App.Services;

/// <summary>Turns stored settings into the session's configuration.</summary>
public static class SettingsMapper
{
    /// <summary>The most the click start limit may be set to, in ms: later than this too little of the message is left.</summary>
    public const int MaxCommandStartLimitMs = 5000;

    /// <summary>The contest named in settings, or <see cref="Core.Contests.ContestId.None"/>.</summary>
    public static Core.Contests.ContestId ContestOf(string? name) =>
        Enum.TryParse<Core.Contests.ContestId>(name, out var id) && Enum.IsDefined(id) ? id : Core.Contests.ContestId.None;

    /// <summary>The stored names of the licence classes, in the order Settings offers them.</summary>
    public static readonly IReadOnlyList<(string Key, UsLicenceClass Class)> LicenceKeys =
    [
        ("extra", UsLicenceClass.AmateurExtra),
        ("advanced", UsLicenceClass.Advanced),
        ("general", UsLicenceClass.General),
        ("technician", UsLicenceClass.Technician),
        ("none", UsLicenceClass.NotUs),
    ];

    /// <summary>
    /// A profile's licence class. One not chosen yet follows the older "US data segments only" switch: Extra when on (an
    /// earlier build's settings, unless turned off), not US when off (a new install). An unknown stored name is read as Extra, the narrowest guess that keeps today's check.
    /// </summary>
    public static UsLicenceClass Licence(StationProfile p, OperatingSettings o)
    {
        if (p.LicenceClass is not { } key) return o.UsDataSegmentsOnly ? UsLicenceClass.AmateurExtra : UsLicenceClass.NotUs;
        foreach (var (k, c) in LicenceKeys)
            if (string.Equals(k, key.Trim(), StringComparison.OrdinalIgnoreCase)) return c;
        return UsLicenceClass.AmateurExtra;
    }

    /// <summary>The active profile's licence class.</summary>
    public static UsLicenceClass Licence(AppSettings s) => Licence(s.Profile, s.Operating);

    /// <summary>The stored name of a licence class.</summary>
    public static string LicenceKey(UsLicenceClass c) => LicenceKeys.First(k => k.Class == c).Key;

    /// <summary>The session configuration for the active profile.</summary>
    public static SessionConfig ToConfig(AppSettings s)
    {
        ModeInfo.TryParse(s.Operating.Mode, out var mode);
        int? fixedOffset = int.TryParse(s.Operating.TxOffset, out var hz) ? hz : null;
        return new SessionConfig
        {
            MyCall = s.Profile.Callsign.Trim().ToUpperInvariant(),
            MyGrid = s.Profile.Grid.Trim(),
            Band = s.Operating.Band,
            Mode = mode,
            Ranking = ToRanking(s),
            Contact = new ContactSettings
            {
                RetryLimit = s.Operating.RetryLimit,
                WatchdogMinutes = s.Operating.WatchdogMinutes,
                Signoff = s.Operating.Signoff == "RRR" ? "RRR" : "RR73",
                CqModifier = s.Operating.CqModifier,
                GridInReply = s.Operating.GridInReply,
                AnswerSignoff = s.Operating.AnswerSignoff == "RR73" ? "RR73" : "73",
                FreeTextAfter = s.Operating.FreeTextAfter,
                AutoLog = s.Operating.AutoLog,
                Contest = ContestOf(s.Operating.Contest),
                ContestExchange = s.Profile.ContestExchanges.GetValueOrDefault(s.Operating.Contest) ?? string.Empty,
                AnswerAllInTurn = s.Operating.AnswerAllInTurn,
                KeepCallingWhenBusy = s.Operating.KeepCallingWhenBusy,
            },
            ContestSinceUtc = s.Operating.ContestSinceUtc ?? DateTime.MinValue,
            CqParity = s.Operating.CqParity == "odd" ? SlotParity.Odd : SlotParity.Even,
            FixedTxOffsetHz = fixedOffset,
            ClockBlockSeconds = s.Operating.ClockBlockSeconds,
            LateStartLimit = TimeSpan.FromMilliseconds(s.Operating.LateStartLimitMs),
            CommandStartLimit = TimeSpan.FromMilliseconds(Math.Clamp(s.Operating.CommandStartLimitMs, 0, MaxCommandStartLimitMs)),
            PttLead = TimeSpan.FromMilliseconds(s.Operating.PttLeadMs),
            PowerWatts = s.Profile.PowerWatts,
            MyName = s.Profile.OperatorName.Trim(),
            MyQth = s.Profile.Qth.Trim(),
            MyRig = s.Profile.RigDescription.Trim(),
            MyAntenna = s.Profile.Antenna.Trim(),
            Macros = Macros(s.Operating),
            RttyMacros = RttyMacros(s.Operating),
            Rtty = Rtty(s),
            Blocked = BlockList(s),
        };
    }

    /// <summary>The block list; entries that no longer read as a call are skipped.</summary>
    public static Core.Blocking.BlockList BlockList(AppSettings s) =>
        new(s.Blocked.Select(ToBlocked).OfType<Core.Blocking.BlockedCall>());

    /// <summary>A stored block list entry as the domain type, or null when it is not a call.</summary>
    public static Core.Blocking.BlockedCall? ToBlocked(BlockEntry e)
    {
        Mode? mode = ModeInfo.TryParse(e.Mode, out var m) ? m : null;
        return Core.Blocking.BlockedCall.Create(e.Call, e.Band, mode, out _);
    }

    /// <summary>A block list entry as stored.</summary>
    public static BlockEntry ToEntry(Core.Blocking.BlockedCall b) =>
        new() { Call = b.Call, Band = b.Band, Mode = b.Mode is { } m ? ModeInfo.Name(m) : null };

    // The first default Exchange and 73, which could never be sent before the partner's name was known. Stored
    // unchanged, each becomes the current default, which leaves out "GE {NAME}" or "TNX {NAME}" until there is a name
    // (owner decisions, 2026-10-14).
    private static readonly Dictionary<string, int> OldDefaults = new(StringComparer.Ordinal)
    {
        ["{CALL} DE {MYCALL} GE {NAME} UR {RST} {RST} NAME {MYNAME} {MYNAME} QTH {MYQTH} HW? {CALL} DE {MYCALL} KN"] = Macro.ExchangeKey,
        ["TNX {NAME} 73 {CALL} DE {MYCALL} SK"] = 4,
    };

    /// <summary>The PSK and RTTY macros: the stored ones, or the defaults when none are stored.</summary>
    public static IReadOnlyList<Macro> Macros(OperatingSettings o) => Macros(o.Macros);

    /// <summary>
    /// RTTY's own macros when <see cref="OperatingSettings.SeparateRttyMacros"/> is on: the stored ones, or the PSK macros
    /// when none are stored. Null when RTTY shares the PSK macros.
    /// </summary>
    public static IReadOnlyList<Macro>? RttyMacros(OperatingSettings o) =>
        !o.SeparateRttyMacros ? null : o.RttyMacros.Any(m => !string.IsNullOrWhiteSpace(m.Text)) ? Macros(o.RttyMacros) : Macros(o);

    /// <summary>RTTY's own macros as stored, whether or not they are in use; empty when none are stored.</summary>
    public static IReadOnlyList<Macro> StoredRttyMacros(OperatingSettings o) =>
        o.RttyMacros.Any(m => !string.IsNullOrWhiteSpace(m.Text)) ? Macros(o.RttyMacros) : [];

    private static IReadOnlyList<Macro> Macros(IEnumerable<MacroOptions> list)
    {
        var stored = list.Where(m => m.Key is >= 1 and <= 12 && !string.IsNullOrWhiteSpace(m.Text))
            .GroupBy(m => m.Key).Select(g => g.First()).OrderBy(m => m.Key)
            .Select(m => new Macro(m.Key, string.IsNullOrWhiteSpace(m.Label) ? $"F{m.Key}" : m.Label.Trim(), Upgrade(m.Key, m.Text.Trim())))
            .ToList();
        return stored.Count == 0 ? Macro.Defaults : stored;
    }

    private static string Upgrade(int key, string text) =>
        OldDefaults.TryGetValue(text, out var k) && k == key ? Macro.Defaults.First(m => m.Key == key).Text : text;

    /// <summary>Ranking settings from all settings: new parks rank higher only while POTA spots are read.</summary>
    public static RankingSettings ToRanking(AppSettings s) =>
        ToRanking(s.Ranking) with { PreferNewParks = s.Ranking.PreferNewParks && s.Pota.SpotsEnabled };

    /// <summary>The desktop notification choices.</summary>
    public static Core.Notifications.NotificationPolicy Notifications(AppSettings s) =>
        new(s.Notifications.Enabled, s.Notifications.Hunt, s.Notifications.Callers, s.Notifications.OnlyInBackground);

    /// <summary>Ranking settings from stored options.</summary>
    public static RankingSettings ToRanking(RankingOptions r)
    {
        var order = r.TierOrder.Select(t => t switch
        {
            "country" => NeedTag.NewCountry,
            "band" => NeedTag.NewBand,
            "grid" => NeedTag.NewGrid,
            _ => NeedTag.NewCall,
        }).Distinct().ToList();
        foreach (var t in LogIndex.DefaultTierOrder) if (!order.Contains(t)) order.Add(t);
        return new RankingSettings
        {
            TierOrder = order,
            PreferHearsMe = r.PreferHearsMe,
            OnlyCallingCq = r.OnlyCallingCq,
            SkipLongShots = r.SkipLongShots,
            ConfirmedOnly = r.ConfirmedOnly,
            PreferNewParks = r.PreferNewParks,
            KeepCqCallers = TimeSpan.FromMinutes(Math.Clamp(r.KeepCqCallersMinutes, 0, 60)),
            NewAgainAfter = r.NewAgainAfterDays > 0 ? TimeSpan.FromDays(Math.Min(r.NewAgainAfterDays, 36_500)) : null,
        };
    }

    /// <summary>Which confirmations count as confirmed: LoTW only unless the operator chose any.</summary>
    public static ConfirmationSource ConfirmationSource(AppSettings s) =>
        string.Equals(s.Ranking.ConfirmedBy, "any", StringComparison.OrdinalIgnoreCase) ? Core.Logbook.ConfirmationSource.Any : Core.Logbook.ConfirmationSource.Lotw;

    /// <summary>Stored tier names from tags.</summary>
    public static List<string> TierNames(IEnumerable<NeedTag> tags) => tags.Select(t => t switch
    {
        NeedTag.NewCountry => "country",
        NeedTag.NewBand => "band",
        NeedTag.NewGrid => "grid",
        _ => "call",
    }).ToList();

    /// <summary>The RTTY speed, shift and polarity to read.</summary>
    public static RttyFormat Rtty(AppSettings s)
    {
        var o = s.Operating;
        // A hand-edited settings file with a speed or shift the receiver does not offer reads the amateur standard.
        var baud = RttyFormat.Speeds.FirstOrDefault(b => Math.Abs(b - o.RttyBaud) < 0.01, RttyFormat.Standard.Baud);
        var shift = RttyFormat.Shifts.Contains(o.RttyShiftHz) ? o.RttyShiftHz : RttyFormat.Standard.ShiftHz;
        return new RttyFormat(baud, shift, o.RttyReverse);
    }

    /// <summary>Distance units setting.</summary>
    public static DistanceUnit Units(AppSettings s) => s.Appearance.Units == "km" ? DistanceUnit.Kilometres : DistanceUnit.Miles;
}
