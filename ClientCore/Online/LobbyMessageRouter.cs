#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ClientCore.Online;

/// <summary>The kinds of packet <see cref="LobbyMessageRouter"/> sends over a player's link.</summary>
public enum LobbyPacketKind
{
    /// <summary>A fragment of a lobby message, or the start of a stream.</summary>
    Data,

    /// <summary>Acknowledges every data packet of a stream before a sequence number.</summary>
    Ack
}

/// <summary>The kinds of lobby message. Each kind has its own numbers.</summary>
public enum LobbyMessageKind
{
    /// <summary>A command: what goes to the IRC channel as a CTCP message.</summary>
    Command,

    /// <summary>A chat message, with its IRC formatting.</summary>
    Chat
}

/// <summary>A lobby message to send or that was received.</summary>
/// <remarks>
/// The lobby can derive from it to keep its own data with a message it sends: the router hands the
/// same object to <see cref="ILobbyLinkTransport"/>.
/// </remarks>
public class LobbyMessage(LobbyMessageKind kind, string text)
{
    public LobbyMessageKind Kind { get; } = kind;

    public string Text { get; } = text;
}

/// <summary>What <see cref="LobbyMessageRouter"/> needs from the lobby to send.</summary>
public interface ILobbyLinkTransport
{
    /// <summary>
    /// Sends a packet to a player over their link. Returns false if the link can't send right now;
    /// the router sends data packets again until they are acknowledged.
    /// </summary>
    bool SendPacket(string playerName, LobbyPacketKind kind, byte[] payload);

    /// <summary>
    /// Queues a message for the lobby's IRC channel, in the form
    /// <see cref="LobbyMessageRouter.FormatIrcMessage"/> gives it. The messages of one kind must
    /// reach the channel in the order they are queued here. A queued message may be dropped for a
    /// later one that replaces what it says.
    /// </summary>
    void SendIrcMessage(LobbyMessage message, uint number);

    /// <summary>Whether a message given to <see cref="SendIrcMessage"/> is still waiting to be sent.</summary>
    bool IsIrcMessageQueued(LobbyMessage message);
}

/// <summary>
/// Sends a game lobby's messages to the other players over their links, and to the IRC channel
/// only for the players it can't reach that way. Every message has a number, so a receiver handles
/// each message once and in the order it was sent, whichever way it came.
/// </summary>
/// <remarks>
/// <para>Sending: a message gets the next number of its kind. It goes over the link of every
/// player whose link is ready, as part of a stream of packets that the player acknowledges. It
/// also goes to the IRC channel, with its number, if there is a player who has not acknowledged a
/// packet of their current stream: someone with no link, or with a link that isn't ready or has
/// only just come up. When a link stops being ready, or a player doesn't acknowledge a packet for
/// <see cref="ACK_TIMEOUT_MS"/>, that player's stream is closed and the messages they haven't
/// acknowledged go to the IRC channel. A message that goes to IRC is always preceded there by the
/// earlier messages that some player has not acknowledged yet, so the IRC messages of a kind are
/// in the order of their numbers.</para>
///
/// <para>When a link becomes ready, a new stream begins with a start packet, followed by the
/// messages that may still be on their way to that player over IRC: those waiting in the IRC send
/// queue, or sent from it in the last <see cref="IRC_TRANSIT_MS"/>. So the player never gets a
/// later message over the link before an earlier one that IRC has yet to deliver.</para>
///
/// <para>Receiving: a numbered message is handled if its number is higher than the last one
/// handled from that sender for its kind, and dropped otherwise, as a copy of a message that
/// already came the other way.</para>
///
/// <para>Over a link, a message is split into fragments of at most <see cref="MAX_FRAGMENT_BYTES"/>
/// bytes, each a data packet with the next sequence number of its stream. The receiver acknowledges
/// every data packet with the next sequence number it expects, and the sender sends unacknowledged
/// packets again with an increasing delay. A sender's streams have increasing ids; a receiver drops
/// the packets of a stream older than the latest it has seen.</para>
///
/// <para>Data packet: stream id (u16), sequence number (u32), flags (u8), message number (u32),
/// fragment (UTF-8). The flags say whether the fragment is its message's last, whether the message
/// is chat, and whether the packet is a start packet, which carries no message. Acknowledgement:
/// stream id (u16), next expected sequence number (u32). Little-endian.</para>
///
/// <para>IRC message: <c>LM number text</c> for a command, <c>LC number text</c> for chat.</para>
///
/// <para>Not thread-safe: call every method from the same thread.</para>
/// </remarks>
public sealed class LobbyMessageRouter
{
    /// <summary>What a numbered command starts with on IRC.</summary>
    public const string IRC_COMMAND = "LM";

