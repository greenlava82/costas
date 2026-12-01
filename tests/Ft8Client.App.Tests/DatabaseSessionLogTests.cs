// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Ft8Client.App.Engine;
using Ft8Client.App.Services;
using Ft8Client.Core;
using Ft8Client.Core.Contacts;
using Ft8Client.Core.Logbook;
using Ft8Client.Data.Adif;
using Ft8Client.Data.Database;
using Ft8Client.Data.Log;

namespace Ft8Client.App.Tests;

public class DatabaseSessionLogTests
{
    private static readonly ContactLogEntry Entry = new("K1ABC", "FN42", -1, -13,
        new DateTime(2026, 1, 4, 2, 54, 0, DateTimeKind.Utc), new DateTime(2026, 1, 4, 2, 55, 0, DateTimeKind.Utc));

    private static readonly LogContext Context = new("20m", Mode.Ft8, 14_075_500, "W7LIT", "DN40", 25, new NeedResult(NeedTag.NewCall, 1),
        null, null, null, null, null);

    private static QsoRecord Write(Func<int?>? radioPower, Func<string, string, string?>? parkFor = null)
    {
        var db = new SqliteDatabase(Path.Combine(Directory.CreateTempSubdirectory("ft8log").FullName, "log.db"));
        var qsos = new QsoRepository(db);
        new DatabaseSessionLog(qsos, new UploadQueueRepository(db), () => "home", () => false, radioPower, parkFor: parkFor).Write(Entry, Context).Should().NotBeNull();
        return qsos.List().Single();
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    [InlineData(true, true, 2)]
    public void Write_UploadSwitches_QueuesEachEnabledTarget(bool qrz, bool eqsl, int count)
    {
        var db = SqliteDatabase.InMemory(out var keepAlive);
        using var connection = keepAlive;
        var qsos = new QsoRepository(db);
        var queue = new UploadQueueRepository(db);
        var log = new DatabaseSessionLog(qsos, queue, () => "home", () => qrz, eqslUploadEnabled: () => eqsl);
        log.Write(Entry, Context).Should().NotBeNull();
        queue.Count().Should().Be(count);
        queue.All().Any(i => i.Target == "qrz").Should().Be(qrz);
        queue.All().Any(i => i.Target == "eqsl").Should().Be(eqsl);
    }

    [Fact]
    public void Write_Contact_CommentHasModeAndReports()
    {
        Write(null).Comment.Should().Be("FT8 Sent: -01 Rcvd: -13");
    }

    [Fact]
    public void Write_RadioReportsPower_LogsRadioPower()
    {
        Write(() => 40).TxPwr.Should().Be("40");
    }

    [Fact]
    public void Write_RadioCannotReportPower_LogsSettingsPower()
    {
        Write(() => null).TxPwr.Should().Be("25");
        Write(null).TxPwr.Should().Be("25");
    }

    [Fact]
    public void Write_SpottedPark_AdifHasSigAndSigInfo()
    {
        var q = Write(null, (call, band) => call == "K1ABC" && band == "20m" ? "US-1234" : null);

        var r = AdifMapper.ToAdif(q);
        r["sig"].Should().Be("POTA");
        r["sig_info"].Should().Be("US-1234");
    }

    [Fact]
    public void Write_NoPark_NoSigFields()
    {
        var q = Write(null, (_, _) => null);

        q.RawAdif.Should().BeNull();
        AdifMapper.ToAdif(q)["sig"].Should().BeNull();
    }

    private static QsoRecord WriteWithMeters(Func<string?> meters, LogContext? context = null, ContactLogEntry? entry = null)
    {
        var db = SqliteDatabase.InMemory(out var keepAlive);
        using var connection = keepAlive;
        var qsos = new QsoRepository(db);
        new DatabaseSessionLog(qsos, new UploadQueueRepository(db), () => "home", () => false, meterComment: meters)
            .Write(entry ?? Entry, context ?? Context).Should().NotBeNull();
        return qsos.List().Single();
    }

    [Fact]
    public void Write_MeterComment_AddedAfterTheReports()
    {
        WriteWithMeters(() => "Pwr: 50W SWR: 1.2").Comment.Should().Be("FT8 Sent: -01 Rcvd: -13 Pwr: 50W SWR: 1.2");
    }

    [Fact]
    public void Write_NoMeterReading_CommentUnchanged()
    {
        WriteWithMeters(() => null).Comment.Should().Be("FT8 Sent: -01 Rcvd: -13");
    }

    [Fact]
    public void Write_MeterComment_ReadForEachContact()
    {
        var db = SqliteDatabase.InMemory(out var keepAlive);
        using var connection = keepAlive;
        var qsos = new QsoRepository(db);
        var meters = "Pwr: 50W";
        var log = new DatabaseSessionLog(qsos, new UploadQueueRepository(db), () => "home", () => false, meterComment: () => meters);
        log.Write(Entry, Context);
        meters = "Pwr: 10W";
        log.Write(Entry with { Call = "K2XYZ" }, Context);

        qsos.List().Select(q => (q.Call, q.Comment)).Should().BeEquivalentTo(
            [("K1ABC", "FT8 Sent: -01 Rcvd: -13 Pwr: 50W"), ("K2XYZ", "FT8 Sent: -01 Rcvd: -13 Pwr: 10W")]);
    }

    [Fact]
    public void Write_MeterComment_InAdifAndUdpComment()
    {
        var q = WriteWithMeters(() => "SWR: 1.4");
        AdifMapper.ToAdif(q)["comment"].Should().Be("FT8 Sent: -01 Rcvd: -13 SWR: 1.4");
    }

    [Fact]
    public void Write_ContestContact_MetersFollowTheExchange()
    {
        var q = WriteWithMeters(() => "Pwr: 50W", Context with { Contest = Core.Contests.ContestInfo.WwDigi },
            Entry with { ExchangeSent = "DN40", ExchangeReceived = "FN42" });
        q.Comment.Should().Be("WW Digi: sent DN40, rcvd FN42 Pwr: 50W");
    }
}
