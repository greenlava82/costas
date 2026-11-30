// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Net;
using System.Net.Sockets;
using System.Text;
using Ft8Client.Integrations.Loggers;

namespace Ft8Client.Integrations.Tests.Loggers;

public class AdifUdpSenderTests
{
    private const string Fields = "<call:5>K1ABC\n<band:3>20m\n<mode:3>FT8\n";

    [Fact]
    public void Datagram_Fields_OneLineWithEorAndNoHeader()
    {
        // As WSJT-X's secondary UDP server sends it: the record, a space, <eor>; no <adif_ver> or <EOH>.
        Encoding.UTF8.GetString(AdifUdpSender.Datagram(Fields)).Should().Be("<call:5>K1ABC <band:3>20m <mode:3>FT8 <eor>");
    }

    [Fact]
    public void Datagram_LineBreakInsideAValue_SameByteLength()
    {
        var text = Encoding.UTF8.GetString(AdifUdpSender.Datagram("<comment:5>a\r\nbc"));
        text.Should().Be("<comment:5>a  bc <eor>", "a value keeps its stated length");
    }

    [Fact]
    public void Datagram_NonAscii_SentAsUtf8()
    {
        AdifUdpSender.Datagram("<name:5>José").Should().Equal(Encoding.UTF8.GetBytes("<name:5>José <eor>"));
    }

    [Fact]
    public async Task Send_ToALoopbackListener_ArrivesAsOneDatagram()
    {
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)listener.Client.LocalEndPoint!).Port;
        using var sender = new AdifUdpSender("127.0.0.1", port);

        sender.Send(Fields);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var got = await listener.ReceiveAsync(cts.Token);
        Encoding.UTF8.GetString(got.Buffer).Should().Be("<call:5>K1ABC <band:3>20m <mode:3>FT8 <eor>");
        sender.Target.Port.Should().Be(port);
    }

    [Fact]
    public void Constructor_HostName_ResolvesToIpv4()
    {
        using var sender = new AdifUdpSender("localhost", 2333);
        sender.Target.Address.AddressFamily.Should().Be(AddressFamily.InterNetwork);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    [InlineData(-1)]
    public void Constructor_PortOutOfRange_Throws(int port)
    {
        var act = () => new AdifUdpSender("127.0.0.1", port);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Constructor_UnknownHost_Throws()
    {
        var act = () => new AdifUdpSender("no-such-host.invalid", 2333);
        act.Should().Throw<Exception>().Which.Should().Match<Exception>(e => e is SocketException || e is ArgumentException);
    }
}
