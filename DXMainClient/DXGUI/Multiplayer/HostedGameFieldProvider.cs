#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

using ClientCore;
using ClientCore.Extensions;
using ClientCore.I18N;

using ClientGUI.Templating;

using DTAClient.Domain.Multiplayer;
using DTAClient.Domain.Multiplayer.CnCNet;
using DTAClient.DXGUI.Generic;
using DTAClient.DXGUI.Multiplayer.GameLobby;

using Microsoft.Xna.Framework.Graphics;

using Rampastring.XNAUI;

namespace DTAClient.DXGUI.Multiplayer;

/// <summary>
/// Exposes the data of a hosted CnCNet or LAN game to game list item templates.
/// </summary>
public class HostedGameFieldProvider : ItemFieldProvider<GenericHostedGame>
{
    private const string OPTION_PREFIX = "Option:";
    private const string OPTION_TEXT_PREFIX = "OptionText:";
    private const string OPTION_ICON_PREFIX = "OptionIcon:";
    private const string OPTION_ICONS_PREFIX = "OptionIcons";

    private readonly string localGameIdentifier;
    private readonly MapLoader mapLoader;
    private readonly GameLobbyBase? gameLobby;
    private readonly IReadOnlyList<Texture2D?> skillLevelIcons;
    private readonly string[] skillLevelOptions;

    /// <param name="localGameIdentifier">The internal name of the game this client is for.</param>
    /// <param name="mapLoader">Resolves map names and previews from broadcast map hashes.</param>
    /// <param name="gameLobby">The game lobby whose broadcastable settings describe the game option values; null in the LAN lobby.</param>
    /// <param name="skillLevelIcons">One texture (or null) per configured skill level.</param>
    public HostedGameFieldProvider(string localGameIdentifier, MapLoader mapLoader, GameLobbyBase? gameLobby, IReadOnlyList<Texture2D?> skillLevelIcons)
    {
        this.localGameIdentifier = localGameIdentifier ?? throw new ArgumentNullException(nameof(localGameIdentifier));
        this.mapLoader = mapLoader ?? throw new ArgumentNullException(nameof(mapLoader));
        this.gameLobby = gameLobby;
        this.skillLevelIcons = skillLevelIcons ?? throw new ArgumentNullException(nameof(skillLevelIcons));
        skillLevelOptions = ClientConfiguration.Instance.GetSkillLevelOptions();

        Add("RoomName", game => game.RoomName);
        Add("HostName", game => game.HostName);
        Add("GameVersion", game => game.GameVersion);
        Add("MapHash", game => game.MapHash);
        Add("GameMode", game => game.GameMode);
        Add("GameModeName", GetGameModeName);
        Add("Difficulty", game => game.Difficulty);
        Add("DifficultyName", GetDifficultyName);
        Add("Map", game => game.Map);
        Add("MapName", GetMapName);
        Add("HasMap", game => FindMap(game) != null);
        Add("MapPreview", game => mapLoader.Thumbnails.GetSource(FindMap(game)));
        Add("Players", game => string.Join(", ", game.Players ?? Array.Empty<string>()));
        Add("PlayerCount", game => game.Players?.Length ?? 0);
        Add("MaxPlayers", game => game.MaxPlayers);
        Add("FreeSlots", game => Math.Max(0, game.MaxPlayers - (game.Players?.Length ?? 0)));
        Add("IsFull", game => (game.Players?.Length ?? 0) >= game.MaxPlayers);
        Add("Ping", GetPingText);
        Add("PingMs", game => game.Ping.GetValueOrDefault(-1));
        Add("PingText", GetPingShortText);
        Add("PingIcon", game => AssetLoader.LoadTexture($"ping{PingQualityVisuals.GetTextureIndex(game.Ping)}.png"));
        Add("PingColor", game => PingQualityVisuals.GetTextColor(game.Ping));
        Add("Locked", game => game.Locked);
        Add("Passworded", game => game.Passworded);
        Add("Incompatible", game => game.Incompatible);
        Add("IsLoadedGame", game => game.IsLoadedGame);
        Add("Unavailable", game => game.Locked || game.Incompatible);
        Add("CanJoin", game => CanJoin(game));
        Add("SkillLevel", game => game.SkillLevel);
        Add("SkillLevelName", GetSkillLevelName);
        Add("SkillLevelIcon", GetSkillLevelIcon);
        Add("GameIcon", game => game.Game?.Texture == null ? null : new TemplateIcon(game.Game.Texture, game.Game.UIName));
        Add("GameName", game => game.Game?.UIName);
        Add("GameInternalName", game => game.Game?.InternalName);
        Add("IsLocalGame", game => IsLocalGame(game));
        Add("ShowGameIcon", game => ClientConfiguration.Instance.ShowGameIconInGameList || !IsLocalGame(game));
        Add("Tunneled", game => (game as HostedCnCNetGame)?.Tunneled ?? false);
        Add("IsLadder", game => (game as HostedCnCNetGame)?.IsLadder ?? false);
        Add("ChannelName", game => (game as HostedCnCNetGame)?.ChannelName);

        AddPrefixed(OPTION_PREFIX, GetOptionValue);
        AddPrefixed(OPTION_TEXT_PREFIX, GetOptionText);
        AddPrefixed(OPTION_ICON_PREFIX, GetOptionIcon);
        AddPrefixed(OPTION_ICONS_PREFIX, GetOptionIcons);
    }

