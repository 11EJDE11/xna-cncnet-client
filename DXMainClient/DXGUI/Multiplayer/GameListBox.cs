#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

using ClientCore;
using ClientCore.Sorting;

using ClientGUI;

using DTAClient.Domain.Multiplayer;
using DTAClient.DXGUI.Multiplayer.GameLobby;

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;

namespace DTAClient.DXGUI.Multiplayer;

/// <summary>
/// A list box for listing hosted games. Rows are drawn from an item template
/// (the embedded <c>GameListDefault.ini</c> unless the theme sets <c>ItemTemplate</c>)
/// bound through <see cref="HostedGameFieldProvider"/>.
/// </summary>
public class GameListBox : XNATemplatedListBox
{
    /// <summary>
    /// The template <c>Command</c> that joins the game of the clicked row, for Join buttons on game cards.
    /// </summary>
    public const string JOIN_COMMAND = "Join";

    private const int GAME_REFRESH_RATE = 1;
    private const string DEFAULT_TEMPLATE_FILE = "GameListDefault.ini";
    private const string DEFAULT_TEMPLATE_SECTION = "GameListDefaultRow";

    private readonly string[] skillLevelOptions;

    public GameListBox(WindowManager windowManager, MapLoader mapLoader,
        string localGameIdentifier, GameLobbyBase? gameLobby = null,
        Predicate<GenericHostedGame>? gameMatchesFilter = null)
        : base(windowManager)
    {
        this.mapLoader = mapLoader;
        this.localGameIdentifier = localGameIdentifier;
        this.gameLobby = gameLobby;
        GameMatchesFilter = gameMatchesFilter;

        skillLevelOptions = ClientConfiguration.Instance.GetSkillLevelOptions();
    }

    private readonly List<Texture2D?> txSkillLevelIcons = new();

    public List<GenericHostedGame> HostedGames { get; } = new();

    public double GameLifetime { get; set; } = 35.0;

    /// <summary>
    /// A predicate for setting a filter expression for displayed games.
    /// </summary>
    private Predicate<GenericHostedGame>? GameMatchesFilter { get; }

    private Texture2D? txLockedGame;
    private Texture2D? txIncompatibleGame;
    private Texture2D? txPasswordedGame;

    private readonly string localGameIdentifier;
    private readonly MapLoader mapLoader;
    private readonly GameLobbyBase? gameLobby;

    private HostedGameFieldProvider? gameFieldProvider;
    private GameInformationPanel? panelGameInformation;
    private TimeSpan timeSinceGameRefresh;

    /// <summary>
    /// Removes a game from the list.
    /// </summary>
    /// <param name="index">The index of the game to remove.</param>
    public void RemoveGame(int index)
    {
        HostedGames.RemoveAt(index);
        Refresh();
    }

    /// <summary>
    /// Refreshes game information in the game list box.
    /// </summary>
    public void Refresh()
    {
        GenericHostedGame? selectedGame = SelectedItem?.Tag as GenericHostedGame;
        GenericHostedGame? hoveredGame = HoveredItem?.Tag as GenericHostedGame;

        // Games that open or close above the one under the cursor would shift it away and turn a
        // click into a misclick, so the hovered game keeps its place on screen across the refresh.
        int hoveredOffset = hoveredGame == null ? 0 : GetItemTop(HoveredIndex) - ViewTop;

        Items.Clear();

        foreach (GenericHostedGame game in GetSortedAndFilteredGames())
            Items.Add(new XNATemplatedListBoxItem(game.RoomName, game));

        SelectedIndex = selectedGame == null ? -1 : Items.FindIndex(item => selectedGame.Equals(item.Tag as GenericHostedGame));
        HoveredIndex = hoveredGame == null ? -1 : Items.FindIndex(item => hoveredGame.Equals(item.Tag as GenericHostedGame));

        if (HoveredIndex >= 0)
            ViewTop = GetItemTop(HoveredIndex) - hoveredOffset;

        RefreshItems();
        ShowGamePanelInfoForIndex(IsValidGameIndex(SelectedIndex) ? SelectedIndex : HoveredIndex);
    }

    /// <summary>
    /// Adds a game to the game list.
    /// </summary>
    /// <param name="game">The game to add.</param>
    public void AddGame(GenericHostedGame game)
    {
        HostedGames.Add(game);

        // Early notify the map preview cache
        mapLoader.PrefetchCachedPreviewImageFromMap(mapLoader.FindMapByHash(game.MapHash));

        Refresh();
    }

    private IEnumerable<GenericHostedGame> GetSortedAndFilteredGames()
    {
        IEnumerable<GenericHostedGame> sortedGames = GetSortedGames();

        return GameMatchesFilter == null ? sortedGames : sortedGames.Where(hg => GameMatchesFilter(hg));
    }

    private IEnumerable<GenericHostedGame> GetSortedGames()
    {
        IOrderedEnumerable<GenericHostedGame> sortedGames =
            HostedGames
                .OrderBy(hg => hg.Locked)
                .ThenBy(hg => string.Equals(hg.Game.InternalName, localGameIdentifier, StringComparison.InvariantCultureIgnoreCase))
                .ThenBy(hg => hg.GameVersion != ProgramConstants.GAME_VERSION)
                .ThenBy(hg => hg.Passworded);

        switch ((SortDirection)UserINISettings.Instance.SortState.Value)
        {
            case SortDirection.Asc:
                sortedGames = sortedGames.ThenBy(hg => hg.RoomName);
                break;
            case SortDirection.Desc:
                sortedGames = sortedGames.ThenByDescending(hg => hg.RoomName);
                break;
        }

        return sortedGames;
    }

