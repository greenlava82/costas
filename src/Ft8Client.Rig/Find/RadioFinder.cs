// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Text;
using System.Text.RegularExpressions;

namespace Ft8Client.Rig.Find;

/// <summary>
/// Find my radio: asks each serial port, at each common speed, who is there, without choosing a model first. Kenwood,
/// Yaesu and Elecraft radios answer <c>ID;</c>; Icom radios answer the CI-V "read transceiver ID" command (0x19 0x00).
/// Only questions are sent: nothing that tunes, switches or keys a radio, and RTS and DTR stay low
/// (<see cref="SerialLink"/>).
/// </summary>
public static partial class RadioFinder
{
    /// <summary>Speeds tried on each port, the commonest factory settings first.</summary>
    public static IReadOnlyList<int> Bauds { get; } = [38400, 19200, 115200, 9600, 4800];

    /// <summary>How long one question waits for its answer.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(400);

    private const byte Preamble = 0xFE;
    private const byte End = 0xFD;
    private const byte Controller = 0xE0;
    private const byte ReadId = 0x19;
    private const byte Nak = 0xFA;

    [GeneratedRegex(@"ID(\d{3,4});")]
    private static partial Regex IdAnswer();

    [GeneratedRegex(@"(OM [^;]*);")]
    private static partial Regex OmAnswer();

    [GeneratedRegex(@"K2\d;")]
    private static partial Regex K2Answer();

