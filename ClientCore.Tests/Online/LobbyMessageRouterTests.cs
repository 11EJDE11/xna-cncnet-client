using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using ClientCore.Online;

using Xunit;

namespace ClientCore.Tests.Online;

public class LobbyMessageRouterTests
{
    /// <summary>
    /// Two players' routers with what they send held until the test delivers it, so the test picks
    /// the order things arrive in and what gets lost.
    /// </summary>
    private sealed class Lobby
    {
        public Lobby()
        {
            A = new Endpoint("A", this);
            B = new Endpoint("B", this);
        }

        public Endpoint A { get; }

        public Endpoint B { get; }

        public long Now { get; set; }

        public bool Reachable { get; set; } = true;

        public Endpoint Other(Endpoint endpoint) => endpoint == A ? B : A;
    }

    private sealed class Endpoint : ILobbyLinkTransport
    {
        private readonly Lobby lobby;

        public Endpoint(string name, Lobby lobby)
        {
            Name = name;
            this.lobby = lobby;
            Router = new LobbyMessageRouter(this);
            Router.MessageReceived += (sender, message) => Handled.Add(sender + ":" + Describe(message));
            Router.LinkLost += () => LinkLostCount++;
        }

        public string Name { get; }

        public LobbyMessageRouter Router { get; }

        /// <summary>The lobby messages this player handled, as "sender:message", chat as "sender:[chat] message".</summary>
        public List<string> Handled { get; } = new();

        public int LinkLostCount { get; private set; }

        /// <summary>Packets sent to the other player, not yet delivered.</summary>
        public List<(LobbyPacketKind Kind, byte[] Payload)> Packets { get; } = new();

        /// <summary>IRC messages sent to the channel, not yet delivered.</summary>
        public List<LobbyMessage> Irc { get; } = new();

        public bool SendPacket(string playerName, LobbyPacketKind kind, byte[] payload)
        {
            Packets.Add((kind, payload));
            return true;
        }

        public void SendIrcMessage(string message) => Irc.Add(new LobbyMessage(LobbyMessageKind.Command, message));

        /// <summary>Sends a lobby command the way the lobby does: over the links if it can, otherwise over IRC.</summary>
        public void Send(string message) => Send(new LobbyMessage(LobbyMessageKind.Command, message));

        /// <summary>Sends a chat message the way the lobby does.</summary>
        public void SendChat(string message) => Send(new LobbyMessage(LobbyMessageKind.Chat, message));

        private void Send(LobbyMessage message)
        {
            if (!Router.TrySend(message, lobby.Now))
                Irc.Add(message);
        }

        private static string Describe(LobbyMessage message)
            => message.Kind == LobbyMessageKind.Chat ? "[chat] " + message.Text : message.Text;

        public void UpdateRoute(params string[] peers) => Router.UpdateRoute(peers, _ => lobby.Reachable, lobby.Now);

        /// <summary>Delivers this player's packets to the other player, optionally only some of them.</summary>
        public void DeliverPackets(Func<int, bool> keep = null, bool reverse = false)
        {
            var packets = Packets.ToList();
            Packets.Clear();

            if (reverse)
                packets.Reverse();

            Endpoint other = lobby.Other(this);
            for (int i = 0; i < packets.Count; i++)
            {
                if (keep == null || keep(i))
                    other.Router.OnPacket(Name, packets[i].Kind, packets[i].Payload, lobby.Now);
            }
        }

        /// <summary>Delivers this player's IRC messages to the other player as the lobby does.</summary>
        public void DeliverIrc()
        {
            var messages = Irc.ToList();
            Irc.Clear();

            Endpoint other = lobby.Other(this);
            foreach (LobbyMessage message in messages)
            {
                bool carriedOverLinks = !message.Text.StartsWith("NEG", StringComparison.Ordinal);
                if (other.Router.OnIrcMessage(Name, message, carriedOverLinks))
                    other.Handled.Add(Name + ":" + Describe(message));
            }
        }

        /// <summary>Delivers packets both ways until there are none left.</summary>
        public void Settle()
        {
            Endpoint other = lobby.Other(this);
            for (int i = 0; i < 20 && (Packets.Count > 0 || other.Packets.Count > 0); i++)
            {
                DeliverPackets();
                other.DeliverPackets();
            }
        }
    }

    [Fact]
    public void MessagesGoOverIrcUntilEveryPlayerIsReachable()
    {
        var lobby = new Lobby { Reachable = false };

        lobby.A.UpdateRoute("B");
        lobby.A.Send("PO 1");
        lobby.A.DeliverIrc();

        Assert.False(lobby.A.Router.UsesLinks);
        Assert.Empty(lobby.A.Packets);
        Assert.Equal(["A:PO 1"], lobby.B.Handled);
    }

