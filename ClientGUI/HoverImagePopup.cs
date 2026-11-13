#nullable enable
using System;

using ClientCore;

using ClientGUI.Templating;

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;

namespace ClientGUI;

/// <summary>
/// A popup that shows an image beside another control or the cursor, such as an
/// enlarged map preview while the cursor is over a thumbnail. Like <see cref="ToolTip"/>, it is
/// added to the owner's window and drawn above everything else.
/// </summary>
public class HoverImagePopup : XNAControl
{
    private const int PADDING = 3;
    private const int CURSOR_OFFSET = 18;
    private const int ANCHOR_GAP = 12;
    private const float FADE_IN_RATE_PER_SECOND = 8f;

    private object? image;
    private string? caption;
    private Rectangle anchor;
    private float alpha;

    /// <param name="windowManager">The window manager.</param>
    /// <param name="owner">The control the popup belongs to. It must already have a parent.</param>
    public HoverImagePopup(WindowManager windowManager, XNAControl owner) : base(windowManager)
    {
        if (owner?.Parent == null)
            throw new ArgumentException("The owner of a hover image popup must have a parent.", nameof(owner));

        InputEnabled = false;
        DrawOrder = int.MaxValue;
        Visible = false;
        GetWindow(owner.Parent).AddChild(this);
    }

    /// <summary>
    /// The largest size the image is shown at. Images are scaled to fit, keeping their aspect ratio.
    /// </summary>
    public Point MaxImageSize { get; set; } = new(320, 200);

    /// <summary>
    /// Shows an image, or keeps showing it if it is already shown.
    /// </summary>
    /// <param name="newImage">A <see cref="Texture2D"/>, <see cref="TemplateIcon"/> or <see cref="ThumbnailSource"/>.</param>
    /// <param name="newCaption">Text shown under the image, or null.</param>
    /// <param name="newAnchor">The area of the control the image belongs to, in cursor coordinates.
    /// The image is shown beside it rather than over it, so it doesn't cover the control or others
    /// lined up under it. <see cref="Rectangle.Empty"/> shows the image next to the cursor instead.</param>
    public void Show(object newImage, string? newCaption, Rectangle newAnchor = default)
    {
        // Fade in only when the popup appears: rows are re-bound often, and each bind can hand
        // over a new (but equivalent) image source for the same picture.
        if (image == null)
            alpha = 0f;

        image = newImage;
        caption = string.IsNullOrEmpty(newCaption) ? null : newCaption;
        anchor = newAnchor;
        Visible = true;
    }

    public void Hide()
    {
        image = null;
        caption = null;
        anchor = Rectangle.Empty;
        alpha = 0f;
        Visible = false;
    }

    private static XNAControl GetWindow(XNAControl control)
    {
        while (control is not XNAWindow && control is not INItializableWindow && control.Parent != null)
            control = control.Parent;

        return control;
    }

    private Texture2D? GetTexture() => image switch
    {
        Texture2D texture => texture,
        TemplateIcon icon => icon.Texture,
        ThumbnailSource source => source.GetTexture(MaxImageSize.X, MaxImageSize.Y),
        _ => null
    };

    public override void Update(GameTime gameTime)
    {
        if (image != null)
            alpha = Math.Min(1f, alpha + FADE_IN_RATE_PER_SECOND * (float)gameTime.ElapsedGameTime.TotalSeconds);

        base.Update(gameTime);
    }

    public override void Draw(GameTime gameTime)
    {
        Texture2D? texture = GetTexture();

        // A thumbnail that is still loading shows up as soon as it is ready.
        if (texture == null || texture.Width == 0 || texture.Height == 0)
            return;

        double scale = Math.Min(MaxImageSize.X / (double)texture.Width, MaxImageSize.Y / (double)texture.Height);
        int imageWidth = Math.Max(1, (int)Math.Round(texture.Width * scale));
        int imageHeight = Math.Max(1, (int)Math.Round(texture.Height * scale));

        int fontIndex = ClientConfiguration.Instance.ToolTipFontIndex;
        Vector2 captionSize = caption == null ? Vector2.Zero : Renderer.GetTextDimensions(caption, fontIndex);
        int captionHeight = caption == null ? 0 : (int)captionSize.Y + PADDING;

        int width = Math.Max(imageWidth, (int)captionSize.X) + PADDING * 2;
        int height = imageHeight + captionHeight + PADDING * 2;

        int x;
        int y;

        if (anchor.IsEmpty)
        {
            // Below and to the right of the cursor, flipped to the other side where it would leave the screen.
            Point cursor = WindowManager.Cursor.Location;
            x = cursor.X + CURSOR_OFFSET;
            y = cursor.Y + CURSOR_OFFSET;

            if (x + width > WindowManager.RenderResolutionX)
                x = Math.Max(0, cursor.X - CURSOR_OFFSET - width);

            if (y + height > WindowManager.RenderResolutionY)
                y = Math.Max(0, cursor.Y - CURSOR_OFFSET - height);
        }
        else
        {
            // Right of the control (left where there is no room), vertically centered on it and
            // kept on the screen. It stays put while the cursor moves over the control.
            x = anchor.Right + ANCHOR_GAP;

            if (x + width > WindowManager.RenderResolutionX)
                x = Math.Max(0, anchor.X - ANCHOR_GAP - width);

            y = anchor.Y + (anchor.Height - height) / 2;
            y = Math.Max(0, Math.Min(y, WindowManager.RenderResolutionY - height));
        }

        ClientRectangle = new Rectangle(x, y, width, height);

        Renderer.FillRectangle(ClientRectangle, UISettings.ActiveSettings.BackgroundColor * alpha);
        Renderer.DrawTexture(texture, new Rectangle(x + (width - imageWidth) / 2, y + PADDING, imageWidth, imageHeight), Color.White * alpha);
        Renderer.DrawRectangle(ClientRectangle, UISettings.ActiveSettings.PanelBorderColor * alpha);

        if (caption != null)
        {
            Renderer.DrawString(caption, fontIndex, new Vector2(x + PADDING, y + PADDING + imageHeight + PADDING),
                UISettings.ActiveSettings.AltColor * alpha, 1.0f);
        }
    }
}