    /// <summary>What a numbered chat message starts with on IRC.</summary>
    public const string IRC_CHAT = "LC";

    /// <summary>The longest fragment of a message in one data packet, in bytes. Some tunnels drop packets over 1024 bytes.</summary>
    public const int MAX_FRAGMENT_BYTES = 800;

    /// <summary>The longest lobby message accepted over a link, in bytes. A longer one is dropped.</summary>
    public const int MAX_MESSAGE_BYTES = 16 * 1024;

    /// <summary>How long a player may leave a data packet unacknowledged before their stream is closed.</summary>
    public const long ACK_TIMEOUT_MS = 3000;

    /// <summary>How long after such a timeout the player gets a new stream at the earliest.</summary>
    public const long STREAM_RETRY_MS = 5000;

    /// <summary>
    /// The longest an IRC message is expected to take from the send queue to the other players. A
    /// player whose link comes up while one takes longer can get a later message first, and then
    /// drops the late one.
    /// </summary>
    public const long IRC_TRANSIT_MS = 10000;

    private const byte FLAG_LAST_FRAGMENT = 0x01;
    private const byte FLAG_CHAT = 0x02;
    private const byte FLAG_START = 0x04;

    private const int DATA_HEADER_SIZE = 11;
    private const int ACK_SIZE = 6;

    private const long FIRST_RETRY_MS = 300;

    /// <summary>How far ahead of the next expected packet a packet may be to be kept.</summary>
    private const int MAX_OUT_OF_ORDER_PACKETS = 256;

    private static readonly int kindCount = Enum.GetValues(typeof(LobbyMessageKind)).Length;

    private readonly ILobbyLinkTransport transport;

    private readonly Dictionary<string, Peer> peers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Sender> senders = new(StringComparer.Ordinal);

    /// <summary>The messages a player may still need a copy of, in the order they were sent.</summary>
    private readonly List<SentMessage> sentMessages = new();

    // These three are kept for the life of the router: a player who still knows this player from
    // an earlier lobby would drop messages and streams that started from the beginning again.
    private readonly uint[] lastNumbers = new uint[kindCount];
    private ulong nextSendIndex;
    private ushort nextStreamId;

    public LobbyMessageRouter(ILobbyLinkTransport transport)
    {
        this.transport = transport;
    }

    /// <summary>Raised with the sender's name and the message for each lobby message to handle that came over a link.</summary>
    public event Action<string, LobbyMessage>? MessageReceived;

    /// <summary>The form a numbered lobby message has on IRC.</summary>
    public static string FormatIrcMessage(LobbyMessage message, uint number)
        => (message.Kind == LobbyMessageKind.Chat ? IRC_CHAT : IRC_COMMAND) + " " +
            number.ToString(CultureInfo.InvariantCulture) + " " + message.Text;

    /// <summary>
    /// Reads a numbered lobby message as it came over IRC. Returns null for any other IRC message.
    /// </summary>
    public static LobbyMessage? ParseIrcMessage(string ircMessage, out uint number)
    {
        number = 0;

        LobbyMessageKind kind;

        if (ircMessage.StartsWith(IRC_COMMAND + " ", StringComparison.Ordinal))
            kind = LobbyMessageKind.Command;
        else if (ircMessage.StartsWith(IRC_CHAT + " ", StringComparison.Ordinal))
            kind = LobbyMessageKind.Chat;
        else
            return null;

        int numberStart = ircMessage.IndexOf(' ') + 1;
        int numberEnd = ircMessage.IndexOf(' ', numberStart);

        if (numberEnd < 0)
            return null;

        if (!uint.TryParse(ircMessage.Substring(numberStart, numberEnd - numberStart), NumberStyles.None, CultureInfo.InvariantCulture, out number) ||
            number == 0)
        {
            return null;
        }

        return new LobbyMessage(kind, ircMessage.Substring(numberEnd + 1));
    }

