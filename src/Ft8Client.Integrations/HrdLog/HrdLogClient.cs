// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Text.RegularExpressions;
using Ft8Client.Core;
using Ft8Client.Data.Adif;

namespace Ft8Client.Integrations.HrdLog;

/// <summary>
/// HRDLog.net upload (docs/05-integrations.md): one contact per <c>POST https://robot.hrdlog.net/NewEntry.aspx</c>,
/// form-encoded <c>Callsign</c> (the HRDLog account), <c>Code</c> (its upload code), <c>App</c> and <c>ADIFData</c> (one
/// record ending <c>&lt;EOR&gt;</c>). The answer is a short XML document: <c>&lt;insert&gt;1</c> stored, <c>&lt;insert&gt;0</c>
/// already there, <c>&lt;error&gt;Unknown user&lt;/error&gt;</c> or <c>Invalid token</c> a refused login, any other
/// <c>&lt;error&gt;</c> a refused record.
/// </summary>
public sealed partial class HrdLogClient
{
    /// <summary>The upload address.</summary>
    public const string Url = "https://robot.hrdlog.net/NewEntry.aspx";

    private readonly HttpClient _http;
    private readonly Uri _url;

    /// <summary>Creates a client on an <see cref="HttpClient"/> that identifies the app.</summary>
    /// <param name="http">The HTTP client (User-Agent set, timeout set).</param>
    /// <param name="url">The upload address; <see cref="Url"/> when null.</param>
    public HrdLogClient(HttpClient http, Uri? url = null)
    {
        _http = http;
        _url = url ?? new Uri(Url);
    }

    /// <summary>Uploads one contact. Never throws for network or service faults; never puts the code in the result.</summary>
    /// <param name="callsign">The HRDLog account's callsign.</param>
    /// <param name="code">The account's upload code.</param>
    /// <param name="record">The contact.</param>
    /// <param name="ct">Cancels the upload.</param>
    public async Task<HrdLogUploadResult> UploadAsync(string callsign, string code, AdifRecord record, CancellationToken ct)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Callsign"] = callsign, ["Code"] = code, ["App"] = AppInfo.ProductName, ["ADIFData"] = AdifWriter.Record(record).TrimEnd(),
        });
        try
        {
            using var resp = await _http.PostAsync(_url, form, ct).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return new HrdLogUploadResult(HrdLogOutcome.Retry, $"HRDLog.net answered {(int)resp.StatusCode}; waiting to retry");
            return Read(body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new HrdLogUploadResult(HrdLogOutcome.Retry, "HRDLog.net could not be reached; waiting to retry");
        }
    }

    /// <summary>What an answer from HRDLog.net means.</summary>
    /// <param name="body">The response body.</param>
    public static HrdLogUploadResult Read(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (Error().Match(body) is { Success: true } error)
        {
            var text = Short(error.Groups[1].Value);
            return text.Equals("Unknown user", StringComparison.OrdinalIgnoreCase) || text.Equals("Invalid token", StringComparison.OrdinalIgnoreCase)
                ? new HrdLogUploadResult(HrdLogOutcome.Refused,
                    $"HRDLog.net refused the callsign or upload code ({text}). Uploads wait until you change them in Settings.")
                : new HrdLogUploadResult(HrdLogOutcome.Rejected, $"HRDLog.net rejected the contact: {text}");
        }
        if (body.Contains("<insert>1", StringComparison.OrdinalIgnoreCase)) return new HrdLogUploadResult(HrdLogOutcome.Stored, "Stored");
        if (body.Contains("<insert>0", StringComparison.OrdinalIgnoreCase)) return new HrdLogUploadResult(HrdLogOutcome.Stored, "Already in HRDLog.net");
        return new HrdLogUploadResult(HrdLogOutcome.Retry, $"HRDLog.net gave an answer Costas does not know ({Short(body)}); waiting to retry");
    }

    // The message is for the operator; keep it to one short line.
    private static string Short(string text)
    {
        var line = text.ReplaceLineEndings(" ").Trim();
        return line.Length > 160 ? line[..160] + "…" : line;
    }

    [GeneratedRegex("<error>(.*?)</error>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Error();
}
