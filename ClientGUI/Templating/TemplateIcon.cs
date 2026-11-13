#nullable enable
using System;

using Microsoft.Xna.Framework.Graphics;

namespace ClientGUI.Templating;

/// <summary>
/// An icon with an optional tool tip. Field providers return these (or lists of them) for
/// icon fields whose meaning is not obvious from the image, such as game option icons; an
/// <see cref="XNAIconStrip"/> in a template then shows the tool tip of the icon under the cursor.
/// </summary>
public sealed class TemplateIcon
{
    public TemplateIcon(Texture2D texture, string? toolTip = null)
    {
        Texture = texture ?? throw new ArgumentNullException(nameof(texture));
        ToolTip = toolTip;
    }

    public Texture2D Texture { get; }

    public string? ToolTip { get; }
}
