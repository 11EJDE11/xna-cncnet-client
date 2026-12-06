using System.Collections.Generic;
using System.Linq;
using System.Text;

using ClientCore.Online;

using Xunit;

namespace ClientCore.Tests.Online;

public class CtcpChunkingTests
{
    private static string StartV3Message(int playerCount)
    {
        var sb = new StringBuilder("STARTV3 1234567890");

        for (int i = 0; i < playerCount; i++)
            sb.Append(';').Append(4000000000u - (uint)i).Append(";Player_Name_").Append(i).Append(";255.255.255.255:50000");

        return sb.ToString();
    }

    [Fact]
    public void ShortMessageIsSentAsItIs()
    {
        IReadOnlyList<string> chunks = CtcpChunking.Split("PO Player;123;1;", 7);

        Assert.Equal("PO Player;123;1;", Assert.Single(chunks));
    }

    [Fact]
    public void EightPlayerMessagesAreNotSplit()
    {
        // The longest start message of an eight-player game: 10-digit IDs, 16-character names
        // and 21-character tunnel addresses.
        var sb = new StringBuilder("STARTV3 -2147483648");

        for (int i = 0; i < 8; i++)
            sb.Append(';').Append(4294967295u - (uint)i).Append(";ABCDEFGHIJKLMNO").Append(i).Append(";255.255.255.255:65535");

        string message = sb.ToString();

        Assert.Equal(message, Assert.Single(CtcpChunking.Split(message, 1)));
    }

    [Fact]
    public void ThirtyPlayerStartMessageIsChunkedAndReassembled()
    {
        string message = StartV3Message(30);
        IReadOnlyList<string> chunks = CtcpChunking.Split(message, 42);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk => Assert.True(Encoding.UTF8.GetByteCount(chunk) <= CtcpChunking.MAX_MESSAGE_BYTES));

        var assembler = new CtcpChunkAssembler();
        var results = chunks.Select(chunk => assembler.Add("Host", chunk)).ToList();

        Assert.All(results.Take(results.Count - 1), Assert.Null);
        Assert.Equal(message, results[results.Count - 1]);
    }

    [Fact]
    public void MultiByteCharactersAreNotSplit()
    {
        string message = "PO " + string.Concat(Enumerable.Repeat("Ünïcødé😀;", 80));
        IReadOnlyList<string> chunks = CtcpChunking.Split(message, 1, 100);

        var assembler = new CtcpChunkAssembler();
        string? result = null;

        foreach (string chunk in chunks)
        {
            Assert.True(Encoding.UTF8.GetByteCount(chunk) <= 100);
            result = assembler.Add("Host", chunk);
        }

        Assert.Equal(message, result);
    }

    [Fact]
    public void SendersAreAssembledSeparately()
    {
        IReadOnlyList<string> first = CtcpChunking.Split(StartV3Message(20), 1);
        IReadOnlyList<string> second = CtcpChunking.Split(StartV3Message(25), 1);

        var assembler = new CtcpChunkAssembler();
        string? firstResult = null;
        string? secondResult = null;

        for (int i = 0; i < first.Count || i < second.Count; i++)
        {
            if (i < first.Count)
                firstResult = assembler.Add("A", first[i]);

            if (i < second.Count)
                secondResult = assembler.Add("B", second[i]);
        }

        Assert.Equal(StartV3Message(20), firstResult);
        Assert.Equal(StartV3Message(25), secondResult);
    }

    [Fact]
    public void MessageWithAMissingChunkIsDropped()
    {
        IReadOnlyList<string> chunks = CtcpChunking.Split(StartV3Message(30), 3);
        Assert.True(chunks.Count > 2);

        var assembler = new CtcpChunkAssembler();

        for (int i = 0; i < chunks.Count; i++)
        {
            if (i == 1)
                continue;

            Assert.Null(assembler.Add("Host", chunks[i]));
        }

        // The next message still comes through.
        string? result = null;
        foreach (string chunk in CtcpChunking.Split(StartV3Message(30), 4))
            result = assembler.Add("Host", chunk);

        Assert.Equal(StartV3Message(30), result);
    }

    [Fact]
    public void MessageTooLongForChunksIsSentAsItIs()
    {
        string message = "PO " + new string('x', CtcpChunking.MAX_MESSAGE_BYTES * CtcpChunking.MAX_CHUNK_COUNT);

        Assert.Equal(message, Assert.Single(CtcpChunking.Split(message, 5)));
    }

    [Fact]
    public void InvalidChunksAreIgnored()
    {
        var assembler = new CtcpChunkAssembler();

        Assert.Null(assembler.Add("Host", "CHUNK x,0,2 abc"));
        Assert.Null(assembler.Add("Host", "CHUNK 1,2,2 abc"));
        Assert.Null(assembler.Add("Host", "CHUNK 1,0,100 abc"));
        Assert.Null(assembler.Add("Host", "CHUNK 1,0,2"));
        Assert.Equal("CHUNKY", assembler.Add("Host", "CHUNKY"));
    }
}
