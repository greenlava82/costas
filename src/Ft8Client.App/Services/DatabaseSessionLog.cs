// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.App.Engine;
using Ft8Client.Core;
using Ft8Client.Core.Contacts;
using Ft8Client.Core.Messages;
using Ft8Client.Data.Adif;
using Ft8Client.Data.Log;

namespace Ft8Client.App.Services;

/// <summary>
/// Writes finished contacts to the local log first, then queues them for QRZ and eQSL upload when enabled. The power logged is
/// what <paramref name="radioPowerWatts"/> reports from the radio, or the power in Settings when it reports nothing. When
/// <paramref name="parkFor"/> (call, band) names a spotted POTA park, the contact gets ADIF SIG=POTA and SIG_INFO.
/// <paramref name="profileId"/> is read for each contact, so a profile switched to while running gets its own contacts.
/// With <paramref name="hold"/>, uploads wait while the operator can still correct the contact from the Logged notice.
/// <paramref name="meterComment"/> gives the transmit power and SWR to add to the end of the comment (<c>Pwr: 50W SWR: 1.2</c>),
/// or null to add nothing.
/// </summary>
public sealed class DatabaseSessionLog(QsoRepository qsos, UploadQueueRepository queue, Func<string> profileId, Func<bool> uploadEnabled,
                                       Func<int?>? radioPowerWatts = null, Func<bool>? eqslUploadEnabled = null,
                                       Func<string, string, string?>? parkFor = null, LogHold? hold = null,
                                       Func<bool>? cloudlogUploadEnabled = null, Func<bool>? clubLogUploadEnabled = null,
                                       Func<string?>? meterComment = null, Func<bool>? hrdLogUploadEnabled = null) : ISessionLog
{
    /// <summary>Raised after a contact is stored, with its row.</summary>
    public event Action<QsoRecord>? Stored;

    /// <inheritdoc />
    public QsoRecord? Write(ContactLogEntry e, LogContext c)
    {
        var (mode, submode) = ModeInfo.Adif(c.Mode);
        var q = new QsoRecord
        {
            ProfileId = profileId(),
            Call = e.Call,
            QsoDateOn = e.TimeOnUtc,
            QsoDateOff = e.TimeOffUtc,
            Band = c.Band,
            FreqHz = c.FrequencyHz,
            Mode = mode,
            Submode = submode,
            RstSent = e.ReportSent is { } rs ? LogComment.Rst(c.Mode, rs) : null,
            RstRcvd = e.ReportReceived is { } r ? LogComment.Rst(c.Mode, r) : null,
            Gridsquare = e.Grid,
            Name = c.Name,
            State = c.State,
            Qth = c.Qth,
            Country = c.Country,
            EntityKey = c.EntityKey,
            Continent = c.Continent,
            StationCallsign = c.MyCall,
            MyGridsquare = c.MyGrid,
            TxPwr = (radioPowerWatts?.Invoke() ?? c.PowerWatts).ToString(System.Globalization.CultureInfo.InvariantCulture),
            Comment = LogComment.Format(c.Mode, e.ReportSent, e.ReportReceived),
            NeedTier = c.Need.Tier,
            Source = QsoSource.Local,
        };
        if (parkFor?.Invoke(e.Call, c.Band) is { } park) PotaAdif.Tag(q, park);
        if (c.Contest is { } contest && e.ExchangeSent is { } sent && e.ExchangeReceived is { } rcvd)
        {
            ContestAdif.Tag(q, contest, sent, rcvd);
            q.Comment = $"{contest.ShortName}: sent {sent}, rcvd {rcvd}";
            if (contest.Exchange == Core.Contests.ContestExchangeKind.Roundup)
            {
                q.RstSent = sent.Split(' ')[0];
                q.RstRcvd = rcvd.Split(' ')[0];
                if (Core.Encoding.ContestTables.RoundupMults.Contains(rcvd.Split(' ')[^1])) q.State ??= rcvd.Split(' ')[^1];
            }
        }
        q.Comment = LogComment.WithMeters(q.Comment, meterComment?.Invoke());
        var (id, _) = qsos.Upsert(q);
        q.Id = id;
        var due = hold?.Add(id) ?? DateTime.UtcNow;
        if (uploadEnabled()) queue.Enqueue(id, "qrz", due);
        if (eqslUploadEnabled?.Invoke() == true) queue.Enqueue(id, "eqsl", due);
        if (cloudlogUploadEnabled?.Invoke() == true) queue.Enqueue(id, "cloudlog", due);
        if (clubLogUploadEnabled?.Invoke() == true) queue.Enqueue(id, "clublog", due);
        if (hrdLogUploadEnabled?.Invoke() == true) queue.Enqueue(id, "hrdlog", due);
        Stored?.Invoke(q);
        return q;
    }

    /// <inheritdoc />
    public IReadOnlyList<Core.Contests.ContestQso> ContestLog(Core.Contests.ContestInfo contest, DateTime sinceUtc) =>
        ContestAdif.Log(contest, qsos.Since(sinceUtc).Where(q => q.ProfileId == profileId()));
}