    /// <summary>
    /// Opens and closes the streams to the other players as their links require, and sends
    /// unacknowledged data packets again. Call it regularly, and before <see cref="Send"/>.
    /// </summary>
    /// <param name="currentPeers">Everyone else who gets the lobby's IRC messages.</param>
    /// <param name="isLinkReady">Whether a player's link can carry lobby messages.</param>
    public void Update(IReadOnlyCollection<string> currentPeers, Func<string, bool> isLinkReady, long nowMs)
    {
        foreach (string departed in peers.Keys.Where(name => !currentPeers.Contains(name)).ToList())
            RemovePlayer(departed);

        foreach (string name in currentPeers)
        {
            if (!peers.TryGetValue(name, out Peer? peer))
            {
                peer = new Peer(name);
                peers.Add(name, peer);
            }

            if (peer.Stream == null)
            {
                if (nowMs >= peer.StreamAllowedAtMs && isLinkReady(name))
                    OpenStream(peer, nowMs);
            }
            else if (!isLinkReady(name))
            {
                CloseStream(peer, sendOverIrc: true);
            }
            else if (peer.Stream.Unacknowledged.Count > 0 && nowMs - peer.Stream.Unacknowledged[0].FirstSentMs >= ACK_TIMEOUT_MS)
            {
                // The link looks fine, but the player doesn't answer over it
                CloseStream(peer, sendOverIrc: true);
                peer.StreamAllowedAtMs = nowMs + STREAM_RETRY_MS;
            }
            else
            {
                SendDuePackets(peer, nowMs);
            }
        }

        ForgetDeliveredMessages(nowMs);
    }

    /// <summary>
    /// Sends a lobby message to the other players: over the links that are ready, and over IRC if
    /// that doesn't reach everyone.
    /// </summary>
    public void Send(LobbyMessage message, long nowMs)
    {
        uint number = ++lastNumbers[(int)message.Kind];
        var sentMessage = new SentMessage(nextSendIndex++, message, number, SplitIntoFragments(Encoding.UTF8.GetBytes(message.Text)));

        sentMessages.Add(sentMessage);

        foreach (Peer peer in peers.Values)
        {
            if (peer.Stream != null)
                QueueMessage(peer, peer.Stream, sentMessage, nowMs);
        }

        if (peers.Count == 0 || peers.Values.Any(peer => peer.Stream == null || !peer.Stream.Acknowledged))
            SendOverIrc(sentMessage);
    }

    /// <summary>
    /// Whether the lobby should handle a numbered lobby message that arrived over IRC. False if it
    /// already came over the sender's link.
    /// </summary>
    public bool OnIrcMessage(string sender, LobbyMessageKind kind, uint number)
        => GetSender(sender).TryHandle(kind, number);

    /// <summary>Handles a packet that arrived over a player's link.</summary>
    public void OnPacket(string sender, LobbyPacketKind kind, ReadOnlySpan<byte> payload, long nowMs)
    {
        if (kind == LobbyPacketKind.Ack)
        {
            if (payload.Length >= ACK_SIZE)
                HandleAck(sender, BinaryPrimitives.ReadUInt16LittleEndian(payload), BinaryPrimitives.ReadUInt32LittleEndian(payload[2..]));

            return;
        }

        if (payload.Length < DATA_HEADER_SIZE)
            return;

        ushort streamId = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(payload[2..]);
        byte flags = payload[6];
        uint number = BinaryPrimitives.ReadUInt32LittleEndian(payload[7..]);
        ReadOnlySpan<byte> fragment = payload[DATA_HEADER_SIZE..];

        Sender state = GetSender(sender);
        IncomingStream? stream = state.Stream;

        if (stream == null || IsLaterStream(streamId, stream.Id))
        {
            stream = new IncomingStream(streamId);
            state.Stream = stream;
        }
        else if (streamId != stream.Id)
        {
            // A packet of a stream that the sender has closed
            return;
        }

        var completeMessages = new List<(uint Number, LobbyMessage Message)>();

        if (sequence == stream.NextSequence)
        {
            Accept(stream, flags, number, fragment, completeMessages);

            while (stream.OutOfOrder.TryGetValue(stream.NextSequence, out var next))
            {
                stream.OutOfOrder.Remove(stream.NextSequence);
                Accept(stream, next.Flags, next.Number, next.Fragment, completeMessages);
            }
        }
        else if (sequence > stream.NextSequence && sequence - stream.NextSequence <= MAX_OUT_OF_ORDER_PACKETS)
        {
            stream.OutOfOrder[sequence] = (flags, number, fragment.ToArray());
        }

        SendAck(sender, streamId, stream.NextSequence);

        foreach ((uint messageNumber, LobbyMessage message) in completeMessages)
        {
            // Handling a message can make the lobby forget the sender, or everyone
            if (!senders.TryGetValue(sender, out Sender? current) || current != state)
                return;

            if (state.TryHandle(message.Kind, messageNumber))
                MessageReceived?.Invoke(sender, message);
        }
    }

