// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using System.Text;
using Ft8Client.Rig.Share;

namespace Ft8Client.Rig.Tests.Share;

/// <summary>Reading lines from the shared CAT port with a length limit.</summary>
public sealed class CatLineReaderTests
{
    // Hands out the bytes in the given pieces, one piece per read, as a socket might.
    private sealed class PieceStream(params string[] pieces) : Stream
    {
        private readonly Queue<byte[]> _pieces = new(pieces.Select(Encoding.ASCII.GetBytes));

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pieces.Count == 0) return 0;
            var p = _pieces.Dequeue();
            p.CopyTo(buffer, offset);
            return p.Length;
        }
    }

    [Fact]
    public async Task ReadLineAsync_LinesSplitAcrossReads_Joined()
    {
        var r = new CatLineReader(new PieceStream("f\nl STR", "ENGTH\r\n", "m\n"), 100);
        var ct = TestContext.Current.CancellationToken;

        (await r.ReadLineAsync(ct)).Should().Be("f");
        (await r.ReadLineAsync(ct)).Should().Be("l STRENGTH");
        (await r.ReadLineAsync(ct)).Should().Be("m");
        (await r.ReadLineAsync(ct)).Should().BeNull();
    }

    [Fact]
    public async Task ReadLineAsync_LastLineWithoutNewline_Returned()
    {
        var r = new CatLineReader(new PieceStream("f\nq"), 100);
        var ct = TestContext.Current.CancellationToken;

        (await r.ReadLineAsync(ct)).Should().Be("f");
        (await r.ReadLineAsync(ct)).Should().Be("q");
        (await r.ReadLineAsync(ct)).Should().BeNull();
    }

    [Fact]
    public async Task ReadLineAsync_EmptyLine_ReturnedAsEmpty()
    {
        var r = new CatLineReader(new PieceStream("\n\r\nf\n"), 100);
        var ct = TestContext.Current.CancellationToken;

        (await r.ReadLineAsync(ct)).Should().BeEmpty();
        (await r.ReadLineAsync(ct)).Should().BeEmpty();
        (await r.ReadLineAsync(ct)).Should().Be("f");
    }

    [Fact]
    public async Task ReadLineAsync_LineLongerThanLimit_Throws()
    {
        var r = new CatLineReader(new PieceStream(new string('x', 60), new string('x', 60), "\n"), 100);

        await r.Invoking(x => x.ReadLineAsync(TestContext.Current.CancellationToken)).Should().ThrowAsync<InvalidDataException>();
    }

    [Fact]
    public void Constructor_ZeroLimit_Throws()
    {
        var act = () => new CatLineReader(new MemoryStream(), 0);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