    /// <summary>
    /// Sorts and refreshes the game information in the game list box.
    /// </summary>
    public void SortAndRefreshHostedGames()
    {
        Refresh();
    }

    public void ClearGames()
    {
        HostedGames.Clear();
        Clear();
        ShowGamePanelInfoForIndex(-1);
    }

    public override void Initialize()
    {
        base.Initialize();

        txLockedGame = AssetLoader.LoadTexture("lockedgame.png");
        txIncompatibleGame = AssetLoader.LoadTexture("incompatible.png");
        txPasswordedGame = AssetLoader.LoadTexture("passwordedgame.png");

        InitSkillLevelIcons();

        gameFieldProvider = new HostedGameFieldProvider(localGameIdentifier, mapLoader, gameLobby, txSkillLevelIcons);
        FieldProvider = gameFieldProvider;
        DefaultItemTemplate = DefaultTemplates.Load(DEFAULT_TEMPLATE_FILE, DEFAULT_TEMPLATE_SECTION);
        HoverColor = AssetLoader.GetColorFromString(ClientConfiguration.Instance.HoverOnGameColor);

        panelGameInformation = new GameInformationPanel(WindowManager, mapLoader, gameLobby);
        panelGameInformation.Name = nameof(panelGameInformation);
        panelGameInformation.BackgroundTexture = AssetLoader.LoadTexture("cncnetlobbypanelbg.png");
        panelGameInformation.DrawMode = ControlDrawMode.UNIQUE_RENDER_TARGET;
        panelGameInformation.Initialize();
        panelGameInformation.ClearInfo();
        panelGameInformation.Disable();
        panelGameInformation.InputEnabled = false;
        panelGameInformation.Alpha = 0f;
        Parent.AddChild(panelGameInformation); // make this a child of our parent so it's not drawn on our rendertarget

        SelectedIndexChanged += GameListBox_SelectedIndexChanged;
        HoveredIndexChanged += GameListBox_HoveredIndexChanged;
    }

    private void InitSkillLevelIcons()
    {
        for (int i = 0; i < skillLevelOptions.Length; i++)
        {
            string fileName = $"skillLevel{i}.png";

            txSkillLevelIcons.Add(AssetLoader.AssetExists(fileName)
                ? AssetLoader.LoadTexture(fileName)
                : null);
        }
    }

    private bool IsValidGameIndex(int index)
    {
        return index >= 0 && index < Items.Count;
    }

    private void ShowGamePanelInfoForIndex(int index)
    {
        if (panelGameInformation == null)
            return;

        if (!IsValidGameIndex(index))
        {
            panelGameInformation.AlphaRate = -0.5f;
            return;
        }

        panelGameInformation.Enable();
        panelGameInformation.X = Right;
        panelGameInformation.Y = Y;

        panelGameInformation.AlphaRate = 0.5f;

        var hostedGame = (GenericHostedGame)Items[index].Tag!;
        panelGameInformation.SetInfo(hostedGame);
    }

    private void GameListBox_SelectedIndexChanged(object? sender, EventArgs e)
    {
        ShowGamePanelInfoForIndex(SelectedIndex);
    }

    private void GameListBox_HoveredIndexChanged(object? sender, EventArgs e)
    {
        if (!IsValidGameIndex(SelectedIndex))
            ShowGamePanelInfoForIndex(HoveredIndex);
    }

    /// <summary>
    /// Sizes rows around the tallest icon they can show, falling back to the font
    /// height when the text is taller than any icon.
    /// </summary>
    protected override int GetDefaultItemHeight()
    {
        int maxHeight = base.GetDefaultItemHeight();

        // Status icons are not game-specific, so always account for them.
        maxHeight = Math.Max(maxHeight, txLockedGame?.Height ?? 0);
        maxHeight = Math.Max(maxHeight, txIncompatibleGame?.Height ?? 0);
        maxHeight = Math.Max(maxHeight, txPasswordedGame?.Height ?? 0);

        foreach (Texture2D? icon in txSkillLevelIcons)
        {
            if (icon != null)
                maxHeight = Math.Max(maxHeight, icon.Height);
        }

        if (gameFieldProvider == null)
            return maxHeight;

        foreach (GenericHostedGame game in HostedGames)
        {
            if (game.Game?.Texture != null)
                maxHeight = Math.Max(maxHeight, game.Game.Texture.Height);

            foreach (Texture2D icon in gameFieldProvider.GetGameListOptionIcons(game, rightSide: null))
                maxHeight = Math.Max(maxHeight, icon.Height);
        }

        return maxHeight;
    }

    public override void Update(GameTime gameTime)
    {
        timeSinceGameRefresh += gameTime.ElapsedGameTime;

        if (timeSinceGameRefresh.TotalSeconds > GAME_REFRESH_RATE)
        {
            for (int i = 0; i < HostedGames.Count; i++)
            {
                if (DateTime.Now - HostedGames[i].LastRefreshTime > TimeSpan.FromSeconds(GameLifetime))
                {
                    HostedGames.RemoveAt(i);
                    i--;
                }
            }

            Refresh();

            timeSinceGameRefresh = TimeSpan.Zero;
        }

        base.Update(gameTime);
    }
}