    /// <summary>Forgets a player who left the lobby.</summary>
    public void RemovePlayer(string playerName)
    {
        if (peers.TryGetValue(playerName, out Peer? peer))
        {
            if (peer.Stream != null)
                CloseStream(peer, sendOverIrc: false);

            peers.Remove(playerName);
        }

        senders.Remove(playerName);
    }

    /// <summary>Forgets everyone for a new lobby.</summary>
    public void Reset()
    {
        peers.Clear();
        senders.Clear();
        sentMessages.Clear();
    }

    private static List<byte[]> SplitIntoFragments(byte[] bytes)
    {
        var fragments = new List<byte[]>();
        int start = 0;

        do
        {
            int end = Math.Min(bytes.Length, start + MAX_FRAGMENT_BYTES);
            fragments.Add(bytes.AsSpan(start, end - start).ToArray());
            start = end;
        }
        while (start < bytes.Length);

        return fragments;
    }

    /// <summary>Whether stream id <paramref name="a"/> was given out after <paramref name="b"/>, allowing for the ids wrapping around.</summary>
    private static bool IsLaterStream(ushort a, ushort b)
    {
        int difference = unchecked((ushort)(a - b));
        return difference > 0 && difference < 0x8000;
    }

    private void OpenStream(Peer peer, long nowMs)
    {
        var stream = new OutgoingStream(nextStreamId);
        nextStreamId = unchecked((ushort)(nextStreamId + 1));
        peer.Stream = stream;

        // Something for the player to acknowledge, so the link can be used on its own from then on
        QueuePacket(peer, stream, FLAG_START, 0, [], null, nowMs);

        // What may still be on its way to the player over IRC, so nothing sent over the link
        // after it can arrive first
        foreach (SentMessage sentMessage in sentMessages)
        {
            if (sentMessage.SentOverIrc)
                QueueMessage(peer, stream, sentMessage, nowMs);
        }
    }

    /// <param name="sendOverIrc">Whether the messages the player hasn't acknowledged go to IRC. Not if the player left.</param>
    private void CloseStream(Peer peer, bool sendOverIrc)
    {
        List<SentMessage> unacknowledged = peer.Stream!.Unacknowledged
            .Where(packet => packet.Completes != null)
            .Select(packet => packet.Completes!)
            .ToList();

        peer.Stream = null;

        foreach (SentMessage sentMessage in unacknowledged)
            sentMessage.PendingStreams--;

        if (!sendOverIrc)
            return;

        foreach (SentMessage sentMessage in unacknowledged)
            SendOverIrc(sentMessage);
    }

    /// <summary>
    /// Sends a message to the IRC channel, after every earlier message that some player has not
    /// acknowledged yet and that didn't go to IRC. Such a message may turn out to need IRC later,
    /// and would then be behind this one.
    /// </summary>
    private void SendOverIrc(SentMessage target)
    {
        if (target.SentOverIrc)
            return;

        foreach (SentMessage sentMessage in sentMessages)
        {
            if (sentMessage.Index > target.Index)
                break;

            if (sentMessage.SentOverIrc || (sentMessage != target && sentMessage.PendingStreams == 0))
                continue;

            sentMessage.SentOverIrc = true;
            transport.SendIrcMessage(sentMessage.Message, sentMessage.Number);
        }
    }

