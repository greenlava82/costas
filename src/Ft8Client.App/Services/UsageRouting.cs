// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.
using Ft8Client.Integrations.Usage;

namespace Ft8Client.App.Services;

/// <summary>
/// Decides how the usage events that can repeat many times a run reach Aptabase: the first of each kind is sent as an
/// event, and repeats are only counted in the "usage_summary" tally. Keeps the number of events small without losing
/// what they tell us.
/// </summary>
public static class UsageRouting
{
    /// <summary>A logged contact: counted by mode and by band.</summary>
    public static void Logged(UsageReporter usage, string band, string mode) =>
        usage.Count("contact_logged", UsageEvents.BandMode(band, mode), UsageReporter.Key("logged", mode), UsageReporter.Key("logged", band));

    /// <summary>A transmission the guards refused (a refusal can repeat every slot): counted by reason.</summary>
    public static void TxRefused(UsageReporter usage, string reason) => usage.Count("tx_refused", null, UsageReporter.Key("tx_refused", reason));

    /// <summary>
    /// The radio's connection result: each radio and result once a run (a radio dropping out and coming back all evening
    /// sends one "recovered"); the repeats are counted as "radio_&lt;result&gt;_again".
    /// </summary>
    public static void Radio(UsageReporter usage, IReadOnlyDictionary<string, object> props)
    {
        if (!usage.TrackOnce("radio:" + OnceKey(props), "radio_connect", props))
            usage.Count("radio_connect", props, UsageReporter.Key("radio", props.GetValueOrDefault("result")?.ToString() ?? "other", "again"));
    }

    /// <summary>
    /// A logbook or feed changing health: the first change of each service and health once a run, the repeats counted
    /// as "&lt;service&gt;_&lt;health&gt;" (how often a feed drops out).
    /// </summary>
    public static void Service(UsageReporter usage, string service, string health)
    {
        var p = new Dictionary<string, object> { ["service"] = service, ["health"] = health };
        if (!usage.TrackOnce($"svc:{service}:{health}", "service_status", p)) usage.Count("service_status", p, UsageReporter.Key(service, health));
    }

    /// <summary>
    /// Events from the phone page. Buttons are counted ("remote_&lt;action&gt;"); a connection is sent once a run for each
    /// kind of device and route, and reconnections (a phone reconnects whenever its screen wakes) are counted.
    /// </summary>
    public static void Remote(UsageReporter usage, string name, IReadOnlyDictionary<string, object>? props)
    {
        switch (name)
        {
            case "remote_action":
                usage.Count(name, props, UsageReporter.Key("remote", props?.GetValueOrDefault("action")?.ToString() ?? "other"));
                break;
            case "remote_connected":
                if (!usage.TrackOnce("remote:" + OnceKey(props), name, props)) usage.Count(name, props, "remote_reconnected");
                break;
            default:
                usage.Track(name, props);
                break;
        }
    }

    private static string OnceKey(IReadOnlyDictionary<string, object>? props) =>
        string.Join(",", (props ?? new Dictionary<string, object>()).OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));
}
