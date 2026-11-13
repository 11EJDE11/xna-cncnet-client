#nullable enable
using System;
using System.Collections.Generic;

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

using Rampastring.Tools;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;

namespace ClientGUI;

public enum IconStripOrientation
{
    Horizontal,
    Vertical
}

/// <summary>
/// Draws a row (or column) of icons. Two modes are supported:
/// <list type="bullet">
/// <item>Repeat mode: <see cref="Count"/> copies of <see cref="Texture"/>, the first
/// <see cref="FilledCount"/> of them drawn with <see cref="FilledTexture"/> instead.
/// Use it for player slots, skill stars or ping bars.</item>
/// <item>List mode: the textures in <see cref="Icons"/>, drawn in order. Use it for a
/// variable set of icons such as the broadcast game options of a hosted game.</item>
/// </list>
/// List mode takes precedence while <see cref="Icons"/> is set. By default the control
/// resizes itself to its content so that controls positioned relative to it follow.
/// </summary>
public class XNAIconStrip : XNAControl
{
    private static readonly HashSet<string> reportedMissingTextures = new(StringComparer.OrdinalIgnoreCase);

    public XNAIconStrip(WindowManager windowManager) : base(windowManager)
    {
    }

    private Texture2D? texture;
    private Texture2D? filledTexture;
    private IReadOnlyList<Texture2D>? icons;
    private IReadOnlyList<string?>? iconToolTips;
    private int count;
    private int filledCount;
    private int spacing = 2;
    private IconStripOrientation orientation = IconStripOrientation.Horizontal;
    private bool autoSize = true;

    /// <summary>
    /// The texture of an empty (unfilled) icon in repeat mode.
    /// </summary>
    public Texture2D? Texture
    {
        get => texture;
        set
        {
            texture = value;
            RefreshSizeFromContent();
        }
    }

    /// <summary>
    /// The texture of a filled icon in repeat mode. Falls back to <see cref="Texture"/>.
    /// </summary>
    public Texture2D? FilledTexture
    {
        get => filledTexture;
        set
        {
            filledTexture = value;
            RefreshSizeFromContent();
        }
    }

    /// <summary>
    /// The icons drawn in list mode. Null switches back to repeat mode.
    /// </summary>
    public IReadOnlyList<Texture2D>? Icons
    {
        get => icons;
        set
        {
            icons = value;
            iconToolTips = null;
            RefreshSizeFromContent();
        }
    }

    /// <summary>
    /// The tool tips of the <see cref="Icons"/>, by index, or null when the icons have none.
    /// </summary>
    public IReadOnlyList<string?>? IconToolTips => iconToolTips;

    /// <summary>
    /// Sets the icons together with their tool tips.
    /// </summary>
    /// <param name="newIcons">The icons, or null for repeat mode.</param>
    /// <param name="toolTips">One tool tip (or null) per icon, or null for none.</param>
    public void SetIcons(IReadOnlyList<Texture2D>? newIcons, IReadOnlyList<string?>? toolTips)
    {
        icons = newIcons;
        iconToolTips = toolTips;
        RefreshSizeFromContent();
    }

    /// <summary>
    /// Returns the tool tip of the icon at a point relative to the strip, or null.
    /// </summary>
    /// <param name="point">The point relative to the strip's top-left corner.</param>
    public string? GetToolTipAt(Point point)
    {
        if (icons == null || iconToolTips == null)
            return null;

        int coordinate = orientation == IconStripOrientation.Horizontal ? point.X : point.Y;
        int position = 0;

        for (int i = 0; i < icons.Count; i++)
        {
            Texture2D icon = icons[i];

            if (icon == null)
                continue;

            int length = orientation == IconStripOrientation.Horizontal ? icon.Width : icon.Height;

            if (coordinate >= position && coordinate < position + length)
                return i < iconToolTips.Count ? iconToolTips[i] : null;

            position += length + spacing;
        }

        return null;
    }

    /// <summary>
    /// The total number of icons in repeat mode.
    /// </summary>
    public int Count
    {
        get => count;
        set
        {
            count = Math.Max(0, value);
            RefreshSizeFromContent();
        }
    }

    /// <summary>
    /// The number of leading icons drawn with <see cref="FilledTexture"/> in repeat mode.
    /// </summary>
    public int FilledCount
    {
        get => filledCount;
        set
        {
            filledCount = Math.Max(0, value);
        }
    }

