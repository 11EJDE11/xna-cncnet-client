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
    /// <summary>A fragment of a lobby message, or the end of the sender's messages over the links.</summary>
    Data,

    /// <summary>Acknowledges every data packet before a sequence number.</summary>
    Ack
}

/// <summary>The kinds of lobby message.</summary>
public enum LobbyMessageKind
{
    /// <summary>A command: what goes to the IRC channel as a CTCP message.</summary>
    Command,

    /// <summary>A chat message: what goes to the IRC channel as a normal message, with its IRC formatting.</summary>
    Chat
}

/// <summary>A lobby message to send or that was received.</summary>
/// <remarks>
/// The lobby can derive from it to keep its own data with a message that arrived over IRC: the router
/// hands the same object back when it releases a held message.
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
    /// Sends a message to the lobby's IRC channel, after every lobby message already waiting to be
    /// sent there.
    /// </summary>
    void SendIrcMessage(string message);
}

/// <summary>
/// Sends a game lobby's messages to the other players over their links instead of the IRC channel
/// while every player in the lobby can be reached that way, and puts each player's messages back in
/// the order they were sent, whichever way they came.
/// </summary>
/// <remarks>
/// <para>Each player sends their lobby messages either all over IRC or all over the links. A player
/// moves to the links when every other player's link is up, and back to IRC as soon as one isn't
/// (someone joined, or a link failed).</para>
///
/// <para>Moving to the links, the player sends <see cref="SWITCH_COMMAND"/> with a new epoch number
/// over IRC, after their earlier IRC messages. A receiver holds the player's link messages of that
/// epoch until the switch message arrives, so none of them is handled before an older IRC message.
/// Moving back to IRC, the player sends an end packet over each link that is still up. A receiver
/// holds the player's IRC messages until the end packet arrives, or until the link has been down for
/// <see cref="LINK_DOWN_FALLBACK_MS"/>.</para>
///
/// <para>Over a link, a message is split into fragments of at most <see cref="MAX_FRAGMENT_BYTES"/>
/// bytes, each a data packet with a sequence number. The receiver acknowledges every data packet with
/// the next sequence number it expects, and the sender sends unacknowledged packets again with an
/// increasing delay.</para>
///
/// <para>Data packet: epoch (u16), sequence number (u32), flags (u8), fragment (UTF-8). The flags say
/// whether the fragment is a message's last, whether the message is chat, and whether the packet ends
/// the sender's messages over the links. Acknowledgement: epoch (u16), next expected sequence number
/// (u32). Little-endian.</para>
///
/// <para>Not thread-safe: call every method from the same thread.</para>
/// </remarks>
public sealed class LobbyMessageRouter
{
    /// <summary>The IRC message that moves its sender's lobby messages to the links: <c>LV3 epoch</c>.</summary>
    public const string SWITCH_COMMAND = "LV3";

    /// <summary>The longest fragment of a message in one data packet, in bytes. Some tunnels drop packets over 1024 bytes.</summary>
    public const int MAX_FRAGMENT_BYTES = 800;

    /// <summary>How long a sender's link may be down before its held IRC messages are handled without the end packet.</summary>
    public const long LINK_DOWN_FALLBACK_MS = 3000;

    private const byte FLAG_LAST_FRAGMENT = 0x01;
    private const byte FLAG_END = 0x02;
    private const byte FLAG_CHAT = 0x04;

    private const int DATA_HEADER_SIZE = 7;
    private const int ACK_SIZE = 6;

    private const long FIRST_RETRY_MS = 300;
    private const long MAX_RETRY_MS = 2000;

    /// <summary>The most packets and messages held for one sender, which bounds what a sender can make us store.</summary>
    private const int MAX_HELD_PER_SENDER = 1024;

    /// <summary>The most ended epochs remembered per sender, to acknowledge their packets sent again.</summary>
    private const int MAX_FINISHED_EPOCHS = 16;

    private readonly ILobbyLinkTransport transport;