    [Fact]
    public void LinkMessagesWaitForTheSwitchMessage()
    {
        var lobby = new Lobby();

        lobby.A.Send("PO 1");
        lobby.A.UpdateRoute("B");
        lobby.A.Send("PO 2");
        Assert.True(lobby.A.Router.UsesLinks);

        // The link message arrives first, but PO 1 (IRC) was sent before it
        lobby.A.Settle();
        Assert.Empty(lobby.B.Handled);

        lobby.A.DeliverIrc();
        Assert.Equal(["A:PO 1", "A:PO 2"], lobby.B.Handled);
    }

    [Fact]
    public void LongMessagesArriveWhole()
    {
        var lobby = new Lobby();
        lobby.A.UpdateRoute("B");
        lobby.A.DeliverIrc();

        string message = "PO " + string.Concat(Enumerable.Repeat("Ünïcødé 名前 ", 400));
        Assert.True(Encoding.UTF8.GetByteCount(message) > LobbyMessageRouter.MAX_FRAGMENT_BYTES * 3);

        lobby.A.Send(message);
        Assert.True(lobby.A.Packets.All(p => p.Payload.Length <= LobbyMessageRouter.MAX_FRAGMENT_BYTES + 7));

        lobby.A.Settle();
        Assert.Equal(["A:" + message], lobby.B.Handled);
    }

    [Fact]
    public void LostAndReorderedPacketsAreSentAgainAndHandledInOrder()
    {
        var lobby = new Lobby();
        lobby.A.UpdateRoute("B");
        lobby.A.DeliverIrc();

        for (int i = 1; i <= 5; i++)
            lobby.A.Send("PO " + i);

        // Packets 1 and 3 (0-based) are lost and the rest arrive backwards
        lobby.A.DeliverPackets(keep: i => i != 1 && i != 3, reverse: true);
        lobby.B.DeliverPackets();
        Assert.Equal(["A:PO 1"], lobby.B.Handled.Take(1));

        lobby.Now += 1000;
        lobby.A.Router.Tick(lobby.Now, _ => true);
        lobby.A.Settle();

        Assert.Equal(["A:PO 1", "A:PO 2", "A:PO 3", "A:PO 4", "A:PO 5"], lobby.B.Handled);

        // Everything is acknowledged: nothing is sent again
        lobby.Now += 10000;
        lobby.A.Router.Tick(lobby.Now, _ => true);
        Assert.Empty(lobby.A.Packets);
    }

    [Fact]
    public void DuplicatePacketsAreHandledOnce()
    {
        var lobby = new Lobby();
        lobby.A.UpdateRoute("B");
        lobby.A.DeliverIrc();

        lobby.A.Send("PO 1");
        var copy = lobby.A.Packets.ToList();
        lobby.A.DeliverPackets();
        lobby.A.Packets.AddRange(copy);
        lobby.A.DeliverPackets();

        Assert.Equal(["A:PO 1"], lobby.B.Handled);
    }

    [Fact]
    public void IrcMessagesAfterTheSwitchBackWaitForTheEndPacket()
    {
        var lobby = new Lobby();
        lobby.A.UpdateRoute("B");
        lobby.A.DeliverIrc();

        lobby.A.Send("PO 1");

        // Someone joins without a link: back to IRC
        lobby.A.Router.UpdateRoute(["B", "C"], peer => peer == "B", lobby.Now);
        Assert.False(lobby.A.Router.UsesLinks);
        Assert.Equal(0, lobby.A.LinkLostCount);

        lobby.A.Send("PO 2");

        // PO 2 over IRC arrives before PO 1 and the end packet
        lobby.A.DeliverIrc();
        Assert.Empty(lobby.B.Handled);

        lobby.A.Settle();
        Assert.Equal(["A:PO 1", "A:PO 2"], lobby.B.Handled);

        // Back on IRC: later messages are handled at once
        lobby.A.Send("PO 3");
        lobby.A.DeliverIrc();
        Assert.Equal(["A:PO 1", "A:PO 2", "A:PO 3"], lobby.B.Handled);
    }

