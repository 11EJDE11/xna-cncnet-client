#nullable enable

using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;

namespace DTAClient.DXGUI.Multiplayer;

/// <summary>
/// A vertically scrolling panel for lobby player lists, which hold more rows than fit on screen
/// when a game has many players. The mouse wheel only scrolls the panel when there is something
/// to scroll, so that otherwise it still changes the drop-downs it is over.
/// </summary>
public class LobbyScrollPanel : XNAScrollPanel
{
    public LobbyScrollPanel(WindowManager windowManager) : base(windowManager)
    {
        AllowScroll = (false, true);

        // The arrow keys belong to the chat box.
        AllowKeyboardInput = false;

        IncludeHiddenChildrenInContentSize = false;
        DrawBorders = false;
    }

    /// <summary>The panel that holds the scrolled controls.</summary>
    public XNAPanel Content => ContentPanel;

    /// <summary>
    /// Recalculates the scrollable area from the content's controls. Needed for controls that were
    /// added before this panel was initialized, as the panel only tracks changes to later ones.
    /// </summary>
    public void RefreshContentSize() => RecalculateContentSize();

    public override void OnPreviewMouseScrolled(InputEventArgs inputEventArgs)
    {
        if (CanScroll.Y)
            base.OnPreviewMouseScrolled(inputEventArgs);
    }

    public override void OnMouseScrolled(InputEventArgs inputEventArgs)
    {
        if (CanScroll.Y)
            base.OnMouseScrolled(inputEventArgs);
    }

    public override void OnPreviewMouseScrolledHorizontally(InputEventArgs inputEventArgs)
    {
    }

    public override void OnMouseScrolledHorizontally(InputEventArgs inputEventArgs)
    {
    }
}
