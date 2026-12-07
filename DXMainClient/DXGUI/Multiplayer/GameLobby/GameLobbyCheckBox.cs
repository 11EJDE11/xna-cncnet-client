using System.Collections.Generic;
using System.Linq;

using ClientCore.Extensions;

using DTAClient.DXGUI.Generic;

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

using Rampastring.Tools;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;

namespace DTAClient.DXGUI.Multiplayer.GameLobby;

public class GameLobbyCheckBox : GameSessionCheckBox
{
    public GameLobbyCheckBox(WindowManager windowManager) : base(windowManager) { }

    public bool IsMultiplayer { get; set; }

    /// <summary>
    /// The last host-defined value for this check box.
    /// Defaults to the default value of Checked after the check-box
    /// has been initialized, but its value is only changed by user interaction.
    /// </summary>
    public bool HostChecked { get; set; }

    /// <summary>
    /// The last value that the local player gave for this check box.
    /// Defaults to the default value of Checked after the check-box
    /// has been initialized, but its value is only changed by user interaction.
    /// </summary>
    public bool UserChecked { get; set; }

    /// <summary>
    /// The side indices that this check box disallows when checked.
    /// Defaults to -1, which means none.
    /// </summary>
    public List<int> DisallowedSideIndices = new();

    /// <summary>
    /// With more human players than this in the lobby, the check box is checked and can't be
    /// changed, because the game turns the option on itself (low lag mode above 8 players).
    /// 0, the default, means never.
    /// </summary>
    public int ForcedAbovePlayers { get; private set; }

    /// <summary>
    /// Whether the player count is holding the check box checked.
    /// </summary>
    public bool IsForcedByPlayerCount { get; private set; }

    private bool checkedBeforeForce;
    private bool allowChangesBeforeForce;

    public override void Initialize()
    {
        // Find the game lobby that this control belongs to and register ourselves as a game option.

        XNAControl parent = Parent;
        while (true)
        {
            if (parent == null)
                break;

            // oh no, we have a circular class reference here!
            if (parent is GameLobbyBase configView)
            {
                configView.CheckBoxes.Add(this);
                break;
            }

            parent = parent.Parent;
        }

        base.Initialize();
    }

    protected override void ParseControlINIAttribute(IniFile iniFile, string key, string value)
    {
        switch (key)
        {
            case "CheckedMP":
                if (IsMultiplayer)
                    Checked = Conversions.BooleanFromString(value, false);
                return;
            case "Checked":
                bool checkedValue = Conversions.BooleanFromString(value, false);
                HostChecked = checkedValue;
                UserChecked = checkedValue;
                break;  // let base method handle it too as we're not replacing it fully
            case "ForcedAbovePlayers":
                ForcedAbovePlayers = Conversions.IntFromString(value, 0);
                return;
            case "DisallowedSideIndex":
            case "DisallowedSideIndices":
                List<int> sides = value.SplitWithCleanup()
                    .Select(s => Conversions.IntFromString(s, -1))
                    .Distinct()
                    .ToList();
                DisallowedSideIndices.AddRange(sides.Where(s => !DisallowedSideIndices.Contains(s)));
                return;
        }

        base.ParseControlINIAttribute(iniFile, key, value);
    }

    /// <summary>
    /// Checks and locks the check box while the lobby has more human players than
    /// <see cref="ForcedAbovePlayers"/>, and gives back its earlier state when it no longer does.
    /// </summary>
    /// <param name="playerCount">The number of human players in the lobby, spectators included.</param>
    /// <returns>Whether the check box's value changed.</returns>
    public bool ApplyPlayerCount(int playerCount)
    {
        if (ForcedAbovePlayers <= 0)
            return false;

        bool wasChecked = Checked;

        if (playerCount > ForcedAbovePlayers)
        {
            if (!IsForcedByPlayerCount)
            {
                IsForcedByPlayerCount = true;
                checkedBeforeForce = Checked;
                allowChangesBeforeForce = AllowChanges;
            }

            Checked = true;
            AllowChanges = false;
        }
        else if (IsForcedByPlayerCount)
        {
            IsForcedByPlayerCount = false;
            AllowChanges = allowChangesBeforeForce;

            // Only the player who could change it gets their value back; the others follow the host.
            if (allowChangesBeforeForce)
                Checked = checkedBeforeForce;
        }

        if (Checked == wasChecked)
            return false;

        HostChecked = Checked;
        return true;
    }

    /// <summary>
    /// Forgets any state held by <see cref="ApplyPlayerCount"/>, for a lobby that is being set up anew.
    /// </summary>
    public void ResetPlayerCountForce() => IsForcedByPlayerCount = false;

    /// <summary>
    /// Applies the check-box's disallowed side index to a bool
    /// array that determines which sides are disabled.
    /// </summary>
    /// <param name="disallowedArray">An array that determines which sides are disabled.</param>
    public void ApplyDisallowedSideIndex(bool[] disallowedArray)
    {
        if (DisallowedSideIndices == null || DisallowedSideIndices.Count == 0)
            return;

        if (Checked != reversed)
        {
            for (int i = 0; i < DisallowedSideIndices.Count; i++)
            {
                int sideNotAllowed = DisallowedSideIndices[i];
                disallowedArray[sideNotAllowed] = true;
            }
        }
    }

    public override void OnLeftClick(InputEventArgs inputEventArgs)
    {
        // FIXME there's a discrepancy with how base XNAUI handles this
        // it doesn't set handled if changing the setting is not allowed
        inputEventArgs.Handled = true;

        if (!AllowChanges)
            return;

        base.OnLeftClick(inputEventArgs);
        UserChecked = Checked;
    }

    public override void Draw(GameTime gameTime)
    {
        if (ShowIconInGameLobby)
        {
            string iconName = Checked ? EnabledIcon : DisabledIcon;
            if (!string.IsNullOrEmpty(iconName))
            {
                Texture2D icon = AssetLoader.LoadTexture(iconName);
                if (icon != null)
                {
                    const int iconSpacing = 6;
                    int iconX = -icon.Width - iconSpacing;
                    int iconY = (Height - icon.Height) / 2;

                    DrawTexture(icon, new Rectangle(iconX, iconY, icon.Width, icon.Height), Color.White);
                }
            }
        }

        base.Draw(gameTime);
    }
}