    /// <summary>
    /// Asks every port at every speed in turn and returns the first radio that says who it is, or null. A port that
    /// cannot be opened (missing, or held by another program) is skipped and reported in <paramref name="skipped"/>.
    /// </summary>
    /// <param name="ports">Serial ports to ask.</param>
    /// <param name="bauds">Speeds to try on each.</param>
    /// <param name="open">Opens a port at a speed (a real <see cref="SerialLink"/>, or a stand-in in tests).</param>
    /// <param name="progress">Hears each port and speed as it is tried.</param>
    /// <param name="skipped">Collects the ports that could not be opened, with the reason.</param>
    /// <param name="ct">Stops the search.</param>
    /// <param name="wait">How long each question waits; <see cref="Wait"/> when null.</param>
    public static async Task<RadioIdentity?> FindAsync(IEnumerable<string> ports, IEnumerable<int> bauds, Func<string, int, ISerialLink> open,
        IProgress<(string Port, int Baud)>? progress, ICollection<(string Port, string Why)>? skipped, CancellationToken ct, TimeSpan? wait = null)
    {
        ArgumentNullException.ThrowIfNull(ports);
        ArgumentNullException.ThrowIfNull(bauds);
        ArgumentNullException.ThrowIfNull(open);
        var speeds = bauds.ToList();
        foreach (var port in ports)
        {
            foreach (var baud in speeds)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((port, baud));
                ISerialLink link;
                try
                {
                    link = open(port, baud);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or InvalidOperationException)
                {
                    skipped?.Add((port, ex.Message));
                    break; // the next speed would fail the same way
                }
                using (link)
                {
                    try
                    {
                        if (await AskAsync(link, wait ?? Wait, ct).ConfigureAwait(false) is { } found) return found with { Port = port, Baud = baud };
                    }
                    catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
                    {
                        skipped?.Add((port, ex.Message));
                        break;
                    }
                }
            }
        }
        return null;
    }

    /// <summary>Asks one open port who is there: the text <c>ID;</c> first, then CI-V. Port and speed are left empty.</summary>
    public static async Task<RadioIdentity?> AskAsync(ISerialLink link, TimeSpan wait, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(link);
        // A lone ';' first ends any half command left in the radio, so "ID;" is read on its own.
        var text = Encoding.ASCII.GetString(await link.ExchangeAsync(";ID;"u8.ToArray(), b => IdAnswer().IsMatch(Ascii(b)), wait, ct).ConfigureAwait(false));
        if (IdAnswer().Match(text) is { Success: true } m) return await FromIdAsync(link, m.Groups[1].Value, wait, ct).ConfigureAwait(false);
        var reply = await link.ExchangeAsync(IcomQuestion(), b => ReadIcomAnswer(b) is not null, wait, ct).ConfigureAwait(false);
        return ReadIcomAnswer(reply) is { } icom ? FromIcom(icom.From, icom.Id) : null;
    }

    /// <summary>The CI-V question: "read transceiver ID" to the broadcast address and to every factory address.</summary>
    public static byte[] IcomQuestion()
    {
        var bytes = new List<byte>();
        foreach (var a in RadioIds.IcomAddresses) bytes.AddRange([Preamble, Preamble, (byte)a, Controller, ReadId, 0x00, End]);
        return [.. bytes];
    }

    /// <summary>
    /// Finds an Icom answer among the bytes: a frame to the controller (E0) with the transceiver ID
    /// (<c>FE FE E0 from 19 00 id FD</c>), or a refusal (<c>FE FE E0 from FA FD</c>, a radio too old for the command,
    /// known only by its address). The echo of the question, which a CI-V bus sends back, is skipped.
    /// </summary>
    /// <returns>The radio's address and its ID (its address again for a refusal), or null.</returns>
    public static (int From, int Id)? ReadIcomAnswer(IReadOnlyList<byte> bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        for (var i = 0; i + 1 < bytes.Count; i++)
        {
            if (bytes[i] != Preamble || bytes[i + 1] != Preamble) continue;
            var start = i + 2;
            while (start < bytes.Count && bytes[start] == Preamble) start++;
            var end = start;
            while (end < bytes.Count && bytes[end] != End) end++;
            if (end >= bytes.Count) return null; // not complete yet
            var length = end - start;
            if (length >= 3 && bytes[start] == Controller)
            {
                var from = bytes[start + 1];
                if (length == 5 && bytes[start + 2] == ReadId && bytes[start + 3] == 0x00) return (from, bytes[start + 4]);
                if (length == 3 && bytes[start + 2] == Nak) return (from, from);
            }
            i = end;
        }
        return null;
    }

    private static RadioIdentity? FromIcom(int from, int id) =>
        RadioIds.Icom(id) is { } r
            ? new RadioIdentity("Icom", r.Name, r.Model, string.Empty, 0, from, id)
            : new RadioIdentity("Icom", $"radio with CI-V ID {id:X2}h", null, string.Empty, 0, from, null);

    private static async Task<RadioIdentity?> FromIdAsync(ISerialLink link, string digits, TimeSpan wait, CancellationToken ct)
    {
        var id = int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);
        if (digits.Length == 4)
        {
            return RadioIds.Yaesu(id) is { } y
                ? new RadioIdentity("Yaesu", y.Name, y.Model, string.Empty, 0)
                : new RadioIdentity("Yaesu", $"radio with ID {digits}", null, string.Empty, 0);
        }
        if (id == 17)
        {
            // Every Elecraft answers 17, like the TS-570D. "OM;" (options) tells the Elecraft models apart; the K2 does
            // not know it but answers "K2;"; a radio that answers neither is the Kenwood.
            var om = Ascii(await link.ExchangeAsync("OM;"u8.ToArray(), b => OmAnswer().IsMatch(Ascii(b)), wait, ct).ConfigureAwait(false));
            if (OmAnswer().Match(om) is { Success: true } o)
            {
                var e = RadioIds.Elecraft(o.Groups[1].Value);
                return new RadioIdentity("Elecraft", e.Name, e.Model, string.Empty, 0);
            }
            var k2 = Ascii(await link.ExchangeAsync("K2;"u8.ToArray(), b => K2Answer().IsMatch(Ascii(b)), wait, ct).ConfigureAwait(false));
            if (K2Answer().IsMatch(k2)) return new RadioIdentity("Elecraft", "K2", RadioIds.K2Model, string.Empty, 0);
        }
        return RadioIds.Kenwood(id) is { } k
            ? new RadioIdentity("Kenwood", k.Name, k.Model, string.Empty, 0)
            : new RadioIdentity("Kenwood", $"radio with ID {digits}", null, string.Empty, 0);
    }

    private static string Ascii(IReadOnlyList<byte> bytes)
    {
        var chars = new char[bytes.Count];
        for (var i = 0; i < bytes.Count; i++) chars[i] = bytes[i] is >= 0x20 and < 0x7F ? (char)bytes[i] : '?';
        return new string(chars);
    }
}