    /// <summary>
    /// Drops the sent messages that every player has acknowledged, or that IRC has had time to
    /// deliver.
    /// </summary>
    private void ForgetDeliveredMessages(long nowMs)
    {
        foreach (SentMessage sentMessage in sentMessages)
        {
            if (sentMessage.SentOverIrc && sentMessage.LeftIrcQueueAtMs < 0 && !transport.IsIrcMessageQueued(sentMessage.Message))
                sentMessage.LeftIrcQueueAtMs = nowMs;
        }

        sentMessages.RemoveAll(sentMessage => sentMessage.PendingStreams == 0 &&
            (!sentMessage.SentOverIrc || (sentMessage.LeftIrcQueueAtMs >= 0 && nowMs - sentMessage.LeftIrcQueueAtMs >= IRC_TRANSIT_MS)));
    }

    private void QueueMessage(Peer peer, OutgoingStream stream, SentMessage sentMessage, long nowMs)
    {
        List<byte[]> fragments = sentMessage.Fragments;
        byte kindFlags = sentMessage.Message.Kind == LobbyMessageKind.Chat ? FLAG_CHAT : (byte)0;

        sentMessage.PendingStreams++;

        for (int i = 0; i < fragments.Count; i++)
        {
            bool last = i == fragments.Count - 1;
            byte flags = (byte)(kindFlags | (last ? FLAG_LAST_FRAGMENT : 0));

            QueuePacket(peer, stream, flags, sentMessage.Number, fragments[i], last ? sentMessage : null, nowMs);
        }
    }

