// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Globalization;
using Ft8Client.Core.Logbook;
using Ft8Client.Core.Ranking;
using Ft8Client.Data.Log;
using Ft8Client.App.Localization;

namespace Ft8Client.App.ViewModels;

/// <summary>A row of the Log view.</summary>
public sealed class LogRowViewModel(QsoRecord q)
{
    /// <summary>The record.</summary>
    public QsoRecord Record { get; } = q;

    /// <summary>Date.</summary>
    public string Date { get; } = q.QsoDateOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Time.</summary>
    public string Time { get; } = q.QsoDateOn.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Call.</summary>
    public string Call { get; } = q.Call;

    /// <summary>Band.</summary>
    public string Band { get; } = q.Band;

    /// <summary>Mode.</summary>
    public string Mode { get; } = q.Submode ?? q.Mode;

    /// <summary>Sent.</summary>
    public string Sent { get; } = q.RstSent ?? string.Empty;

    /// <summary>Received.</summary>
    public string Received { get; } = q.RstRcvd ?? string.Empty;

    /// <summary>Grid.</summary>
    public string Grid { get; } = q.Gridsquare ?? string.Empty;

    /// <summary>Country.</summary>
    public string Country { get; } = q.Country ?? string.Empty;

    /// <summary>Name.</summary>
    public string Name { get; } = q.Name ?? string.Empty;

    /// <summary>Need tag at the time.</summary>
    public string Need { get; } = q.NeedTier is { } t and >= 1 and <= 5 ? StationText.Need((NeedTag)(t - 1), string.IsNullOrEmpty(q.Band) ? null : q.Band) : string.Empty;

    /// <summary>Colour of the Why tag, as in the station list.</summary>
    public TextKind NeedKind { get; } = q.NeedTier is { } k and >= 1 and <= 5 ? StationRowViewModel.KindOf((NeedTag)(k - 1)) : TextKind.Secondary;

    /// <summary>True when the Why column has a tag.</summary>
    public bool HasNeed => Need.Length > 0;

    /// <summary>True when LoTW confirmed the contact (shown as a green tag).</summary>
    public bool LotwConfirmed { get; } = q.LotwConfirmed;

    /// <summary>True when the QRZ column needs attention (waiting or failed), shown as a tag.</summary>
    public bool QrzFlag { get; } = q.UploadState is UploadState.Queued or UploadState.Failed;

    /// <summary>QRZ status.</summary>
    public string Qrz { get; } = q.UploadState switch
    {
        UploadState.Uploaded => q.Source == QsoSource.Qrz ? Loc.T("From QRZ") : Loc.T("Uploaded"),
        _ when q.Source == QsoSource.Lotw => Loc.T("From LoTW"),
        UploadState.Queued => Loc.T("Waiting to upload"),
        UploadState.Failed => Loc.F("Failed: {0}", q.UploadError),
        _ => q.QrzLogid is null ? Loc.T("Not uploaded") : Loc.T("In QRZ"),
    };

    /// <summary>QRZ status colour.</summary>
    public TextKind QrzKind { get; } = q.UploadState switch
    {
        UploadState.Queued => TextKind.Caution,
        UploadState.Failed => TextKind.Critical,
        _ => TextKind.Secondary,
    };

    /// <summary>LoTW: "Confirmed", "Uploaded", or blank.</summary>
    public string Lotw { get; } = q.LotwConfirmed ? Loc.T("Confirmed") : q.LotwUploadState == UploadState.Uploaded ? Loc.T("Uploaded") : string.Empty;

    /// <summary>LoTW colour: confirmed stands out.</summary>
    public TextKind LotwKind { get; } = q.LotwConfirmed ? TextKind.Normal : TextKind.Secondary;

    /// <summary>Wavelog/Cloudlog delivery, separate from QRZ and eQSL: from a download, uploaded, waiting or retrying.</summary>
    public string Wavelog { get; } = q.Source == QsoSource.Wavelog ? Loc.T("From Wavelog") : q.WavelogUploadState switch
    {
        UploadState.Uploaded => Loc.T("In Wavelog"),
        UploadState.Queued => q.WavelogUploadError is null ? Loc.T("Waiting to upload") : Loc.F("Retrying: {0}", q.WavelogUploadError),
        UploadState.Failed => Loc.F("Failed: {0}", q.WavelogUploadError),
        _ => string.Empty,
    };

    /// <summary>True when the Wavelog column needs attention (waiting or retrying), shown as a tag.</summary>
    public bool WavelogFlag { get; } = q.Source != QsoSource.Wavelog && q.WavelogUploadState is UploadState.Queued or UploadState.Failed;

    /// <summary>Wavelog tag colour, as the QRZ column's: waiting is a caution, failed is critical.</summary>
    public TextKind WavelogKind { get; } = q.WavelogUploadState == UploadState.Failed ? TextKind.Critical : TextKind.Caution;

    /// <summary>eQSL delivery, separate from QRZ.</summary>
    public string Eqsl { get; } = (q.EqslConfirmed ? (q.EqslUploadState == UploadState.None ? Loc.T("Confirmed") : Loc.T("Confirmed") + " · ") : string.Empty) + (q.EqslUploadState switch
    {
        UploadState.Uploaded => Loc.T("Uploaded"),
        UploadState.Queued => q.EqslUploadError is null ? Loc.T("Waiting to upload") : Loc.F("Retrying: {0}", q.EqslUploadError),
        UploadState.Failed => Loc.F("Failed: {0}", q.EqslUploadError),
        _ => string.Empty,
    });

    /// <summary>Confirmed.</summary>
    public string Confirmed { get; } = q.Confirmed ? Loc.T("Yes") : string.Empty;
}
