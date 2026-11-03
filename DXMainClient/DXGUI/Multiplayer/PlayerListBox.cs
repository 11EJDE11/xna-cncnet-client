#nullable enable
using System;
using System.IO;
using System.Reflection;

using ClientCore;

using ClientGUI;

using DTAClient.Domain.Multiplayer.CnCNet;
using DTAClient.Online;

using Microsoft.Xna.Framework.Graphics;

using Rampastring.XNAUI;

using SixLabors.ImageSharp;

namespace DTAClient.DXGUI.Multiplayer;

/// <summary>
/// A list box for listing the players in the CnCNet lobby. Rows are drawn from an item
/// template (the embedded <c>PlayerListDefault.ini</c> unless the theme sets <c>ItemTemplate</c>)
/// bound through <see cref="ChannelUserFieldProvider"/>.
/// </summary>
public class PlayerListBox : XNATemplatedListBox
{
    private const string DEFAULT_TEMPLATE_FILE = "PlayerListDefault.ini";
    private const string DEFAULT_TEMPLATE_SECTION = "PlayerListDefaultRow";

    private readonly Texture2D adminGameIcon;
    private readonly Texture2D unknownGameIcon;

    /// <param name="windowManager">The window manager.</param>
    /// <param name="gameCollection">The known games, for the users' game icons.</param>
    /// <param name="statusResolver">Determines whether a user is in the lobby, a room or a game.</param>
    public PlayerListBox(WindowManager windowManager, GameCollection gameCollection, Func<ChannelUser, PlayerLobbyStatus> statusResolver)
        : base(windowManager)
    {
        Assembly assembly = Assembly.GetAssembly(typeof(GameCollection));
        using Stream cncnetIconStream = assembly.GetManifestResourceStream("DTAClient.Icons.cncneticon.png");
        using Stream unknownIconStream = assembly.GetManifestResourceStream("DTAClient.Icons.unknownicon.png");

        adminGameIcon = AssetLoader.TextureFromImage(Image.Load(cncnetIconStream));
        unknownGameIcon = AssetLoader.TextureFromImage(Image.Load(unknownIconStream));

        FieldProvider = new ChannelUserFieldProvider(gameCollection, adminGameIcon, unknownGameIcon, statusResolver);
        DefaultItemTemplate = DefaultTemplates.Load(DEFAULT_TEMPLATE_FILE, DEFAULT_TEMPLATE_SECTION);
    }

    public void AddUser(ChannelUser user)
    {
        AddItem(new XNATemplatedListBoxItem(user.IRCUser.Name, user));
    }

    /// <summary>
    /// Re-binds the row of a user whose data changed.
    /// </summary>
    public void UpdateUserInfo(ChannelUser user)
    {
        int index = Items.FindIndex(item => ReferenceEquals(item.Tag, user));

        if (index < 0)
            return;

        Items[index].Text = user.IRCUser.Name;
        RefreshItem(index);
    }

    /// <summary>
    /// Finds the listed user with the given name.
    /// </summary>
    public ChannelUser? FindUser(string name)
    {
        return Items.Find(item => string.Equals(item.Text, name, StringComparison.OrdinalIgnoreCase))?.Tag as ChannelUser;
    }

    protected override bool ResolveBuiltInField(XNATemplatedListBoxItem? item, int index, string fieldName, out object? value)
    {
        if (fieldName.Equals("$AdminNameColor", StringComparison.OrdinalIgnoreCase))
        {
            value = AssetLoader.GetColorFromString(ClientConfiguration.Instance.AdminNameColor);
            return true;
        }

        return base.ResolveBuiltInField(item, index, fieldName, out value);
    }
}