    private void QueuePacket(Peer peer, OutgoingStream stream, byte flags, uint number, byte[] fragment, SentMessage? completes, long nowMs)
    {
        byte[] bytes = new byte[DATA_HEADER_SIZE + fragment.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, stream.Id);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2), stream.NextSequence);
        bytes[6] = flags;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(7), number);
        fragment.CopyTo(bytes, DATA_HEADER_SIZE);

        stream.Unacknowledged.Add(new OutgoingPacket(stream.NextSequence, bytes, completes, nowMs));
        stream.NextSequence++;
        transport.SendPacket(peer.Name, LobbyPacketKind.Data, bytes);
    }

    private void SendDuePackets(Peer peer, long nowMs)
    {
        foreach (OutgoingPacket packet in peer.Stream!.Unacknowledged)
        {
            if (nowMs < packet.NextSendMs)
                continue;

            transport.SendPacket(peer.Name, LobbyPacketKind.Data, packet.Bytes);
            packet.RetryMs *= 2;
            packet.NextSendMs = nowMs + packet.RetryMs;
        }
    }

    private void HandleAck(string sender, ushort streamId, uint nextSequence)
    {
        if (!peers.TryGetValue(sender, out Peer? peer) || peer.Stream == null || peer.Stream.Id != streamId)
            return;

        OutgoingStream stream = peer.Stream;
        int acknowledgedCount = 0;

        while (acknowledgedCount < stream.Unacknowledged.Count && stream.Unacknowledged[acknowledgedCount].Sequence < nextSequence)
        {
            SentMessage? completes = stream.Unacknowledged[acknowledgedCount].Completes;

            if (completes != null)
                completes.PendingStreams--;

            acknowledgedCount++;
        }

        stream.Unacknowledged.RemoveRange(0, acknowledgedCount);
        stream.Acknowledged = true;
    }

    private void SendAck(string sender, ushort streamId, uint nextSequence)
    {
        byte[] ack = new byte[ACK_SIZE];
        BinaryPrimitives.WriteUInt16LittleEndian(ack, streamId);
        BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(2), nextSequence);
        transport.SendPacket(sender, LobbyPacketKind.Ack, ack);
    }

    private static void Accept(IncomingStream stream, byte flags, uint number, ReadOnlySpan<byte> fragment,
        List<(uint Number, LobbyMessage Message)> completeMessages)
    {
        stream.NextSequence++;

        if ((flags & FLAG_START) != 0)
            return;

        if (stream.Partial.Count + fragment.Length > MAX_MESSAGE_BYTES)
            stream.Oversized = true;

        if (stream.Oversized)
            stream.Partial.Clear();
        else
            stream.Partial.AddRange(fragment.ToArray());

        if ((flags & FLAG_LAST_FRAGMENT) == 0)
            return;

        var kind = (flags & FLAG_CHAT) != 0 ? LobbyMessageKind.Chat : LobbyMessageKind.Command;

        if (!stream.Oversized)
            completeMessages.Add((number, new LobbyMessage(kind, Encoding.UTF8.GetString(stream.Partial.ToArray()))));

        stream.Partial.Clear();
        stream.Oversized = false;
    }

    private Sender GetSender(string name)
    {
        if (!senders.TryGetValue(name, out Sender? sender))
        {
            sender = new Sender();
            senders.Add(name, sender);
        }

        return sender;
    }

    /// <summary>Another player, as someone this player sends lobby messages to.</summary>
    private sealed class Peer(string name)
    {
        public string Name { get; } = name;

        /// <summary>The stream of packets to the player over their link. Null while the link isn't ready.</summary>
        public OutgoingStream? Stream { get; set; }

        public long StreamAllowedAtMs { get; set; }
    }

    private sealed class OutgoingStream(ushort id)
    {
        public ushort Id { get; } = id;

        public uint NextSequence { get; set; }

        /// <summary>Whether the player has acknowledged a packet of the stream, which shows they get its packets.</summary>
        public bool Acknowledged { get; set; }

        /// <summary>The packets the player hasn't acknowledged, in the order of their sequence numbers.</summary>
        public List<OutgoingPacket> Unacknowledged { get; } = new();
    }

    private sealed class OutgoingPacket(uint sequence, byte[] bytes, SentMessage? completes, long nowMs)
    {
        public uint Sequence { get; } = sequence;

        public byte[] Bytes { get; } = bytes;

        /// <summary>The message this packet has the last fragment of, if any.</summary>
        public SentMessage? Completes { get; } = completes;

        public long FirstSentMs { get; } = nowMs;

        public long NextSendMs { get; set; } = nowMs + FIRST_RETRY_MS;

        public long RetryMs { get; set; } = FIRST_RETRY_MS;
    }

    private sealed class SentMessage(ulong index, LobbyMessage message, uint number, List<byte[]> fragments)
    {
        /// <summary>The message's place among all the messages this player has sent.</summary>
        public ulong Index { get; } = index;

        public LobbyMessage Message { get; } = message;

        public uint Number { get; } = number;

        /// <summary>The message as it goes over a link.</summary>
        public List<byte[]> Fragments { get; } = fragments;

        /// <summary>How many players' streams carry the message without having acknowledged all of it.</summary>
        public int PendingStreams { get; set; }

        public bool SentOverIrc { get; set; }

        /// <summary>When the message was found gone from the IRC send queue. Negative while it is still there.</summary>
        public long LeftIrcQueueAtMs { get; set; } = -1;
    }

    /// <summary>Another player, as someone this player gets lobby messages from.</summary>
    private sealed class Sender
    {
        private readonly uint[] lastHandledNumbers = new uint[kindCount];

        /// <summary>The latest stream of packets from the player.</summary>
        public IncomingStream? Stream { get; set; }

        /// <summary>
        /// Whether a message with this number is new, and so to be handled; it then counts as
        /// handled. The first number seen from a player can be any: they may have sent messages
        /// before this player joined.
        /// </summary>
        public bool TryHandle(LobbyMessageKind kind, uint number)
        {
            if (number <= lastHandledNumbers[(int)kind])
                return false;

            lastHandledNumbers[(int)kind] = number;
            return true;
        }
    }

    private sealed class IncomingStream(ushort id)
    {
        public ushort Id { get; } = id;

        public uint NextSequence { get; set; }

        public Dictionary<uint, (byte Flags, uint Number, byte[] Fragment)> OutOfOrder { get; } = new();

        public List<byte> Partial { get; } = new();

        /// <summary>Whether the message being put together is over <see cref="MAX_MESSAGE_BYTES"/> and dropped.</summary>
        public bool Oversized { get; set; }
    }
}
