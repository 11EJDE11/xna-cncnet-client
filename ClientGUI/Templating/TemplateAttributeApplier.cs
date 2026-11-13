#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

using ClientCore.Extensions;

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

using Rampastring.Tools;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;

namespace ClientGUI.Templating;

/// <summary>
/// Applies evaluated template bindings to controls.
/// <para>
/// Bound values have already been through translation when the template was parsed, so they
/// must not be routed through <see cref="XNAControl.ParseINIAttribute"/> for the attributes that
/// <see cref="TranslationINIParser"/> intercepts: it would look the substituted text up as a
/// translation key and could replace it with a translated template string. Those attributes are
/// therefore set here directly, mirroring the parser's semantics; everything else goes through
/// the regular INI attribute path of the control.
/// </para>
/// </summary>
public static class TemplateAttributeApplier
{
    private delegate bool TextureTargetSetter(XNAControl control, object? value);

    private static readonly Dictionary<string, TextureTargetSetter> textureTargets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BackgroundTexture"] = (control, value) => SetTexture(control as XNAPanel, value, (panel, texture) => panel.BackgroundTexture = texture),
        ["Texture"] = (control, value) => control switch
        {
            XNAImage image => SetImageTexture(image, value),
            XNAIconStrip strip => SetTexture(strip, value, (s, texture) => s.Texture = texture),
            _ => false
        },
        ["FilledTexture"] = (control, value) => SetTexture(control as XNAIconStrip, value, (strip, texture) => strip.FilledTexture = texture),
        ["PlaceholderTexture"] = (control, value) => SetTexture(control as XNAImage, value, (image, texture) => image.PlaceholderTexture = texture),
        ["IdleTexture"] = (control, value) => SetTexture(control as XNAButton, value, (button, texture) => button.IdleTexture = texture),
        ["HoverTexture"] = (control, value) => SetTexture(control as XNAButton, value, (button, texture) => button.HoverTexture = texture),
    };

    /// <summary>
    /// Applies a bound attribute value to a control.
    /// </summary>
    /// <param name="control">The control.</param>
    /// <param name="iniFile">The INI file the template was read from.</param>
    /// <param name="key">The attribute name.</param>
    /// <param name="value">The evaluated value: text, or a raw field value for single-field bindings.</param>
    public static void Apply(XNAControl control, IniFile iniFile, string key, object? value)
    {
        // An icon with a tool tip is an image everywhere except in Icons lists, which keep the tool tip.
        if (value is TemplateIcon templateIcon)
            value = templateIcon.Texture;

        if (textureTargets.TryGetValue(key, out TextureTargetSetter? setter))
        {
            if (IsTextureValue(value))
            {
                if (!setter(control, value))
                {
                    throw new INIConfigException($"Attribute '{key}' of control '{control.Name}' ({control.GetType().Name}) " +
                        "cannot take an image value.");
                }

                return;
            }

            // A missing image (null field value) clears the target instead of being
            // parsed as an empty texture name.
            if (value == null && setter(control, null))
                return;
        }

        string text = BindingExpression.FormatValue(value);

        switch (key)
        {
            case "Text":
                control.Text = SafeText(control, text.FromIniString());
                return;
            case "Size":
                string[] size = text.Split(',');
                control.ClientRectangle = new Rectangle(control.X, control.Y, ParseInt(size[0], key), ParseInt(size[1], key));
                return;
            case "Width":
                control.Width = ParseInt(text, key);
                return;
            case "Height":
                control.Height = ParseInt(text, key);
                return;
            case "Location":
                string[] location = text.Split(',');
                control.ClientRectangle = new Rectangle(ParseInt(location[0], key), ParseInt(location[1], key), control.Width, control.Height);
                return;
            case "X":
                control.X = ParseInt(text, key);
                return;
            case "Y":
                control.Y = ParseInt(text, key);
                return;
            case "DistanceFromRightBorder":
                if (control.Parent != null)
                    control.X = control.Parent.Width - control.Width - ParseInt(text, key);

                return;
            case "DistanceFromBottomBorder":
                if (control.Parent != null)
                    control.Y = control.Parent.Height - control.Height - ParseInt(text, key);

                return;
            case "ToolTip" when control is IToolTipContainer toolTipContainer:
                toolTipContainer.ToolTipText = text.FromIniString();
                return;
            case "Suggestion" when control is XNASuggestionTextBox suggestionTextBox:
                suggestionTextBox.Suggestion = text.FromIniString();
                return;
            case "SolidColorBackgroundTexture" when control is XNAPanel panel:
                // XNAPanel creates a new texture every time it parses this key, and template
                // attributes are re-applied on every bind, so share one texture per color.
                panel.BackgroundTexture = GetSolidColorTexture(text);
                panel.PanelBackgroundDrawMode = PanelBackgroundImageDrawMode.STRETCHED;
                return;
        }

        control.ParseINIAttribute(iniFile, key, text);
    }

    /// <summary>
    /// Returns the attribute names that accept image values (textures and
    /// <see cref="ThumbnailSource"/> instances) from bindings.
    /// </summary>
    public static IEnumerable<string> TextureAttributeNames => textureTargets.Keys;

    /// <summary>
    /// Whether an attribute takes a comma-separated list of image bindings.
    /// Such attributes are split at top-level commas before binding and each part may be
    /// a texture, a list of textures, or an asset file name; empty parts are skipped.
    /// </summary>
    /// <summary>
    /// Whether a literal value of the attribute must still go through <see cref="Apply"/>
    /// because the control's own parser would allocate a new resource on every bind.
    /// </summary>
    public static bool IsSharedResourceAttribute(string key) => key.Equals("SolidColorBackgroundTexture", StringComparison.Ordinal);

    public static bool IsListAttribute(string key) => key.Equals("Icons", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Separates an icon's asset name from its tool tip in an <c>Icons</c> entry: <c>lockedgame.png|Locked</c>.
    /// </summary>
    public const char ICON_TOOLTIP_SEPARATOR = '|';

    /// <summary>
    /// Applies a list-valued attribute.
    /// </summary>
    /// <param name="control">The control.</param>
    /// <param name="key">The attribute name.</param>
    /// <param name="values">The evaluated parts.</param>
    public static void ApplyList(XNAControl control, string key, IReadOnlyList<object?> values)
    {
        if (control is not XNAIconStrip strip)
            throw new INIConfigException($"Attribute '{key}' is only supported on {nameof(XNAIconStrip)} controls, not on '{control.Name}' ({control.GetType().Name}).");

        var icons = new List<Texture2D>();
        var toolTips = new List<string?>();
        bool hasToolTips = false;

        void AddIcon(Texture2D texture, string? toolTip)
        {
            icons.Add(texture);
            toolTips.Add(toolTip);
            hasToolTips |= !string.IsNullOrEmpty(toolTip);
        }

        foreach (object? value in values)
        {
            switch (value)
            {
                case null:
                    break;
                case Texture2D texture:
                    AddIcon(texture, null);
                    break;
                case TemplateIcon icon:
                    AddIcon(icon.Texture, icon.ToolTip);
                    break;
                case IEnumerable<TemplateIcon> iconList:
                    foreach (TemplateIcon icon in iconList)
                        AddIcon(icon.Texture, icon.ToolTip);

                    break;
                case IReadOnlyList<Texture2D> textures:
                    foreach (Texture2D texture in textures)
                        AddIcon(texture, null);

                    break;
                case ThumbnailSource:
                    throw new INIConfigException($"Attribute '{key}' of '{control.Name}' cannot show lazily loaded images; use an {nameof(XNAImage)} for those.");
                case string entry:
                    int separator = entry.IndexOf(ICON_TOOLTIP_SEPARATOR);
                    string assetName = separator < 0 ? entry : entry.Substring(0, separator);
                    string? toolTip = separator < 0 ? null : entry.Substring(separator + 1).Trim().FromIniString();
                    Texture2D? asset = LoadOptionalAsset(control, assetName);

                    if (asset != null)
                        AddIcon(asset, toolTip);

                    break;
                default:
                    throw new INIConfigException($"Attribute '{key}' of '{control.Name}' received a value of type {value.GetType().Name}, expected images.");
            }
        }

        strip.SetIcons(icons, hasToolTips ? toolTips : null);
    }

    private static readonly HashSet<string> reportedMissingAssets = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, Texture2D> solidColorTextures = new(StringComparer.Ordinal);

    private static Texture2D GetSolidColorTexture(string colorText)
    {
        string key = colorText.Trim();

        if (!solidColorTextures.TryGetValue(key, out Texture2D? texture) || texture.IsDisposed)
        {
            texture = AssetLoader.CreateTexture(AssetLoader.GetColorFromString(key), 2, 2);
            solidColorTextures[key] = texture;
        }

        return texture;
    }

    private static Texture2D? LoadOptionalAsset(XNAControl control, string name)
    {
        name = name.Trim();

        if (name.Length == 0)
            return null;

        if (AssetLoader.AssetExists(name))
            return AssetLoader.LoadTexture(name);

        lock (reportedMissingAssets)
        {
            if (reportedMissingAssets.Add(name))
                Logger.Log($"Template binding: texture '{name}' for control '{control.Name}' was not found; it is skipped.");
        }

        return null;
    }

    private static bool IsTextureValue(object? value)
        => value is Texture2D || value is ThumbnailSource || value is IReadOnlyList<Texture2D>;

    private static string SafeText(XNAControl control, string text)
    {
        // Bound text comes from data (player names, room names) and may contain characters
        // the font cannot render; replace those like the hand-written list boxes used to.
        return control switch
        {
            XNALabel label => Renderer.GetSafeString(text, label.FontIndex),
            XNAButton button => Renderer.GetSafeString(text, button.FontIndex),
            _ => text
        };
    }

    private static int ParseInt(string text, string key)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int result))
            throw new INIConfigException($"Attribute '{key}' expects an integer but the bound value was '{text}'.");

        return result;
    }

    private static bool SetTexture<T>(T? control, object? value, Action<T, Texture2D?> setter) where T : XNAControl
    {
        if (control == null)
            return false;

        switch (value)
        {
            case null:
                setter(control, null);
                return true;
            case Texture2D texture:
                setter(control, texture);
                return true;
            case ThumbnailSource source:
                // Controls without a lazy source resolve the thumbnail once; they pick up a
                // texture that becomes available later on their next bind.
                setter(control, source.GetTexture(control.Width, control.Height));
                return true;
            default:
                return false;
        }
    }

    private static bool SetImageTexture(XNAImage image, object? value)
    {
        switch (value)
        {
            case null:
                image.Source = null;
                image.Texture = null;
                return true;
            case Texture2D texture:
                image.Source = null;
                image.Texture = texture;
                return true;
            case ThumbnailSource source:
                image.Texture = null;
                image.Source = source;
                return true;
            default:
                return false;
        }
    }

}
