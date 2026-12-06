#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ClientCore.Online;

/// <summary>
/// Splits CTCP messages that are too long for one IRC line into chunks, and puts them back
/// together on the receiving side. Messages that list every player, such as the player options
/// and the game start commands, grow past the line limit with more than eight players.
/// </summary>
/// <remarks>
/// A chunk is sent as <c>CHUNK id,index,count fragment</c>. Clients that don't know the command
/// ignore it, so messages up to <see cref="MAX_UNSPLIT_MESSAGE_BYTES"/> are sent as they always were.
/// </remarks>
public static class CtcpChunking
{
    public const string COMMAND = "CHUNK";

    /// <summary>
    /// The longest chunk, in UTF-8 bytes. An IRC line holds 512 bytes including the line break,
    /// and the server adds the sender's nick!user@host prefix and the channel name when it relays
    /// the message. This leaves room for a 16-character nick, a 63-character host and a
    /// 50-character channel name.
    /// </summary>
    public const int MAX_MESSAGE_BYTES = 350;

    /// <summary>
    /// The longest CTCP message, in UTF-8 bytes, that is never split. Every message of a game of
    /// eight players or fewer stays below it (the longest, STARTV3, is about 420 bytes with 16-character
    /// names), so clients that don't know chunks can still play such games with clients that do.
    /// </summary>
    public const int MAX_UNSPLIT_MESSAGE_BYTES = 450;

    /// <summary>The most chunks a message may be split into, which bounds what a receiver buffers.</summary>
    public const int MAX_CHUNK_COUNT = 64;

    /// <summary>Message IDs wrap around at this value.</summary>
    public const int MESSAGE_ID_LIMIT = 10000;

    /// <summary>
    /// Splits a message into the CTCP messages to send. A message of up to
    /// <paramref name="maxUnsplitBytes"/> is returned as it is, and so is one that would need more
    /// than <see cref="MAX_CHUNK_COUNT"/> chunks.
    /// </summary>
    /// <param name="message">The CTCP message.</param>
    /// <param name="messageId">An ID that tells this message's chunks apart from the sender's other messages.</param>
    /// <param name="maxBytes">The longest chunk, in UTF-8 bytes.</param>
    /// <param name="maxUnsplitBytes">The longest message, in UTF-8 bytes, that is sent unsplit.</param>
    public static IReadOnlyList<string> Split(string message, int messageId, int maxBytes = MAX_MESSAGE_BYTES,
        int maxUnsplitBytes = MAX_UNSPLIT_MESSAGE_BYTES)
    {
        if (Encoding.UTF8.GetByteCount(message) <= Math.Max(maxBytes, maxUnsplitBytes))
            return [message];

        // The header is at its longest with two-digit chunk numbers.
        string longestHeader = FormatHeader(messageId, MAX_CHUNK_COUNT - 1, MAX_CHUNK_COUNT);
        int fragmentBytes = maxBytes - Encoding.UTF8.GetByteCount(longestHeader);

        if (fragmentBytes < 4)
            throw new ArgumentOutOfRangeException(nameof(maxBytes), "The line limit is too small to hold a chunk.");

        var fragments = new List<string>();
        int start = 0;

        while (start < message.Length)
        {
            int end = start;
            int byteCount = 0;

            while (end < message.Length)
            {
                // Keep surrogate pairs together.
                int charCount = char.IsHighSurrogate(message[end]) && end + 1 < message.Length ? 2 : 1;
                int charBytes = Encoding.UTF8.GetByteCount(message.ToCharArray(end, charCount));

                if (byteCount + charBytes > fragmentBytes)
                    break;

                byteCount += charBytes;
                end += charCount;
            }

            fragments.Add(message.Substring(start, end - start));
            start = end;
        }

        // Too long to be put back together; send it as it is, as was done before chunking.
        if (fragments.Count > MAX_CHUNK_COUNT)
            return [message];

        var chunks = new List<string>(fragments.Count);

        for (int i = 0; i < fragments.Count; i++)
            chunks.Add(FormatHeader(messageId, i, fragments.Count) + fragments[i]);

        return chunks;
    }

    private static string FormatHeader(int messageId, int index, int count)
        => string.Format(CultureInfo.InvariantCulture, "{0} {1},{2},{3} ", COMMAND, messageId, index, count);

    /// <summary>
    /// Parses a chunk. Returns false if the message is not a valid chunk.
    /// </summary>
    public static bool TryParseChunk(string message, out int messageId, out int index, out int count, out string fragment)
    {
        messageId = index = count = 0;
        fragment = string.Empty;

        if (!message.StartsWith(COMMAND + " ", StringComparison.Ordinal))
            return false;

        int headerStart = COMMAND.Length + 1;
        int headerEnd = message.IndexOf(' ', headerStart);

        if (headerEnd < 0)
            return false;

        string[] header = message.Substring(headerStart, headerEnd - headerStart).Split(',');

        if (header.Length != 3 ||
            !int.TryParse(header[0], NumberStyles.None, CultureInfo.InvariantCulture, out messageId) ||
            !int.TryParse(header[1], NumberStyles.None, CultureInfo.InvariantCulture, out index) ||
            !int.TryParse(header[2], NumberStyles.None, CultureInfo.InvariantCulture, out count))
        {
            return false;
        }

        if (count < 1 || count > MAX_CHUNK_COUNT || index >= count)
            return false;

        fragment = message.Substring(headerEnd + 1);

        return true;
    }
}

/// <summary>
/// Puts chunked CTCP messages back together, keeping one message in progress per sender. Chunks
/// of a message arrive in order, because a sender writes them in one go and IRC relays a
/// sender's lines in order.
/// </summary>
public sealed class CtcpChunkAssembler
{
    private sealed class PendingMessage
    {
        public PendingMessage(int messageId, int count)
        {
            MessageId = messageId;
            Fragments = new string[count];
        }

        public int MessageId { get; }

        public string[] Fragments { get; }

        public int Received { get; set; }
    }

    private readonly Dictionary<string, PendingMessage> pendingMessages = new(StringComparer.Ordinal);

    /// <summary>
    /// Processes a received CTCP message. Returns the message to handle: the message itself if it
    /// is not a chunk, the whole message once its last chunk has arrived, or null while chunks
    /// are still missing or if the chunk does not belong to a message in progress.
    /// </summary>
    public string? Add(string sender, string message)
    {
        if (!message.StartsWith(CtcpChunking.COMMAND + " ", StringComparison.Ordinal))
            return message;

        if (!CtcpChunking.TryParseChunk(message, out int messageId, out int index, out int count, out string fragment))
            return null;

        if (index == 0)
        {
            pendingMessages[sender] = new PendingMessage(messageId, count);
        }
        else if (!pendingMessages.TryGetValue(sender, out PendingMessage? existing) ||
            existing.MessageId != messageId || existing.Fragments.Length != count || existing.Received != index)
        {
            // A chunk was lost or arrived out of order, so the message can't be completed.
            pendingMessages.Remove(sender);
            return null;
        }

        PendingMessage pending = pendingMessages[sender];
        pending.Fragments[index] = fragment;
        pending.Received++;

        if (pending.Received < count)
            return null;

        pendingMessages.Remove(sender);

        return string.Concat(pending.Fragments);
    }

    /// <summary>Forgets a sender's message in progress, for example when they leave.</summary>
    public void Forget(string sender) => pendingMessages.Remove(sender);

    /// <summary>Forgets every message in progress.</summary>
    public void Clear() => pendingMessages.Clear();
}
