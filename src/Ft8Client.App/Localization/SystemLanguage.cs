// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.


using System.Runtime.InteropServices;

namespace Ft8Client.App.Localization;

/// <summary>
/// The computer's display language as a two-letter code. Costas runs with invariant globalization, so
/// <see cref="System.Globalization.CultureInfo.CurrentUICulture"/> cannot say; this asks Windows, or reads the locale
/// variables elsewhere.
/// </summary>
internal static partial class SystemLanguage
{
    /// <summary>The code ("de"), or null when it cannot be told.</summary>
    public static string? Code()
    {
        try
        {
            return OperatingSystem.IsWindows() ? FromLangId(GetUserDefaultUILanguage()) : FromLocale(Environment.GetEnvironmentVariable);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// The code for a Windows language id: its low 10 bits are the primary language (0x07 German, 0x09 English, 0x0A
    /// Spanish, 0x13 Dutch). Ids for other languages give null.
    /// </summary>
    internal static string? FromLangId(int langId) => (langId & 0x3FF) switch
    {
        0x07 => "de",
        0x09 => "en",
        0x0A => "es",
        0x13 => "nl",
        _ => null,
    };

    /// <summary>
    /// The code from the POSIX locale variables, first set wins in the order the C library reads them for messages:
    /// LC_ALL, LC_MESSAGES, then LANG. "de_DE.UTF-8" gives "de"; "C" and "POSIX" give null.
    /// </summary>
    internal static string? FromLocale(Func<string, string?> variable)
    {
        foreach (var name in new[] { "LC_ALL", "LC_MESSAGES", "LANG" })
        {
            var value = variable(name);
            if (string.IsNullOrWhiteSpace(value)) continue;
            var code = value.Split('_', '.', '@', '-')[0].Trim().ToLowerInvariant();
            return code.Length == 2 && code.All(char.IsAsciiLetterLower) ? code : null;
        }
        return null;
    }

    [LibraryImport("kernel32.dll")]
    private static partial ushort GetUserDefaultUILanguage();
}