    /// <summary>
    /// Whether the lobby would try to join the game: not locked or full, and not on another game
    /// version when the client disallows joining those. Incompatible games are otherwise joinable.
    /// </summary>
    private static bool CanJoin(GenericHostedGame game)
    {
        if (game.Locked || (game.Players?.Length ?? 0) >= game.MaxPlayers)
            return false;

        return !game.Incompatible || !ClientConfiguration.Instance.DisallowJoiningIncompatibleGames;
    }

    private bool IsLocalGame(GenericHostedGame game)
        => string.Equals(game.Game?.InternalName, localGameIdentifier, StringComparison.InvariantCultureIgnoreCase);

    private Map? FindMap(GenericHostedGame game)
        => string.IsNullOrEmpty(game.MapHash) ? null : mapLoader.FindMapByHash(game.MapHash);

    private string GetMapName(GenericHostedGame game)
    {
        Map? map = FindMap(game);

        if (map != null)
            return map.Name ?? map.UntranslatedName;

        return string.IsNullOrEmpty(game.Map) ? "Unknown".L10N("Client:Main:Unknown") : game.Map;
    }

    private static string GetGameModeName(GenericHostedGame game)
    {
        if (string.IsNullOrEmpty(game.GameMode))
            return "Unknown".L10N("Client:Main:Unknown");

        return game.GameMode.L10N($"INI:GameModes:{game.GameMode}:UIName", TranslationNotificationLevel.Verbose);
    }

    private static string GetDifficultyName(GenericHostedGame game)
    {
        List<string> names = ProgramConstants.DIFFICULTY_NAMES;
        return game.Difficulty >= 0 && game.Difficulty < names.Count ? names[game.Difficulty] : string.Empty;
    }

    private static string GetPingText(GenericHostedGame game)
    {
        if (game is HostedCnCNetGame { TunnelServer: null })
            return "Dynamic".L10N("Client:Main:PingDynamic");

        return game.Ping.ToString();
    }

    /// <summary>
    /// The ping for a narrow column: "Dynamic" for V3 dynamic tunnels, "-" when unknown, else "42 ms".
    /// </summary>
    private static string GetPingShortText(GenericHostedGame game)
    {
        if (game is HostedCnCNetGame { TunnelServer: null })
            return "Dynamic".L10N("Client:Main:PingDynamic");

        return game.Ping.IsValid()
            ? string.Format("{0} ms".L10N("Client:Main:PingMs"), game.Ping.Milliseconds)
            : "-";
    }

