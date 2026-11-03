#nullable enable
using Microsoft.Xna.Framework;

using Rampastring.Tools;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;

namespace ClientGUI;

/// <summary>
/// A label that can limit the width of its text. Text wider than <see cref="MaxWidth"/>
/// is cut to fit, which keeps bound data such as room and player names inside their column.
/// An optional <see cref="Suffix"/> is always kept visible after the cut text.
/// </summary>
public class XNAClientLabel : XNALabel
{
    public XNAClientLabel(WindowManager windowManager) : base(windowManager)
    {
    }

    private int maxWidth;
    private string suffix = string.Empty;
    private string displayText = string.Empty;

    /// <summary>
    /// The maximum width of the drawn text (including the suffix) in pixels. Zero means unlimited.
    /// </summary>
    public int MaxWidth
    {
        get => maxWidth;
        set
        {
            maxWidth = value < 0 ? 0 : value;
            RefreshDisplayText();
        }
    }

    /// <summary>
    /// Text drawn after <see cref="Text"/> that is never cut by <see cref="MaxWidth"/>,
    /// such as a status in parentheses.
    /// </summary>
    public string Suffix
    {
        get => suffix;
        set
        {
            suffix = value ?? string.Empty;
            RefreshDisplayText();
        }
    }

    public override string Text
    {
        get => base.Text;
        set
        {
            base.Text = value;
            RefreshDisplayText();
        }
    }

    /// <summary>
    /// The text that is actually drawn, after the width limit and suffix have been applied.
    /// </summary>
    public string DisplayText => displayText;

    private void RefreshDisplayText()
    {
        string text = base.Text ?? string.Empty;

        if (maxWidth > 0 && text.Length > 0)
        {
            int suffixWidth = suffix.Length > 0 ? (int)Renderer.GetTextDimensions(suffix, FontIndex).X : 0;
            int availableWidth = maxWidth - suffixWidth;
            text = availableWidth > 0 ? Renderer.GetStringWithLimitedWidth(text, FontIndex, availableWidth) : string.Empty;
        }

        displayText = text + suffix;

        if (displayText.Length > 0)
        {
            Vector2 textSize = Renderer.GetTextDimensions(displayText, FontIndex);
            Width = (int)textSize.X;
            Height = (int)textSize.Y;
        }
    }

    protected override void ParseControlINIAttribute(IniFile iniFile, string key, string value)
    {
        switch (key)
        {
            case nameof(MaxWidth):
                MaxWidth = Conversions.IntFromString(value, MaxWidth);
                return;
            case nameof(Suffix):
                Suffix = value.Replace("@", System.Environment.NewLine);
                return;
            case "FontIndex":
                base.ParseControlINIAttribute(iniFile, key, value);
                RefreshDisplayText();
                return;
        }

        base.ParseControlINIAttribute(iniFile, key, value);
    }

    public override void Draw(GameTime gameTime)
    {
        if (displayText.Length > 0)
            DrawStringWithShadow(displayText, FontIndex, Vector2.Zero, TextColor, 1.0f, TextShadowDistance);

        DrawChildren(gameTime);
    }
}