    private readonly Dictionary<string, OutgoingStream> outgoingStreams = new(StringComparer.Ordinal);
    private readonly List<OutgoingStream> endingStreams = new();
    private readonly Dictionary<string, SenderState> senders = new(StringComparer.Ordinal);

    private ushort epoch;

    public LobbyMessageRouter(ILobbyLinkTransport transport)
    {
        this.transport = transport;
    }

    /// <summary>
    /// Raised with the sender's name and the message for each lobby message to handle that the router
    /// held: one that came over a link, or an IRC message that waited for the sender's link messages.
    /// </summary>
    public event Action<string, LobbyMessage>? MessageReceived;

    /// <summary>
    /// Raised when this player's lobby messages go back to IRC because a player's link went down,
    /// so messages sent to that player over it may not have arrived. Not raised when a player joins.
    /// </summary>
    public event Action? LinkLost;

    /// <summary>Whether this player's lobby messages currently go over the links.</summary>
    public bool UsesLinks { get; private set; }

    /// <summary>
    /// Moves this player's lobby messages to the links or back to IRC, as the players and their
    /// links require. Call it regularly.
    /// </summary>
    /// <param name="peers">The other players in the lobby.</param>
    /// <param name="isReachable">Whether a player's link can carry lobby messages.</param>
    public void UpdateRoute(IReadOnlyCollection<string> peers, Func<string, bool> isReachable, long nowMs)
    {
        if (!UsesLinks)
        {
            if (peers.Count == 0 || !peers.All(isReachable))
                return;

            epoch = unchecked((ushort)(epoch + 1));
            UsesLinks = true;

            foreach (string peer in peers)
                outgoingStreams[peer] = new OutgoingStream(peer, epoch);

            transport.SendIrcMessage(SWITCH_COMMAND + " " + epoch.ToString(CultureInfo.InvariantCulture));
            return;
        }

        foreach (string departed in outgoingStreams.Keys.Where(peer => !peers.Contains(peer)).ToList())
            outgoingStreams.Remove(departed);

        bool linkLost = outgoingStreams.Keys.Any(peer => !isReachable(peer));
        bool peerJoined = peers.Any(peer => !outgoingStreams.ContainsKey(peer));

        if (!linkLost && !peerJoined)
            return;

        UsesLinks = false;

        foreach (OutgoingStream stream in outgoingStreams.Values)
        {
            if (!isReachable(stream.Peer))
                continue;

            QueueDataPacket(stream, FLAG_END, [], nowMs);
            endingStreams.Add(stream);
        }

        outgoingStreams.Clear();

        if (linkLost)
            LinkLost?.Invoke();
    }

    /// <summary>
    /// Sends a lobby message to every other player over their links, if this player's lobby messages
    /// go that way. Returns false if they don't; send the message over IRC then.
    /// </summary>
    public bool TrySend(LobbyMessage message, long nowMs)
    {
        if (!UsesLinks)
            return false;

        byte[] bytes = Encoding.UTF8.GetBytes(message.Text);
        List<byte[]> fragments = SplitIntoFragments(bytes);
        byte kindFlags = message.Kind == LobbyMessageKind.Chat ? FLAG_CHAT : (byte)0;

        foreach (OutgoingStream stream in outgoingStreams.Values)
        {
            for (int i = 0; i < fragments.Count; i++)
            {
                byte flags = (byte)(kindFlags | (i == fragments.Count - 1 ? FLAG_LAST_FRAGMENT : 0));
                QueueDataPacket(stream, flags, fragments[i], nowMs);
            }
        }

        return true;
    }