    private TemplateIcon? GetSkillLevelIcon(GenericHostedGame game)
    {
        Texture2D? icon = game.SkillLevel >= 0 && game.SkillLevel < skillLevelIcons.Count ? skillLevelIcons[game.SkillLevel] : null;

        if (icon == null)
            return null;

        string name = GetSkillLevelName(game);
        return new TemplateIcon(icon, string.IsNullOrEmpty(name) ? null : string.Format("Skill level: {0}".L10N("Client:Main:SkillLevelToolTip"), name));
    }

    private string GetSkillLevelName(GenericHostedGame game)
    {
        int index = game.SkillLevel;

        if (index < 0 || index >= skillLevelOptions.Length)
            return string.Empty;

        return skillLevelOptions[index].L10N($"INI:ClientDefinitions:SkillLevel:{index}");
    }

    #region Broadcast game options

    /// <summary>
    /// Finds a broadcast setting by control name (or option name for drop-downs) together
    /// with the value the host broadcast for it.
    /// </summary>
    private bool TryGetOption(GenericHostedGame game, string name, out IGameSessionSetting? setting, out int value)
    {
        setting = null;
        value = 0;

        if (gameLobby == null || game is not HostedCnCNetGame cncnetGame || cncnetGame.BroadcastedGameOptionValues == null)
            return false;

        List<IGameSessionSetting> settings = gameLobby.GetBroadcastableSettings();

        for (int i = 0; i < settings.Count && i < cncnetGame.BroadcastedGameOptionValues.Length; i++)
        {
            IGameSessionSetting candidate = settings[i];
            bool matches = string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase)
                || (candidate is GameSessionDropDown dropDown && string.Equals(dropDown.OptionName, name, StringComparison.OrdinalIgnoreCase));

            if (matches)
            {
                setting = candidate;
                value = cncnetGame.BroadcastedGameOptionValues[i];
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// <c>{Option:name}</c>: true/false for check boxes, the selected index for drop-downs.
    /// Unknown or not broadcast options resolve to null.
    /// </summary>
    private object? GetOptionValue(GenericHostedGame game, string name)
    {
        if (!TryGetOption(game, name, out IGameSessionSetting? setting, out int value))
            return null;

        return setting is GameSessionCheckBox ? value != 0 : value;
    }

    /// <summary>
    /// <c>{OptionText:name}</c>: the selected drop-down item's text, or On/Off for check boxes.
    /// </summary>
    private object? GetOptionText(GenericHostedGame game, string name)
    {
        if (!TryGetOption(game, name, out IGameSessionSetting? setting, out int value))
            return null;

        switch (setting)
        {
            case GameSessionCheckBox:
                return value != 0 ? "On".L10N("Client:Main:On") : "Off".L10N("Client:Main:Off");
            case GameSessionDropDown dropDown:
                return value >= 0 && value < dropDown.Items.Count ? dropDown.Items[value].Text : string.Empty;
            default:
                return string.Empty;
        }
    }

    /// <summary>
    /// <c>{OptionIcon:name}</c>: the icon configured for the broadcast value of a setting.
    /// </summary>
    private object? GetOptionIcon(GenericHostedGame game, string name)
    {
        if (!TryGetOption(game, name, out IGameSessionSetting? setting, out int value))
            return null;

        return GetSettingIcon(setting!, value);
    }

    private static Texture2D? GetSettingIcon(IGameSessionSetting setting, int value)
    {
        switch (setting)
        {
            case GameSessionCheckBox checkBox:
                string iconName = value != 0 ? checkBox.EnabledIcon : checkBox.DisabledIcon;
                return string.IsNullOrEmpty(iconName) || !AssetLoader.AssetExists(iconName) ? null : AssetLoader.LoadTexture(iconName);
            case GameSessionDropDown dropDown:
                return value >= 0 && value < dropDown.Items.Count ? dropDown.Items[value].Texture : null;
            default:
                return null;
        }
    }

    /// <summary>
    /// <c>{OptionIcons}</c>, <c>{OptionIcons:Left}</c> and <c>{OptionIcons:Right}</c>: the icons of
    /// the broadcast settings flagged for the game list, in their configured sort order.
    /// </summary>
    private object GetOptionIcons(GenericHostedGame game, string side)
    {
        bool? rightSide = side.TrimStart(':').ToUpperInvariant() switch
        {
            "" => null,
            "LEFT" => false,
            "RIGHT" => true,
            _ => throw new ArgumentException($"Unknown game option icon side '{side}'. Use OptionIcons, OptionIcons:Left or OptionIcons:Right.")
        };

        return GetGameListOptionIconsWithToolTips(game, rightSide);
    }

    /// <summary>
    /// Returns the game list icons of the broadcast settings, optionally limited to one side.
    /// </summary>
    /// <param name="game">The hosted game.</param>
    /// <param name="rightSide">True for right-side icons, false for left-side icons, null for all.</param>
    public IReadOnlyList<Texture2D> GetGameListOptionIcons(GenericHostedGame game, bool? rightSide)
        => GetGameListOptionIconsWithToolTips(game, rightSide).Select(icon => icon.Texture).ToList();

    /// <summary>
    /// Returns the game list icons of the broadcast settings with tool tips that name the setting
    /// and its value, optionally limited to one side.
    /// </summary>
    /// <param name="game">The hosted game.</param>
    /// <param name="rightSide">True for right-side icons, false for left-side icons, null for all.</param>
    public IReadOnlyList<TemplateIcon> GetGameListOptionIconsWithToolTips(GenericHostedGame game, bool? rightSide)
    {
        if (gameLobby == null || game is not HostedCnCNetGame cncnetGame
            || cncnetGame.BroadcastedGameOptionValues == null || cncnetGame.BroadcastedGameOptionValues.Length == 0)
        {
            return Array.Empty<TemplateIcon>();
        }

        List<IGameSessionSetting> settings = gameLobby.GetBroadcastableSettings();
        var icons = new List<(TemplateIcon Icon, int SortOrder)>();

        for (int i = 0; i < settings.Count && i < cncnetGame.BroadcastedGameOptionValues.Length; i++)
        {
            IGameSessionSetting setting = settings[i];
            int value = cncnetGame.BroadcastedGameOptionValues[i];
            bool show;
            bool onRight;
            int sortOrder;

            switch (setting)
            {
                case GameSessionCheckBox checkBox:
                    show = checkBox.ShowInGameList;
                    onRight = checkBox.ShowInGameListOnRight;
                    sortOrder = checkBox.SortOrder;
                    break;
                case GameSessionDropDown dropDown:
                    show = dropDown.ShowInGameList;
                    onRight = dropDown.ShowInGameListOnRight;
                    sortOrder = dropDown.SortOrder;
                    break;
                default:
                    continue;
            }

            if (!show || (rightSide.HasValue && rightSide.Value != onRight))
                continue;

            Texture2D? icon = GetSettingIcon(setting, value);
            if (icon != null)
                icons.Add((new TemplateIcon(icon, GetSettingToolTip(setting, value)), sortOrder));
        }

        return icons.OrderBy(entry => entry.SortOrder).Select(entry => entry.Icon).ToList();
    }

    /// <summary>
    /// The tool tip of a game option icon: the setting's name and its broadcast value.
    /// </summary>
    private static string GetSettingToolTip(IGameSessionSetting setting, int value)
    {
        switch (setting)
        {
            case GameSessionCheckBox checkBox:
                return checkBox.Text + ": " + (value != 0 ? "On".L10N("Client:Main:On") : "Off".L10N("Client:Main:Off"));
            case GameSessionDropDown dropDown:
                string valueText = value >= 0 && value < dropDown.Items.Count ? dropDown.Items[value].Text : string.Empty;
                return string.IsNullOrEmpty(dropDown.OptionName) ? valueText : dropDown.OptionName + ": " + valueText;
            default:
                return string.Empty;
        }
    }

    #endregion
}
