#nullable enable
using System;
using System.Collections.Generic;

using ClientGUI.Templating;

using DTAClient.Domain.Multiplayer;

using Microsoft.Xna.Framework.Graphics;

namespace DTAClient.DXGUI.Multiplayer.GameLobby;

/// <summary>
/// Exposes the data of a map (in a game mode) to map list item templates.
/// </summary>
public class GameModeMapFieldProvider : ItemFieldProvider<GameModeMap>
{
    private readonly MapLoader mapLoader;
    private readonly IReadOnlyList<Texture2D> rankTextures;
    private readonly Func<GameModeMap, int> rankIndexResolver;
    private readonly Func<GameModeMap, string> displayNameResolver;
    private readonly Func<GameModeMap, bool> disabledResolver;

    /// <param name="mapLoader">Provides map preview thumbnails.</param>
    /// <param name="rankTextures">The rank icons; index 0 is "no rank", 1 to 3 are the difficulty ranks.</param>
    /// <param name="rankIndexResolver">Returns the index into <paramref name="rankTextures"/> for a map.</param>
    /// <param name="displayNameResolver">Returns the name shown in the list, which may include the game mode.</param>
    /// <param name="disabledResolver">Returns whether the map cannot be played in the current lobby.</param>
    public GameModeMapFieldProvider(MapLoader mapLoader, IReadOnlyList<Texture2D> rankTextures,
        Func<GameModeMap, int> rankIndexResolver, Func<GameModeMap, string> displayNameResolver, Func<GameModeMap, bool> disabledResolver)
    {
        this.mapLoader = mapLoader ?? throw new ArgumentNullException(nameof(mapLoader));
        this.rankTextures = rankTextures ?? throw new ArgumentNullException(nameof(rankTextures));
        this.rankIndexResolver = rankIndexResolver ?? throw new ArgumentNullException(nameof(rankIndexResolver));
        this.displayNameResolver = displayNameResolver ?? throw new ArgumentNullException(nameof(displayNameResolver));
        this.disabledResolver = disabledResolver ?? throw new ArgumentNullException(nameof(disabledResolver));

        Add("Name", gmm => gmm.Map.Name);
        Add("UntranslatedName", gmm => gmm.Map.UntranslatedName);
        Add("DisplayName", gmm => displayNameResolver(gmm));
        Add("Author", gmm => gmm.Map.Author);
        Add("Briefing", gmm => gmm.Map.Briefing);
        Add("GameMode", gmm => gmm.GameMode.UIName);
        Add("GameModeInternalName", gmm => gmm.GameMode.Name);
        Add("MaxPlayers", gmm => gmm.MaxPlayers);
        Add("MinPlayers", gmm => gmm.MinPlayers);
        Add("IsCoop", gmm => gmm.IsCoop);
        Add("IsFavorite", gmm => gmm.IsFavorite);
        Add("MultiplayerOnly", gmm => gmm.MultiplayerOnly);
        Add("HumanPlayersOnly", gmm => gmm.HumanPlayersOnly);
        Add("Official", gmm => gmm.Map.Official);
        Add("Size", gmm => gmm.Map.GetSizeString());
        Add("SHA1", gmm => gmm.Map.SHA1);
        Add("Rank", gmm => rankIndexResolver(gmm));
        Add("RankIcon", GetRankIcon);
        Add("Preview", gmm => mapLoader.Thumbnails.GetSource(gmm.Map));
        Add("PreviewAvailable", gmm => gmm.Map.IsImmediatePreviewImageAvailable() || gmm.Map.IsNonImmediatePreviewImageAvailable());
        Add("Disabled", gmm => disabledResolver(gmm));
    }

    private Texture2D? GetRankIcon(GameModeMap gameModeMap)
    {
        int index = rankIndexResolver(gameModeMap);
        return index >= 0 && index < rankTextures.Count ? rankTextures[index] : null;
    }
}