    /// <summary>
    /// Handles a lobby message that arrived over IRC. Returns true if the lobby should handle it now,
    /// false if the router took it: a switch message, or a message held until the sender's link
    /// messages before it are handled (<see cref="MessageReceived"/> gives the same object back later).
    /// </summary>
    /// <param name="carriedOverLinks">
    /// Whether the message is one the sender would send over the links when they could. Messages that
    /// always go over IRC are never held.
    /// </param>
    public bool OnIrcMessage(string sender, LobbyMessage message, bool carriedOverLinks)
    {
        if (TryParseSwitch(message, out ushort switchEpoch))
        {
            SenderState state = GetSenderState(sender);

            if (state.UsesLinks)
                HoldIrcMessage(state, message);
            else
                SwitchToLinks(sender, state, switchEpoch);

            return false;
        }

        if (!carriedOverLinks || !senders.TryGetValue(sender, out SenderState? senderState) || !senderState.UsesLinks)
            return true;

        HoldIrcMessage(senderState, message);
        return false;
    }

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

        ushort packetEpoch = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(payload[2..]);
        byte flags = payload[6];
        byte[] fragment = payload[DATA_HEADER_SIZE..].ToArray();

        SenderState state = GetSenderState(sender);

        // A packet sent again after its stream ended, its acknowledgement having been lost
        if (state.FinishedEpochs.TryGetValue(packetEpoch, out uint finalSequence))
        {
            SendAck(sender, packetEpoch, finalSequence);
            return;
        }

        if (!state.Streams.TryGetValue(packetEpoch, out IncomingStream? stream))
        {
            if (state.Streams.Count >= MAX_HELD_PER_SENDER)
                return;

            stream = new IncomingStream();
            state.Streams.Add(packetEpoch, stream);
        }

        if (!stream.Ended && sequence > stream.NextSequence)
        {
            if (stream.OutOfOrder.Count < MAX_HELD_PER_SENDER)
                stream.OutOfOrder[sequence] = (flags, fragment);
        }
        else if (!stream.Ended && sequence == stream.NextSequence)
        {
            Accept(stream, flags, fragment);

            while (!stream.Ended && stream.OutOfOrder.TryGetValue(stream.NextSequence, out var next))
            {
                stream.OutOfOrder.Remove(stream.NextSequence);
                Accept(stream, next.Flags, next.Fragment);
            }
        }

