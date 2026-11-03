#nullable enable
using System;

using ClientGUI.Templating;

using DTAClient.Domain.Multiplayer.CnCNet;
using DTAClient.Online;

using Microsoft.Xna.Framework.Graphics;

namespace DTAClient.DXGUI.Multiplayer;

/// <summary>
/// Where a lobby user currently is, as far as the lobby can tell from the games it lists.
/// </summary>
public enum PlayerLobbyStatus
{
    /// <summary>The user is in the chat lobby only.</summary>
    Lobby,

    /// <summary>The user is in a game room that has not started yet.</summary>
    InRoom,

    /// <summary>The user is in a game that is in progress.</summary>
    InGame
}

/// <summary>
/// Exposes the data of a CnCNet lobby user to player list item templates.
/// </summary>
public class ChannelUserFieldProvider : ItemFieldProvider<ChannelUser>
{
    private readonly GameCollection gameCollection;
    private readonly Texture2D adminIcon;
    private readonly Texture2D unknownGameIcon;
    private readonly Func<ChannelUser, PlayerLobbyStatus> statusResolver;

    /// <param name="gameCollection">The known games, for resolving a user's game icon.</param>
    /// <param name="adminIcon">The icon shown for channel operators.</param>
    /// <param name="unknownGameIcon">The icon shown when the user's game is not known.</param>
    /// <param name="statusResolver">Determines whether the user is in the lobby, a room or a game.</param>
    public ChannelUserFieldProvider(GameCollection gameCollection, Texture2D adminIcon, Texture2D unknownGameIcon,
        Func<ChannelUser, PlayerLobbyStatus> statusResolver)
    {
        this.gameCollection = gameCollection ?? throw new ArgumentNullException(nameof(gameCollection));
        this.adminIcon = adminIcon ?? throw new ArgumentNullException(nameof(adminIcon));
        this.unknownGameIcon = unknownGameIcon ?? throw new ArgumentNullException(nameof(unknownGameIcon));
        this.statusResolver = statusResolver ?? throw new ArgumentNullException(nameof(statusResolver));

        Add("Name", user => user.IRCUser.Name);
        Add("Ident", user => user.IRCUser.Ident);
        Add("Hostname", user => user.IRCUser.Hostname);
        Add("IsAdmin", user => user.IsAdmin);
        Add("IsFriend", user => user.IRCUser.IsFriend);
        Add("IsIgnored", user => user.IRCUser.IsIgnored);
        Add("HasVoice", user => user.HasVoice);
        Add("GameID", user => user.IRCUser.GameID);
        Add("GameIcon", GetGameIcon);
        Add("GameName", user => GetGame(user)?.UIName);
        Add("GameInternalName", user => GetGame(user)?.InternalName);
        Add("Status", user => statusResolver(user));
        Add("InGame", user => statusResolver(user) == PlayerLobbyStatus.InGame);
        Add("InRoom", user => statusResolver(user) == PlayerLobbyStatus.InRoom);
        Add("InLobby", user => statusResolver(user) == PlayerLobbyStatus.Lobby);
    }

    private CnCNetGame? GetGame(ChannelUser user)
    {
        int gameId = user.IRCUser.GameID;
        return gameId >= 0 && gameId < gameCollection.GameList.Count ? gameCollection.GameList[gameId] : null;
    }

    private Texture2D GetGameIcon(ChannelUser user)
    {
        if (user.IsAdmin)
            return adminIcon;

        return GetGame(user)?.Texture ?? unknownGameIcon;
    }
}
