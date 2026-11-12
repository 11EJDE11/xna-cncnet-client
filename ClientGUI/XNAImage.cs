#nullable enable
using System;
using System.Collections.Generic;

using ClientGUI.Templating;

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

using Rampastring.Tools;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;

namespace ClientGUI;

/// <summary>
/// How an <see cref="XNAImage"/> fits its texture into its bounds.
/// </summary>
public enum ImageStretchMode
{
    /// <summary>The texture is scaled to fill the control, ignoring its aspect ratio.</summary>
    Stretch,

    /// <summary>The texture is scaled uniformly to fit inside the control and centered.</summary>
    Fit,

    /// <summary>The texture is drawn at its natural size, centered; parts outside the control are cut off.</summary>
    Center,

    /// <summary>The texture is drawn at its natural size from the top-left corner; parts outside the control are cut off.</summary>
    None,

    /// <summary>The texture is scaled uniformly to cover the whole control and centered; the overflow is cut off.</summary>
    Fill
}

/// <summary>
/// A panel that displays a texture in its foreground. Unlike a panel background, the
/// texture is optional and can be replaced by a placeholder, scaled to fit, sized to
/// automatically, or resolved lazily from a <see cref="ThumbnailSource"/> such as a map
/// preview that is still loading.
/// </summary>
public class XNAImage : XNAPanel
{
    private static readonly HashSet<string> reportedMissingTextures = new(StringComparer.OrdinalIgnoreCase);

    public XNAImage(WindowManager windowManager) : base(windowManager)
    {
        DrawBorders = false;
    }

    private Texture2D? texture;
    private bool autoSize;

    /// <summary>
    /// The texture to draw. Ignored while <see cref="Source"/> provides one.
    /// </summary>
    public Texture2D? Texture
    {
        get => texture;
        set
        {
            texture = value;
            RefreshAutoSize();
        }
    }

    /// <summary>
    /// A lazily resolved image. It is asked for a texture that fits the control every
    /// time the control draws, so a texture that becomes available later shows up by itself.
    /// </summary>
    public ThumbnailSource? Source { get; set; }

    /// <summary>
    /// Drawn while no texture is available.
    /// </summary>
    public Texture2D? PlaceholderTexture { get; set; }

    public ImageStretchMode Stretch { get; set; } = ImageStretchMode.Fit;

    /// <summary>
    /// Whether the control takes the size of its <see cref="Texture"/> whenever the texture
    /// changes. Lazily resolved sources never resize the control.
    /// </summary>
    public bool AutoSize
    {
        get => autoSize;
        set
        {
            autoSize = value;
            RefreshAutoSize();
        }
    }

    /// <summary>
    /// The texture currently shown: the source's texture, <see cref="Texture"/> or the placeholder.
    /// </summary>
    public Texture2D? CurrentTexture
        => GetSourceTexture() ?? texture ?? PlaceholderTexture;

    private Texture2D? GetSourceTexture()
    {
        if (Source == null)
            return null;

        if (Stretch != ImageStretchMode.Fill)
            return Source.GetTexture(Width, Height);

        // Sources fit their image inside the requested bounds. A square of twice the larger
        // side leaves enough resolution to cover the control for any common aspect ratio.
        int side = Math.Max(Width, Height) * 2;
        return Source.GetTexture(side, side);
    }

    private void RefreshAutoSize()
    {
        if (autoSize && texture != null)
            ClientRectangle = new Rectangle(X, Y, texture.Width, texture.Height);
    }

    protected override void ParseControlINIAttribute(IniFile iniFile, string key, string value)
    {
        switch (key)
        {
            case nameof(Texture):
                Source = null;
                Texture = LoadOptionalTexture(value);
                return;
            case nameof(PlaceholderTexture):
                PlaceholderTexture = LoadOptionalTexture(value);
                return;
            case nameof(AutoSize):
                AutoSize = Conversions.BooleanFromString(value, AutoSize);
                return;
            case nameof(Stretch):
                if (Enum.TryParse(value, true, out ImageStretchMode stretch))
                    Stretch = stretch;
                else
                    throw new INIConfigException($"Invalid Stretch value '{value}' for {Name}. Valid values: Stretch, Fit, Fill, Center, None.");

                return;
        }

        base.ParseControlINIAttribute(iniFile, key, value);
    }

    /// <summary>
    /// Loads a texture by asset name, returning null for an empty name or a missing asset
    /// so that optional icons simply draw nothing.
    /// </summary>
    private Texture2D? LoadOptionalTexture(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        if (AssetLoader.AssetExists(name))
            return AssetLoader.LoadTexture(name);

        lock (reportedMissingTextures)
        {
            if (reportedMissingTextures.Add(name))
                Logger.Log($"XNAImage: texture '{name}' for control '{Name}' was not found; nothing will be drawn.");
        }

        return null;
    }

    public override void Draw(GameTime gameTime)
    {
        DrawPanel();

        Texture2D? currentTexture = CurrentTexture;

        if (currentTexture != null && Width > 0 && Height > 0)
            DrawImage(currentTexture);

        DrawChildren(gameTime);

        if (DrawBorders)
            DrawPanelBorders();
    }

    private void DrawImage(Texture2D image)
    {
        switch (Stretch)
        {
            case ImageStretchMode.Stretch:
                DrawTexture(image, new Rectangle(0, 0, Width, Height), RemapColor);
                return;

            case ImageStretchMode.Fit:
                double scale = Math.Min(Width / (double)image.Width, Height / (double)image.Height);
                int drawWidth = Math.Max(1, (int)Math.Round(image.Width * scale));
                int drawHeight = Math.Max(1, (int)Math.Round(image.Height * scale));
                DrawTexture(image, new Rectangle((Width - drawWidth) / 2, (Height - drawHeight) / 2, drawWidth, drawHeight), RemapColor);
                return;

            case ImageStretchMode.Fill:
                double coverScale = Math.Max(Width / (double)image.Width, Height / (double)image.Height);
                int sourceWidth = Math.Min(image.Width, Math.Max(1, (int)Math.Round(Width / coverScale)));
                int sourceHeight = Math.Min(image.Height, Math.Max(1, (int)Math.Round(Height / coverScale)));
                DrawTexture(image,
                    new Rectangle((image.Width - sourceWidth) / 2, (image.Height - sourceHeight) / 2, sourceWidth, sourceHeight),
                    new Rectangle(0, 0, Width, Height), RemapColor);
                return;

            case ImageStretchMode.Center:
                DrawClipped(image, (Width - image.Width) / 2, (Height - image.Height) / 2);
                return;

            case ImageStretchMode.None:
                DrawClipped(image, 0, 0);
                return;
        }
    }

    /// <summary>
    /// Draws the texture at its natural size at the given offset, cutting off the parts
    /// that fall outside the control.
    /// </summary>
    private void DrawClipped(Texture2D image, int x, int y)
    {
        int sourceX = x >= 0 ? 0 : -x;
        int sourceY = y >= 0 ? 0 : -y;
        int destinationX = Math.Max(x, 0);
        int destinationY = Math.Max(y, 0);
        int width = Math.Min(image.Width - sourceX, Width - destinationX);
        int height = Math.Min(image.Height - sourceY, Height - destinationY);

        if (width <= 0 || height <= 0)
            return;

        DrawTexture(image, new Rectangle(sourceX, sourceY, width, height),
            new Rectangle(destinationX, destinationY, width, height), RemapColor);
    }
}