        SendAck(sender, packetEpoch, stream.NextSequence);
        Deliver(sender);
    }

    /// <summary>
    /// Sends unacknowledged data packets again, and stops waiting for the link messages of a sender
    /// whose link has been down for <see cref="LINK_DOWN_FALLBACK_MS"/>. Call it regularly.
    /// </summary>
    public void Tick(long nowMs, Func<string, bool> isReachable)
    {
        foreach (OutgoingStream stream in outgoingStreams.Values.Concat(endingStreams))
        {
            foreach (OutgoingPacket packet in stream.Unacknowledged)
            {
                if (nowMs < packet.NextSendMs)
                    continue;

                transport.SendPacket(stream.Peer, LobbyPacketKind.Data, packet.Bytes);
                packet.RetryMs = Math.Min(packet.RetryMs * 2, MAX_RETRY_MS);
                packet.NextSendMs = nowMs + packet.RetryMs;
            }
        }

        endingStreams.RemoveAll(stream => stream.Unacknowledged.Count == 0 || !isReachable(stream.Peer));

        foreach (KeyValuePair<string, SenderState> entry in senders.ToList())
        {
            string sender = entry.Key;
            SenderState state = entry.Value;

            if (!state.UsesLinks || isReachable(sender))
            {
                state.UnreachableSinceMs = -1;
                continue;
            }

            if (state.UnreachableSinceMs < 0)
            {
                state.UnreachableSinceMs = nowMs;
                continue;
            }

            if (nowMs - state.UnreachableSinceMs >= LINK_DOWN_FALLBACK_MS)
                SwitchToIrc(sender, state);
        }
    }

    /// <summary>Forgets a player who left the lobby.</summary>
    public void RemovePlayer(string playerName)
    {
        outgoingStreams.Remove(playerName);
        endingStreams.RemoveAll(stream => stream.Peer == playerName);
        senders.Remove(playerName);
    }

    /// <summary>Forgets everything for a new lobby. This player's lobby messages go over IRC again.</summary>
    public void Reset()
    {
        UsesLinks = false;
        outgoingStreams.Clear();
        endingStreams.Clear();
        senders.Clear();
    }

    private static bool TryParseSwitch(LobbyMessage message, out ushort switchEpoch)
    {
        switchEpoch = 0;

        if (message.Kind != LobbyMessageKind.Command || !message.Text.StartsWith(SWITCH_COMMAND + " ", StringComparison.Ordinal))
            return false;

        return ushort.TryParse(message.Text.Substring(SWITCH_COMMAND.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out switchEpoch);
    }

    private static List<byte[]> SplitIntoFragments(byte[] bytes)
    {
        var fragments = new List<byte[]>();
        int start = 0;

        do
        {
            int end = Math.Min(bytes.Length, start + MAX_FRAGMENT_BYTES);

            // Keep each UTF-8 character in one fragment: back off from a continuation byte.
            while (end < bytes.Length && end > start + 1 && (bytes[end] & 0xC0) == 0x80)
                end--;

            fragments.Add(bytes.AsSpan(start, end - start).ToArray());
            start = end;
        }
        while (start < bytes.Length);

        return fragments;
    }

    private void QueueDataPacket(OutgoingStream stream, byte flags, byte[] fragment, long nowMs)
    {
        byte[] bytes = new byte[DATA_HEADER_SIZE + fragment.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, stream.Epoch);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2), stream.NextSequence);
        bytes[6] = flags;
        fragment.CopyTo(bytes, DATA_HEADER_SIZE);

        stream.NextSequence++;
        stream.Unacknowledged.Add(new OutgoingPacket(stream.NextSequence - 1, bytes, nowMs + FIRST_RETRY_MS, FIRST_RETRY_MS));
        transport.SendPacket(stream.Peer, LobbyPacketKind.Data, bytes);
    }

    private void HandleAck(string sender, ushort ackEpoch, uint nextSequence)
    {
        foreach (OutgoingStream stream in outgoingStreams.Values.Concat(endingStreams))
        {
            if (stream.Peer == sender && stream.Epoch == ackEpoch)
                stream.Unacknowledged.RemoveAll(packet => packet.Sequence < nextSequence);
        }
    }

    private void SendAck(string sender, ushort ackEpoch, uint nextSequence)
    {
        byte[] ack = new byte[ACK_SIZE];
        BinaryPrimitives.WriteUInt16LittleEndian(ack, ackEpoch);
        BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(2), nextSequence);
        transport.SendPacket(sender, LobbyPacketKind.Ack, ack);
    }

    private static void Accept(IncomingStream stream, byte flags, byte[] fragment)
    {
        stream.NextSequence++;

        if ((flags & FLAG_END) != 0)
        {
            stream.Ended = true;
            return;
        }

        stream.Partial.AddRange(fragment);

        if ((flags & FLAG_LAST_FRAGMENT) == 0)
            return;

        var kind = (flags & FLAG_CHAT) != 0 ? LobbyMessageKind.Chat : LobbyMessageKind.Command;

        if (stream.Complete.Count < MAX_HELD_PER_SENDER)
            stream.Complete.Enqueue(new LobbyMessage(kind, Encoding.UTF8.GetString(stream.Partial.ToArray())));

        stream.Partial.Clear();
    }

    private SenderState GetSenderState(string sender)
    {
        if (!senders.TryGetValue(sender, out SenderState? state))
        {
            state = new SenderState();
            senders.Add(sender, state);
        }

        return state;
    }

    private static void HoldIrcMessage(SenderState state, LobbyMessage message)
    {
        if (state.HeldIrcMessages.Count < MAX_HELD_PER_SENDER)
            state.HeldIrcMessages.Add(message);
    }

    private void SwitchToLinks(string sender, SenderState state, ushort switchEpoch)
    {
        state.UsesLinks = true;
        state.LinksEpoch = switchEpoch;
        state.UnreachableSinceMs = -1;
        state.FinishedEpochs.Remove(switchEpoch);

        // Streams of earlier epochs that never ended belong to link messages that never arrived.
        // A later epoch's packets can already be here if IRC is slow; keep those.
        foreach (ushort oldEpoch in state.Streams.Keys.Where(e => IsEarlierEpoch(e, switchEpoch)).ToList())
            state.Streams.Remove(oldEpoch);

        Deliver(sender);
    }

    /// <summary>
    /// Hands the sender's link messages of the announced epoch to the lobby, then, once the end
    /// packet is reached, their held IRC messages.
    /// </summary>
    private void Deliver(string sender)
    {
        while (senders.TryGetValue(sender, out SenderState? state) && state.UsesLinks &&
            state.Streams.TryGetValue(state.LinksEpoch, out IncomingStream? stream))
        {
            if (stream.Complete.Count > 0)
            {
                MessageReceived?.Invoke(sender, stream.Complete.Dequeue());
                continue;
            }

            if (!stream.Ended)
                return;

            SwitchToIrc(sender, state);
            return;
        }
    }

    /// <summary>Whether epoch <paramref name="a"/> came before <paramref name="b"/>, allowing for the numbers wrapping around.</summary>
    private static bool IsEarlierEpoch(ushort a, ushort b)
    {
        int difference = unchecked((ushort)(b - a));
        return difference > 0 && difference < 0x8000;
    }

    private void SwitchToIrc(string sender, SenderState state)
    {
        // The messages that arrived complete came before any held IRC message.
        if (state.Streams.TryGetValue(state.LinksEpoch, out IncomingStream? stream))
        {
            while (stream.Complete.Count > 0 && senders.ContainsKey(sender))
                MessageReceived?.Invoke(sender, stream.Complete.Dequeue());

            state.Streams.Remove(state.LinksEpoch);

            if (state.FinishedEpochs.Count >= MAX_FINISHED_EPOCHS)
                state.FinishedEpochs.Clear();

            state.FinishedEpochs[state.LinksEpoch] = stream.NextSequence;
        }

        state.UsesLinks = false;
        state.UnreachableSinceMs = -1;

        List<LobbyMessage> held = new(state.HeldIrcMessages);
        state.HeldIrcMessages.Clear();

        // A held switch message makes the sender use the links again, and holds what follows it.
        foreach (LobbyMessage message in held)
        {
            if (!senders.ContainsKey(sender))
                return;

            if (OnIrcMessage(sender, message, carriedOverLinks: true))
                MessageReceived?.Invoke(sender, message);
        }
    }

    private sealed class OutgoingStream(string peer, ushort epoch)
    {
        public string Peer { get; } = peer;

        public ushort Epoch { get; } = epoch;

        public uint NextSequence { get; set; }

        public List<OutgoingPacket> Unacknowledged { get; } = new();
    }

    private sealed class OutgoingPacket(uint sequence, byte[] bytes, long nextSendMs, long retryMs)
    {
        public uint Sequence { get; } = sequence;

        public byte[] Bytes { get; } = bytes;

        public long NextSendMs { get; set; } = nextSendMs;

        public long RetryMs { get; set; } = retryMs;
    }

    private sealed class IncomingStream
    {
        public uint NextSequence { get; set; }

        public bool Ended { get; set; }

        public Dictionary<uint, (byte Flags, byte[] Fragment)> OutOfOrder { get; } = new();

        public List<byte> Partial { get; } = new();

        public Queue<LobbyMessage> Complete { get; } = new();
    }

    private sealed class SenderState
    {
        public bool UsesLinks { get; set; }

        public ushort LinksEpoch { get; set; }

        public long UnreachableSinceMs { get; set; } = -1;

        public Dictionary<ushort, IncomingStream> Streams { get; } = new();

        /// <summary>The epochs whose streams have ended, with the sequence number after their last packet.</summary>
        public Dictionary<ushort, uint> FinishedEpochs { get; } = new();

        public List<LobbyMessage> HeldIrcMessages { get; } = new();
    }
}
