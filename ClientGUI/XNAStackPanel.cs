#nullable enable
using System;

using Microsoft.Xna.Framework;

using Rampastring.Tools;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;

namespace ClientGUI;

/// <summary>
/// The direction an <see cref="XNAStackPanel"/> places its children in.
/// </summary>
public enum StackOrientation
{
    Horizontal,
    Vertical
}

/// <summary>
/// Where an <see cref="XNAStackPanel"/> places a child across the stacking direction.
/// </summary>
public enum StackAlignment
{
    Start,
    Center,
    End
}

/// <summary>
/// A panel that places its visible children one after another, left to right or top to bottom,
/// with a fixed gap. Children that are hidden or have no size (an empty label, an icon strip
/// with no icons) take no space, so optional parts close up instead of leaving holes.
/// <para>
/// In item templates the panel is arranged after its children are bound, and its own position
/// keys (<c>X</c>, <c>Y</c>, <c>Location</c>, <c>DistanceFromRightBorder</c>, <c>DistanceFromBottomBorder</c>)
/// are applied again afterwards, so it can be anchored by its final size. Children's own positions
/// along the stacking direction are ignored. Outside templates, call <see cref="Arrange"/> after
/// changing the children.
/// </para>
/// </summary>
public class XNAStackPanel : XNAPanel
{
    public XNAStackPanel(WindowManager windowManager) : base(windowManager)
    {
        DrawBorders = false;
    }

    /// <summary>
    /// The stacking direction.
    /// </summary>
    public StackOrientation Orientation { get; set; } = StackOrientation.Horizontal;

    /// <summary>
    /// The gap between consecutive children, in pixels.
    /// </summary>
    public int Spacing { get; set; } = 4;

    /// <summary>
    /// Where children are placed across the stacking direction.
    /// </summary>
    public StackAlignment Alignment { get; set; } = StackAlignment.Center;

    /// <summary>
    /// Whether the panel's length along the stacking direction follows its content.
    /// </summary>
    public bool AutoSize { get; set; } = true;

    /// <summary>
    /// Set by the first <see cref="Arrange"/> when the panel had no size across the stacking
    /// direction: from then on that size follows the largest child.
    /// </summary>
    private bool? crossSizeFromContent;

    protected override void ParseControlINIAttribute(IniFile iniFile, string key, string value)
    {
        switch (key)
        {
            case nameof(Orientation):
                if (!Enum.TryParse(value, true, out StackOrientation orientation))
                    throw new INIConfigException($"Invalid Orientation value '{value}' for {Name}. Valid values: Horizontal, Vertical.");

                Orientation = orientation;
                return;
            case nameof(Spacing):
                Spacing = Conversions.IntFromString(value, Spacing);
                return;
            case nameof(Alignment):
                if (!Enum.TryParse(value, true, out StackAlignment alignment))
                    throw new INIConfigException($"Invalid Alignment value '{value}' for {Name}. Valid values: Start, Center, End.");

                Alignment = alignment;
                return;
            case nameof(AutoSize):
                AutoSize = Conversions.BooleanFromString(value, AutoSize);
                return;
        }

        base.ParseControlINIAttribute(iniFile, key, value);
    }

    /// <summary>
    /// Places the visible children one after another and, with <see cref="AutoSize"/>, sizes
    /// the panel to them.
    /// </summary>
    public void Arrange()
    {
        bool horizontal = Orientation == StackOrientation.Horizontal;
        int contentCrossSize = 0;

        foreach (XNAControl child in Children)
        {
            if (TakesSpace(child))
                contentCrossSize = Math.Max(contentCrossSize, horizontal ? child.Height : child.Width);
        }

        int crossSize = horizontal ? Height : Width;
        crossSizeFromContent ??= crossSize <= 0;

        if (crossSizeFromContent.Value)
            crossSize = contentCrossSize;

        int position = 0;
        bool first = true;

        foreach (XNAControl child in Children)
        {
            if (!TakesSpace(child))
                continue;

            if (!first)
                position += Spacing;

            first = false;

            int childCrossSize = horizontal ? child.Height : child.Width;
            int crossPosition = Alignment switch
            {
                StackAlignment.Center => (crossSize - childCrossSize) / 2,
                StackAlignment.End => crossSize - childCrossSize,
                _ => 0
            };

            if (horizontal)
            {
                child.ClientRectangle = new Rectangle(position, crossPosition, child.Width, child.Height);
                position += child.Width;
            }
            else
            {
                child.ClientRectangle = new Rectangle(crossPosition, position, child.Width, child.Height);
                position += child.Height;
            }
        }

        int length = AutoSize ? position : (horizontal ? Width : Height);

        ClientRectangle = horizontal
            ? new Rectangle(X, Y, length, crossSize)
            : new Rectangle(X, Y, crossSize, length);
    }

    private static bool TakesSpace(XNAControl child) => child.Visible && child.Width > 0 && child.Height > 0;
}
