// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Rig.Share;

/// <summary>
/// One command from another program on the shared CAT port, sorted by <see cref="Parse"/>. The port is read only: the
/// other program may read frequency, mode, split, PTT, meters and the radio's description, never key the radio or change
/// anything (rule 1: transmit only after an operator action in Costas). Commands follow Hamlib's rigctld protocol
/// (Hamlib 4.6.5 tests/rigctl_parse.c): a short letter or a long <c>\name</c>, optionally after <c>+</c> or another
/// punctuation mark for the extended answer format.
/// </summary>
/// <param name="Action">What to do with it.</param>
/// <param name="Line">The command to send to rigctld (rebuilt with exactly the arguments it takes), or the answer to give.</param>
/// <param name="Lines">For a forwarded command in the default format, how many answer lines a success has; 0 for one that
/// ends with <c>done</c> (<c>dump_state</c>). An answer starting <c>RPRT</c> always ends it.</param>
/// <param name="Extended">True when the program asked for the extended format, whose answer always ends with <c>RPRT</c>.</param>
/// <param name="Name">The command's long name, such as <c>get_freq</c>, for the CAT log.</param>
public sealed record CatShareRequest(CatShareAction Action, string Line, int Lines, bool Extended, string Name)
{
    /// <summary>The Hamlib error a refused command answers: <c>RPRT -9</c>, "command rejected".</summary>
    public const string Rejected = "RPRT -9";

    /// <summary>The answer to a command rigctld does not know or the port does not pass: <c>RPRT -11</c>, "not available".</summary>
    public const string NotAvailable = "RPRT -11";

    // Short letter, long name, arguments taken, answer lines in the default format (0: ends with "done").
    private static readonly (char Short, string Long, int Args, int Lines)[] Reads =
    [
        ('f', "get_freq", 0, 1), ('m', "get_mode", 0, 2), ('v', "get_vfo", 0, 1), ('t', "get_ptt", 0, 1),
        ('s', "get_split_vfo", 0, 2), ('i', "get_split_freq", 0, 1), ('x', "get_split_mode", 0, 2),
        ('k', "get_split_freq_mode", 0, 3), ('l', "get_level", 1, 1), ('u', "get_func", 1, 1), ('p', "get_parm", 1, 1),
        ('j', "get_rit", 0, 1), ('z', "get_xit", 0, 1), ('n', "get_ts", 0, 1), ('a', "get_trn", 0, 1),
        ('_', "get_info", 0, 1), ('\0', "get_powerstat", 0, 1), ('\0', "get_dcd", 0, 1), ('\0', "get_vfo_info", 1, 5),
        ('r', "get_rptr_shift", 0, 1), ('o', "get_rptr_offs", 0, 1), ('c', "get_ctcss_tone", 0, 1), ('d', "get_dcs_code", 0, 1),
        ('\0', "get_lock_mode", 0, 1),
        // Unit conversions rigctld works out itself, without asking the radio.
        ('2', "power2mW", 3, 1), ('4', "mW2power", 3, 1),
        ('\0', "dump_state", 0, 0),
    ];

    /// <summary>
    /// Sorts one line from another program into its commands, in order. rigctld reads commands one after another, so a
    /// line may hold several (<c>f m</c>, or even <c>fm</c>). Sorting stops at the first refused command or quit: the
    /// rest of that line is dropped, so no argument of a refused command is ever read as a command of its own.
    /// </summary>
    /// <param name="line">The line as received, without its line ending.</param>
    public static IReadOnlyList<CatShareRequest> Parse(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var tokens = new List<string>(line.Split([' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries));
        var result = new List<CatShareRequest>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var prefix = string.Empty;
            if (IsPrefix(token[0]))
            {
                prefix = token[0].ToString();
                token = token[1..];
                if (token.Length == 0)
                {
                    if (i + 1 >= tokens.Count) break;
                    token = tokens[++i];
                }
            }
            var extended = prefix.Length > 0;
            string name;
            var leftover = string.Empty;
            if (token[0] == '\\')
            {
                name = token[1..];
            }
            else
            {
                name = token[0].ToString();
                leftover = token[1..];
            }
            if (name is "q" or "Q" or "quit" or "exit")
            {
                result.Add(new CatShareRequest(CatShareAction.Quit, string.Empty, 0, extended, "quit"));
                break;
            }
            if (name == "chk_vfo")
            {
                // Costas runs rigctld without VFO mode; say so, so programs send no VFO arguments. rigctld answers this
                // one with no RPRT line even in the extended format.
                result.Add(new CatShareRequest(CatShareAction.Local, extended ? "ChkVFO: 0" : "0", 0, extended, "chk_vfo"));
                if (leftover.Length > 0) tokens.Insert(i + 1, leftover);
                continue;
            }
            var read = Find(name);
            if (read is not { } r)
            {
                var known = name.Length == 1 ? "short command " + name : name;
                result.Add(new CatShareRequest(CatShareAction.Refuse, IsChange(name) ? Rejected : NotAvailable, 0, extended, known));
                break;
            }
            var args = new List<string>();
            if (leftover.Length > 0)
            {
                if (r.Args > 0) args.Add(leftover);
                else tokens.Insert(i + 1, leftover);
            }
            while (args.Count < r.Args && i + 1 < tokens.Count) args.Add(tokens[++i]);
            if (args.Count < r.Args || args.Any(a => !IsPlainArgument(a)))
            {
                result.Add(new CatShareRequest(CatShareAction.Refuse, NotAvailable, 0, extended, r.Long));
                break;
            }
            // Rebuilt from the known name and only the arguments it takes, so rigctld sees exactly one read.
            var command = prefix + "\\" + r.Long + (args.Count > 0 ? " " + string.Join(' ', args) : string.Empty);
            result.Add(new CatShareRequest(CatShareAction.Forward, command, r.Lines, extended, r.Long));
        }
        return result;
    }

    /// <summary>True for a command that would change the radio: every upper-case short command and every long name that
    /// is not a read (<c>get_</c>, <c>dump_</c>).</summary>
    /// <param name="name">The command as typed, without its backslash.</param>
    public static bool IsChange(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 1) return !char.IsLower(name[0]) && name[0] is not ('2' or '4');
        return !name.StartsWith("get_", StringComparison.Ordinal) && !name.StartsWith("dump_", StringComparison.Ordinal)
               && name is not ("chk_vfo" or "hamlib_version");
    }

    private static (char Short, string Long, int Args, int Lines)? Find(string name)
    {
        foreach (var r in Reads)
        {
            if (name.Length == 1 ? r.Short != '\0' && name[0] == r.Short : string.Equals(name, r.Long, StringComparison.Ordinal)) return r;
        }
        return null;
    }

    // rigctld takes '+' or any punctuation other than \ _ # ( ) before a command as "answer in the extended format".
    private static bool IsPrefix(char c) => c is > ' ' and < (char)127 && !char.IsAsciiLetterOrDigit(c) && c is not ('\\' or '_' or '#' or '(' or ')');

    // A level, function, parameter or VFO name, or a number: letters, digits, '_', '.' and '-' only.
    private static bool IsPlainArgument(string a) => a.Length is > 0 and <= 32 && a.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');
}