    [Fact]
    public void HeldIrcMessagesAreHandledWhenTheLinkStaysDown()
    {
        var lobby = new Lobby();
        lobby.A.UpdateRoute("B");
        lobby.A.DeliverIrc();
        lobby.A.Send("PO 1");
        lobby.A.Settle();

        // The link fails; the end packet never arrives
        lobby.Reachable = false;
        lobby.A.UpdateRoute("B");
        Assert.Equal(1, lobby.A.LinkLostCount);
        lobby.A.Packets.Clear();

        lobby.A.Send("PO 2");
        lobby.A.DeliverIrc();
        Assert.Equal(["A:PO 1"], lobby.B.Handled);

        lobby.B.Router.Tick(lobby.Now, _ => false);
        lobby.Now += LobbyMessageRouter.LINK_DOWN_FALLBACK_MS - 1;
        lobby.B.Router.Tick(lobby.Now, _ => false);
        Assert.Equal(["A:PO 1"], lobby.B.Handled);

        lobby.Now += 1;
        lobby.B.Router.Tick(lobby.Now, _ => false);
        Assert.Equal(["A:PO 1", "A:PO 2"], lobby.B.Handled);
    }

    [Fact]
    public void MessagesThatAlwaysGoOverIrcAreNeverHeld()
    {
        var lobby = new Lobby();
        lobby.A.UpdateRoute("B");
        lobby.A.DeliverIrc();

        lobby.A.SendIrcMessage("NEGRPT x");
        lobby.A.DeliverIrc();

        Assert.Equal(["A:NEGRPT x"], lobby.B.Handled);
    }

    [Fact]
    public void ASecondSwitchWhileTheFirstEndIsInFlightKeepsTheOrder()
    {
        var lobby = new Lobby();
        lobby.A.UpdateRoute("B");
        lobby.A.DeliverIrc();
        lobby.A.Send("PO 1");

        // Off the links (someone joined) and straight back on (they left), all before B hears anything
        lobby.A.Router.UpdateRoute(["B", "C"], peer => peer == "B", lobby.Now);
        lobby.A.Send("PO 2");
        lobby.A.UpdateRoute("B");
        lobby.A.Send("PO 3");

        // IRC (PO 2, then the second switch) arrives first, then every packet backwards
        lobby.A.DeliverIrc();
        Assert.Empty(lobby.B.Handled);

        lobby.A.DeliverPackets(reverse: true);
        lobby.B.DeliverPackets();
        lobby.A.Settle();

        Assert.Equal(["A:PO 1", "A:PO 2", "A:PO 3"], lobby.B.Handled);
    }

    [Fact]
    public void APlayerWhoLeftIsForgotten()
    {
        var lobby = new Lobby();
        lobby.A.UpdateRoute("B");
        lobby.A.DeliverIrc();
        lobby.A.Send("PO 1");

        lobby.B.Router.RemovePlayer("A");
        lobby.A.Router.RemovePlayer("B");
        lobby.A.Packets.Clear();

        lobby.Now += 10000;
        lobby.A.Router.Tick(lobby.Now, _ => true);
        Assert.Empty(lobby.A.Packets);

        // Their IRC messages are no longer held
        lobby.A.SendIrcMessage("PO 2");
        lobby.A.DeliverIrc();
        Assert.Equal(["A:PO 2"], lobby.B.Handled);
    }

    [Fact]
    public void ChatKeepsItsOrderWithCommandsAcrossSwitches()
    {
        var lobby = new Lobby();

        lobby.A.SendChat("before");
        lobby.A.UpdateRoute("B");
        lobby.A.SendChat("over links");
        lobby.A.Send("R 1");
        lobby.A.Settle();

        // The links' messages wait for the switch message, which comes after the earlier IRC chat.
        Assert.Empty(lobby.B.Handled);

        lobby.A.DeliverIrc();
        Assert.Equal(["A:[chat] before", "A:[chat] over links", "A:R 1"], lobby.B.Handled);

        // A player joins: back to IRC. IRC chat that overtakes the end packet waits for it.
        lobby.A.SendChat("last over links");
        lobby.A.UpdateRoute("B", "C");
        lobby.A.SendChat("over IRC");
        lobby.A.DeliverIrc();

        Assert.Equal(3, lobby.B.Handled.Count);

        lobby.A.Settle();
        Assert.Equal(["A:[chat] before", "A:[chat] over links", "A:R 1", "A:[chat] last over links", "A:[chat] over IRC"], lobby.B.Handled);
    }

    [Fact]
    public void LongChatOverLinksStaysChat()
    {
        var lobby = new Lobby();

        lobby.A.UpdateRoute("B");
        lobby.A.DeliverIrc();

        string text = new string('x', LobbyMessageRouter.MAX_FRAGMENT_BYTES * 2 + 5);
        lobby.A.SendChat(text);
        lobby.A.Settle();

        Assert.Equal(["A:[chat] " + text], lobby.B.Handled);
    }
}
