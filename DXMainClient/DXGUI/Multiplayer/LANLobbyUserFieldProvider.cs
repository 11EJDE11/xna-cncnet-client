#nullable enable
using ClientGUI.Templating;

using DTAClient.Domain.Multiplayer.LAN;

namespace DTAClient.DXGUI.Multiplayer;

/// <summary>
/// Exposes the data of a LAN lobby user to player list item templates.
/// </summary>
public class LANLobbyUserFieldProvider : ItemFieldProvider<LANLobbyUser>
{
    public LANLobbyUserFieldProvider()
    {
        Add("Name", user => user.Name);
        Add("GameIcon", user => user.GameTexture);
        Add("EndPoint", user => user.EndPoint?.ToString());
        Add("Address", user => user.EndPoint?.Address.ToString());
    }
}
