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

public class N3fjpClientTests
{
    [Fact]
    public void Command_Fields_AddAdifRecordAsTheApiShowsIt()
    {
        // n3fjp.com/help/api.html: <CMD><ADDADIFRECORD><VALUE><CALL:6>KA3SEQ ... <EOR></VALUE></CMD>, CR LF ends it.
        N3fjpClient.Command("<call:5>K1ABC\n<band:3>20m\n")
            .Should().Be("<CMD><ADDADIFRECORD><VALUE><call:5>K1ABC <band:3>20m<EOR></VALUE></CMD>\r\n");
    }

    [Fact]
    public void Command_LineBreakInAValue_NeverEndsTheTransmissionEarly()
    {
        var command = N3fjpClient.Command("<comment:4>a\r\nb");
        command.IndexOf("\r\n", StringComparison.Ordinal).Should().Be(command.Length - 2);
        command.Should().Contain("<comment:4>a  b");
    }

    [Fact]
    public async Task SendAsync_ToAListener_SendsTheCommandThenABlankLine()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var accept = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(cts.Token);
                using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
                return await reader.ReadToEndAsync(cts.Token);
            });

            await N3fjpClient.SendAsync("127.0.0.1", port, "<call:5>K1ABC\n", TimeSpan.FromSeconds(10), cts.Token);

            (await accept).Should().Be("<CMD><ADDADIFRECORD><VALUE><call:5>K1ABC<EOR></VALUE></CMD>\r\n\r\n");
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task SendAsync_NothingListening_SocketException()
    {
        // A port that was free a moment ago: nothing accepts on it.
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var act = () => N3fjpClient.SendAsync("127.0.0.1", port, "<call:5>K1ABC", TimeSpan.FromSeconds(10));

        await act.Should().ThrowAsync<SocketException>();
    }

    [Fact]
    public async Task SendAsync_Cancelled_OperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => N3fjpClient.SendAsync("127.0.0.1", 1100, "<call:5>K1ABC", TimeSpan.FromSeconds(10), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(70000)]
    public async Task SendAsync_PortOutOfRange_ArgumentException(int port)
    {
        var act = () => N3fjpClient.SendAsync("127.0.0.1", port, "<call:5>K1ABC");
        await act.Should().ThrowAsync<ArgumentException>();
    }
}