    /// <summary>
    /// The gap between icons in pixels.
    /// </summary>
    public int Spacing
    {
        get => spacing;
        set
        {
            spacing = value;
            RefreshSizeFromContent();
        }
    }

    public IconStripOrientation Orientation
    {
        get => orientation;
        set
        {
            orientation = value;
            RefreshSizeFromContent();
        }
    }

    /// <summary>
    /// Whether the control sizes itself to its content. When false, the icons are drawn
    /// from the top-left corner and cut off at the control's bounds.
    /// </summary>
    public bool AutoSize
    {
        get => autoSize;
        set
        {
            autoSize = value;
            RefreshSizeFromContent();
        }
    }

    /// <summary>
    /// The number of icons that will be drawn.
    /// </summary>
    public int DrawnIconCount => icons?.Count ?? (texture == null && filledTexture == null ? 0 : count);

    protected override void ParseControlINIAttribute(IniFile iniFile, string key, string value)
    {
        switch (key)
        {
            case nameof(Texture):
                Icons = null;
                Texture = LoadOptionalTexture(value);
                return;
            case nameof(FilledTexture):
                FilledTexture = LoadOptionalTexture(value);
                return;
            case nameof(Count):
                Count = Conversions.IntFromString(value, Count);
                return;
            case nameof(FilledCount):
                FilledCount = Conversions.IntFromString(value, FilledCount);
                return;
            case nameof(Spacing):
                Spacing = Conversions.IntFromString(value, Spacing);
                return;
            case nameof(AutoSize):
                AutoSize = Conversions.BooleanFromString(value, AutoSize);
                return;
            case nameof(Orientation):
                if (Enum.TryParse(value, true, out IconStripOrientation parsedOrientation))
                    Orientation = parsedOrientation;
                else
                    throw new INIConfigException($"Invalid Orientation value '{value}' for {Name}. Valid values: Horizontal, Vertical.");

                return;
        }

        base.ParseControlINIAttribute(iniFile, key, value);
    }

    private Texture2D? LoadOptionalTexture(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        if (AssetLoader.AssetExists(name))
            return AssetLoader.LoadTexture(name);

        lock (reportedMissingTextures)
        {
            if (reportedMissingTextures.Add(name))
                Logger.Log($"XNAIconStrip: texture '{name}' for control '{Name}' was not found; nothing will be drawn.");
        }

        return null;
    }

    private IEnumerable<Texture2D> EnumerateIcons()
    {
        if (icons != null)
        {
            foreach (Texture2D icon in icons)
            {
                if (icon != null)
                    yield return icon;
            }

            yield break;
        }

        for (int i = 0; i < count; i++)
        {
            Texture2D? icon = i < filledCount ? filledTexture ?? texture : texture ?? filledTexture;

            if (icon != null)
                yield return icon;
        }
    }

    private void RefreshSizeFromContent()
    {
        if (!autoSize)
            return;

        int length = 0;
        int thickness = 0;
        int drawn = 0;

        foreach (Texture2D icon in EnumerateIcons())
        {
            if (orientation == IconStripOrientation.Horizontal)
            {
                length += icon.Width;
                thickness = Math.Max(thickness, icon.Height);
            }
            else
            {
                length += icon.Height;
                thickness = Math.Max(thickness, icon.Width);
            }

            drawn++;
        }

        if (drawn > 1)
            length += spacing * (drawn - 1);

        if (orientation == IconStripOrientation.Horizontal)
            ClientRectangle = new Rectangle(X, Y, length, thickness);
        else
            ClientRectangle = new Rectangle(X, Y, thickness, length);
    }

    public override void Draw(GameTime gameTime)
    {
        int position = 0;

        foreach (Texture2D icon in EnumerateIcons())
        {
            Rectangle destination = orientation == IconStripOrientation.Horizontal
                ? new Rectangle(position, (Height - icon.Height) / 2, icon.Width, icon.Height)
                : new Rectangle((Width - icon.Width) / 2, position, icon.Width, icon.Height);

            if (autoSize || (destination.X < Width && destination.Y < Height))
                DrawTexture(icon, destination, RemapColor);

            position += (orientation == IconStripOrientation.Horizontal ? icon.Width : icon.Height) + spacing;
        }

        base.Draw(gameTime);
    }
}
