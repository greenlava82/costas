// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Globalization;
using Ft8Client.App.Localization;
using Ft8Client.App.Services;

namespace Ft8Client.App.ViewModels;

/// <summary>The words Settings › Logbooks › Backups uses for the ADIF log copy and the daily copies.</summary>
public static class LogCopyText
{
    /// <summary>The copy's file names, or a note when there is none yet.</summary>
    public static string Files(LogCopyStatus s) =>
        s.Files.Count == 0 ? Loc.T("No file yet: it is written once the log has a contact.") : string.Join("\n", s.Files.Select(Path.GetFileName));

    /// <summary>When the copy was last written, or why the last write failed and when it is tried again. Times are local.</summary>
    public static string Written(LogCopyStatus s)
    {
        if (s.Error is not null)
        {
            var again = s.NextTryUtc is { } t ? Loc.F(" Trying again at {0}.", Local(t)) : Loc.T(" Trying again later.");
            return Loc.F("Could not write the copy: {0}.", s.Error.TrimEnd('.')) + again
                   + (s.LastWrittenUtc is { } w ? Loc.F(" Last written {0}.", Local(w)) : string.Empty);
        }
        return s.LastWrittenUtc is { } at ? Loc.F("Last written {0}.", Local(at)) : Loc.T("Not written yet; it is written a few seconds after Costas starts.");
    }

    /// <summary>The newest daily database copy, or a note when there is none.</summary>
    public static string Daily((string Path, DateTime WrittenUtc)? newest, bool simulating) =>
        simulating ? Loc.T("Daily copies of the database are not taken in simulation.")
        : newest is { } n ? Loc.F("Newest daily copy: {0}, {1}.", System.IO.Path.GetFileName(n.Path), Local(n.WrittenUtc))
        : Loc.T("No daily copy yet: the first is taken shortly after Costas starts.");

    private static string Local(DateTime utc) => Loc.Date(utc.ToLocalTime(), "d MMM yyyy HH:mm");
}
