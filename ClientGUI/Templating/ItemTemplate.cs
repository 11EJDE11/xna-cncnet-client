#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

using ClientCore.Extensions;
using ClientCore.I18N;

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

using Rampastring.Tools;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;

namespace ClientGUI.Templating;

/// <summary>
/// A control layout read from an INI section, instantiated once per visible row of a
/// <see cref="XNATemplatedListBox"/> and re-bound to data as rows scroll.
/// <para>
/// The template section describes the row panel. Its <c>$CC</c> keys create child controls
/// (<c>$CC0=lblName:XNALabel</c>) whose own sections describe them, recursively, exactly like
/// window INI files. Every attribute value may contain <c>{Field}</c> placeholders (see
/// <see cref="BindingExpression"/>); keys starting with <c>$</c> are integer expressions
/// evaluated by <see cref="Parser"/> relative to the row (<c>$X=getRight(imgIcon) + 2</c>).
/// All attributes are re-applied in INI order on every bind, so positions written after a
/// bound width follow it.
/// </para>
/// </summary>
public sealed class ItemTemplate
{
    private const string CHILD_CONTROL_KEY_PREFIX = "$CC";
    private const string DYNAMIC_KEY_PREFIX = "$";

    private static readonly HashSet<string> unsupportedAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        // Padding grows the control relative to its current size, so re-applying it on every bind would accumulate.
        "Padding"
    };

    private static readonly HashSet<string> defaultLevelTranslatedAttributes = new(StringComparer.Ordinal)
    {
        "Text", "ToolTip", "Suggestion", "Suffix"
    };

    private static readonly HashSet<string> verboseLevelTranslatedAttributes = new(StringComparer.Ordinal)
    {
        "Size", "Width", "Height", "Location", "X", "Y", "DistanceFromRightBorder", "DistanceFromBottomBorder"
    };

    /// <summary>
    /// Attributes whose result depends on the size of the control or its parent at the time they
    /// are applied. They are re-applied on every bind even when their value is constant, because
    /// bound text or icons can change those sizes.
    /// </summary>
    private static readonly HashSet<string> sizeRelativeAttributes = new(StringComparer.Ordinal)
    {
        "DistanceFromRightBorder", "DistanceFromBottomBorder", "FillWidth", "FillHeight"
    };

    /// <summary>
    /// The tool tip of a template control. Rows do not receive input, so the list shows it on their behalf.
    /// </summary>
    internal const string TOOLTIP_ATTRIBUTE = "ToolTip";

    /// <summary>
    /// The command that a click on a template control raises through the list's ItemCommand event.
    /// </summary>
    internal const string COMMAND_ATTRIBUTE = "Command";

    /// <summary>
    /// An image the list shows enlarged beside a template control while the cursor is over it,
    /// such as a bigger map preview over a thumbnail.
    /// </summary>
    internal const string HOVER_IMAGE_ATTRIBUTE = "HoverImage";

    /// <summary>
    /// The prefix of the built-in field that tells whether the cursor is over a named control of the row.
    /// </summary>
    internal const string HOVERED_PART_FIELD_PREFIX = "$Hovered:";

    private readonly ControlDefinition root;
    private HashSet<string>? fieldNames;

    private ItemTemplate(IniFile iniFile, ControlDefinition root)
    {
        IniFile = iniFile;
        this.root = root;
    }

    /// <summary>
    /// The name of the INI section the template was read from. Row panels are given this name.
    /// </summary>
    public string SectionName => root.Name;

    /// <summary>
    /// The INI file the template was read from.
    /// </summary>
    public IniFile IniFile { get; }

    /// <summary>
    /// The names of all fields the template reads, as written in its placeholders.
    /// </summary>
    public IReadOnlyCollection<string> FieldNames => fieldNames ??= CollectFieldNames();

    /// <summary>
    /// Whether the template reads <c>{$Hovered:control}</c> fields, so that its rows must be
    /// re-bound when the cursor moves between their controls.
    /// </summary>
    public bool UsesHoveredPartFields
    {
        get
        {
            foreach (string name in FieldNames)
            {
                if (name.StartsWith(HOVERED_PART_FIELD_PREFIX, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Returns the template's field names that the given check rejects.
    /// </summary>
    /// <param name="isKnownField">Returns true for the fields the list can resolve.</param>
    public List<string> FindUnknownFields(Func<string, bool> isKnownField)
    {
        var unknown = new List<string>();

        foreach (string name in FieldNames)
        {
            if (!isKnownField(name))
                unknown.Add(name);
        }

        unknown.Sort(StringComparer.OrdinalIgnoreCase);
        return unknown;
    }

    private HashSet<string> CollectFieldNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<ControlDefinition>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            ControlDefinition definition = pending.Pop();

            foreach (AttributeDefinition attribute in definition.Attributes)
            {
                if (attribute.Expression != null)
                    names.UnionWith(attribute.Expression.FieldNames);

                if (attribute.ListExpressions != null)
                {
                    foreach (BindingExpression expression in attribute.ListExpressions)
                        names.UnionWith(expression.FieldNames);
                }
            }

            foreach (ControlDefinition child in definition.Children)
                pending.Push(child);
        }

        return names;
    }

    /// <summary>
    /// Reads a template from a section of an INI file.
    /// </summary>
    /// <param name="iniFile">The INI file.</param>
    /// <param name="sectionName">The name of the template section.</param>
    /// <exception cref="INIConfigException">The section is missing or malformed.</exception>
    public static ItemTemplate FromIni(IniFile iniFile, string sectionName)
    {
        if (iniFile == null)
            throw new ArgumentNullException(nameof(iniFile));

        if (string.IsNullOrWhiteSpace(sectionName))
            throw new INIConfigException("Item template section name cannot be empty.");

        if (iniFile.GetSection(sectionName) == null)
            throw new INIConfigException($"Item template section [{sectionName}] was not found.");

        var path = new List<string>();
        ControlDefinition root = ReadDefinition(iniFile, sectionName, typeName: null, parentName: null, path);
        return new ItemTemplate(iniFile, root);
    }

    /// <summary>
    /// Reads a template from INI text, such as an embedded default template.
    /// </summary>
    /// <param name="iniText">The INI contents.</param>
    /// <param name="sectionName">The name of the template section.</param>
    public static ItemTemplate FromIniText(string iniText, string sectionName)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(iniText));
        var iniFile = new IniFile(stream, false);
        return FromIni(iniFile, sectionName);
    }

    /// <summary>
    /// Reads the literal Width/Height (or Size) attributes of the template root, if present.
    /// Lists use them as the default item size.
    /// </summary>
    /// <param name="width">The literal width, or 0 if the template does not define one.</param>
    /// <param name="height">The literal height, or 0 if the template does not define one.</param>
    /// <returns>True if at least one dimension is defined.</returns>
    public bool TryGetStaticSize(out int width, out int height)
    {
        width = 0;
        height = 0;

        foreach (AttributeDefinition attribute in root.Attributes)
        {
            if (attribute.IsDynamic || attribute.Expression != null)
                continue;

            switch (attribute.Name)
            {
                case "Width":
                    int.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out width);
                    break;
                case "Height":
                    int.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out height);
                    break;
                case "Size":
                    string[] parts = attribute.Value.Split(',');
                    if (parts.Length == 2)
                    {
                        int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out width);
                        int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out height);
                    }

                    break;
            }
        }

        return width > 0 || height > 0;
    }

    /// <summary>
    /// Creates the controls described by the template. The returned root panel is not yet
    /// added to a parent; the caller adds it and then binds data with <see cref="TemplateInstance.Bind"/>.
    /// </summary>
    /// <param name="windowManager">The window manager.</param>
    public TemplateInstance Instantiate(WindowManager windowManager)
    {
        if (windowManager == null)
            throw new ArgumentNullException(nameof(windowManager));

        var rootPanel = new XNAPanel(windowManager)
        {
            Name = root.Name,
            DrawBorders = false,
            DrawMode = ControlDrawMode.NORMAL
        };

        var bindings = new List<ControlBinding>();
        var rootBinding = new ControlBinding(rootPanel, root);
        bindings.Add(rootBinding);
        CreateChildren(windowManager, rootPanel, root, bindings);
        rootBinding.SubtreeEnd = bindings.Count - 1;

        return new TemplateInstance(this, rootPanel, bindings);
    }

    private static void CreateChildren(WindowManager windowManager, XNAControl parent, ControlDefinition definition, List<ControlBinding> bindings)
    {
        foreach (ControlDefinition childDefinition in definition.Children)
        {
            XNAControl child = ClientGUICreator.GetXnaControl(childDefinition.TypeName!);
            child.Name = childDefinition.Name;
            parent.AddChildWithoutInitialize(child);
            var binding = new ControlBinding(child, childDefinition);
            bindings.Add(binding);
            CreateChildren(windowManager, child, childDefinition, bindings);
            binding.SubtreeEnd = bindings.Count - 1;
            child.Initialize();
        }
    }

    private static ControlDefinition ReadDefinition(IniFile iniFile, string sectionName, string? typeName, string? parentName, List<string> path)
    {
        if (path.Contains(sectionName))
            throw new INIConfigException($"Item template section [{sectionName}] contains itself: {string.Join(" -> ", path)} -> {sectionName}");

        path.Add(sectionName);

        var definition = new ControlDefinition(sectionName, typeName);
        IniSection? section = iniFile.GetSection(sectionName);

        if (section != null)
        {
            foreach (KeyValuePair<string, string> kvp in section.Keys)
            {
                if (kvp.Key.StartsWith(CHILD_CONTROL_KEY_PREFIX, StringComparison.Ordinal))
                {
                    (string childName, string childTypeName) = ParseChildControlDefinition(sectionName, kvp.Value);
                    definition.Children.Add(ReadDefinition(iniFile, childName, childTypeName, sectionName, path));
                    continue;
                }

                if (unsupportedAttributes.Contains(kvp.Key))
                    throw new INIConfigException($"Attribute '{kvp.Key}' is not supported in item templates (section [{sectionName}]).");

                definition.Attributes.Add(ReadAttribute(sectionName, parentName, kvp.Key, kvp.Value));
            }
        }

        MarkConstantAttributes(definition);

        path.RemoveAt(path.Count - 1);
        return definition;
    }

    /// <summary>
    /// Marks the attributes that only need to be applied once, when a row is created: those with a
    /// constant value that come before the control's first bound or expression attribute (so that no
    /// bound value can have changed what they set) and that do not depend on sizes. Everything from
    /// the first bound attribute on is re-applied in INI order on every bind.
    /// </summary>
    private static void MarkConstantAttributes(ControlDefinition definition)
    {
        bool variableSeen = false;

        foreach (AttributeDefinition attribute in definition.Attributes)
        {
            variableSeen |= attribute.IsVariable;
            attribute.ApplyOnce = !variableSeen && !sizeRelativeAttributes.Contains(attribute.Name);
        }
    }

    private static (string Name, string TypeName) ParseChildControlDefinition(string sectionName, string keyValue)
    {
        string[] parts = keyValue.Split(new[] { ':' }, StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length != 2)
            throw new INIConfigException($"Invalid child control definition '{keyValue}' in item template section [{sectionName}].");

        string childName = parts[0];

        if (Array.Exists(childName.ToCharArray(), c => !char.IsLetterOrDigit(c) && c != '_'))
            throw new INIConfigException($"Names of item template controls must consist of letters, digits and underscores only. Offending name: {childName}");

        return (childName, parts[1]);
    }

    private static AttributeDefinition ReadAttribute(string controlName, string? parentName, string key, string value)
    {
        bool isDynamic = key.StartsWith(DYNAMIC_KEY_PREFIX, StringComparison.Ordinal);
        string attributeName = isDynamic ? key.Substring(DYNAMIC_KEY_PREFIX.Length) : key;

        if (isDynamic && attributeName.Length == 0)
            throw new INIConfigException($"Invalid attribute key '{key}' in item template section [{controlName}].");

        if (isDynamic && (attributeName == TOOLTIP_ATTRIBUTE || attributeName == COMMAND_ATTRIBUTE || attributeName == HOVER_IMAGE_ATTRIBUTE))
        {
            throw new INIConfigException($"'{key}' in item template section [{controlName}] takes text, not an expression. " +
                $"Write '{attributeName}=' instead.");
        }

        string translatedValue = Translate(controlName, parentName, attributeName, value);

        if (isDynamic)
        {
            if (BindingExpression.ContainsPlaceholders(translatedValue))
            {
                throw new INIConfigException($"Expression attribute '{key}' in item template section [{controlName}] cannot contain " +
                    "{{Field}} placeholders. Bind the plain attribute instead, or reference other controls with get-functions.");
            }

            return new AttributeDefinition(attributeName, translatedValue, expression: null, isDynamic: true);
        }

        if (TemplateAttributeApplier.IsListAttribute(attributeName))
            return new AttributeDefinition(attributeName, translatedValue, BindingExpression.ParseList(translatedValue));

        BindingExpression? expression = BindingExpression.ContainsPlaceholders(translatedValue)
            ? BindingExpression.Parse(translatedValue)
            : null;

        return new AttributeDefinition(attributeName, translatedValue, expression, isDynamic: false);
    }

    /// <summary>
    /// Translates a template attribute value using the same keys and notification levels as
    /// <see cref="TranslationINIParser"/>, so translators see the template text with its
    /// placeholders intact.
    /// </summary>
    private static string Translate(string controlName, string? parentName, string attributeName, string value)
    {
        TranslationNotificationLevel level;

        if (defaultLevelTranslatedAttributes.Contains(attributeName))
            level = TranslationNotificationLevel.Default;
        else if (TemplateAttributeApplier.IsListAttribute(attributeName) && value.IndexOf(TemplateAttributeApplier.ICON_TOOLTIP_SEPARATOR) >= 0)
            level = TranslationNotificationLevel.Default; // icons with tool tips, icon.png|Tool tip
        else if (verboseLevelTranslatedAttributes.Contains(attributeName))
            level = TranslationNotificationLevel.Verbose;
        else
            return value;

        string key = $"INI:Controls:{parentName ?? "Global"}:{controlName}:{attributeName}";
        string globalKey = $"INI:Controls:Global:{controlName}:{attributeName}";

        return Translation.Instance.LookUp(key, fallbackKey: globalKey, value, level);
    }

    internal sealed class ControlDefinition
    {
        public ControlDefinition(string name, string? typeName)
        {
            Name = name;
            TypeName = typeName;
        }

        public string Name { get; }

        /// <summary>
        /// The registered control type name, or null for the root panel.
        /// </summary>
        public string? TypeName { get; }

        public List<AttributeDefinition> Attributes { get; } = new();

        public List<ControlDefinition> Children { get; } = new();
    }

    internal sealed class AttributeDefinition
    {
        public AttributeDefinition(string name, string value, BindingExpression? expression, bool isDynamic)
        {
            Name = name;
            Value = value;
            Expression = expression;
            IsDynamic = isDynamic;
        }

        public AttributeDefinition(string name, string value, List<BindingExpression> listExpressions)
        {
            Name = name;
            Value = value;
            ListExpressions = listExpressions;
        }

        /// <summary>
        /// The attribute name without the <c>$</c> prefix.
        /// </summary>
        public string Name { get; }

        public string Value { get; }

        /// <summary>
        /// The parsed binding, or null when the value contains no placeholders.
        /// </summary>
        public BindingExpression? Expression { get; }

        /// <summary>
        /// Whether the value is an integer expression for <see cref="Parser"/>.
        /// </summary>
        public bool IsDynamic { get; }

        /// <summary>
        /// The parsed parts of a list-valued attribute such as <c>Icons</c>, or null.
        /// </summary>
        public List<BindingExpression>? ListExpressions { get; }

        /// <summary>
        /// Whether the value can differ between binds: bound, list-valued or an expression.
        /// </summary>
        public bool IsVariable => IsDynamic || Expression != null || ListExpressions != null;

        /// <summary>
        /// Whether the attribute is applied once when a row is created instead of on every bind.
        /// </summary>
        public bool ApplyOnce { get; set; }
    }

    internal sealed class ControlBinding
    {
        public ControlBinding(XNAControl control, ControlDefinition definition)
        {
            Control = control;
            Definition = definition;
        }

        public XNAControl Control { get; }

        public ControlDefinition Definition { get; }

        /// <summary>
        /// The index of the last binding in this control's subtree. Bindings are stored in pre-order.
        /// </summary>
        public int SubtreeEnd { get; set; }
    }
}

/// <summary>
/// A visible control of a row under a point, with the point relative to that control.
/// </summary>
/// <param name="Control">The control.</param>
/// <param name="Point">The point relative to the control's top-left corner.</param>
public readonly record struct TemplatePart(XNAControl Control, Point Point);

/// <summary>
/// The controls created from an <see cref="ItemTemplate"/> for one row.
/// </summary>
public sealed class TemplateInstance
{
    /// <summary>
    /// The position keys of a stack panel, applied again once its content has been arranged.
    /// </summary>
    private static readonly HashSet<string> positionAttributes = new(StringComparer.Ordinal)
    {
        "X", "Y", "Location", "DistanceFromRightBorder", "DistanceFromBottomBorder"
    };

    private readonly ItemTemplate template;
    private readonly List<ItemTemplate.ControlBinding> bindings;
    private readonly Dictionary<XNAControl, string> toolTips = new();
    private readonly Dictionary<XNAControl, string> commands = new();
    private readonly Dictionary<XNAControl, object> hoverImages = new();
    private readonly Stack<ItemTemplate.ControlBinding> openStackPanels = new();

    internal TemplateInstance(ItemTemplate template, XNAPanel root, List<ItemTemplate.ControlBinding> bindings)
    {
        this.template = template;
        Root = root;
        this.bindings = bindings;

        ApplyConstantAttributes();
    }

    /// <summary>
    /// The row panel.
    /// </summary>
    public XNAPanel Root { get; }

    /// <summary>
    /// The template this instance was created from.
    /// </summary>
    public ItemTemplate Template => template;

    /// <summary>
    /// Applies the template attributes that can change between items, substituting field values
    /// from the resolver. Constant attributes were applied when the instance was created.
    /// </summary>
    /// <param name="resolver">Resolves placeholder fields for the bound item.</param>
    public void Bind(BindingFieldResolver resolver)
    {
        if (resolver == null)
            throw new ArgumentNullException(nameof(resolver));

        Parser parser = GetParser();
        openStackPanels.Clear();

        for (int i = 0; i < bindings.Count; i++)
        {
            ItemTemplate.ControlBinding binding = bindings[i];

            foreach (ItemTemplate.AttributeDefinition attribute in binding.Definition.Attributes)
            {
                if (!attribute.ApplyOnce)
                    ApplyAttributeWithContext(parser, binding.Control, attribute, resolver);
            }

            if (binding.Control is XNAStackPanel)
                openStackPanels.Push(binding);

            // A stack panel is arranged as soon as its whole subtree is bound, innermost first,
            // so that later controls can position themselves relative to its final size.
            while (openStackPanels.Count > 0 && openStackPanels.Peek().SubtreeEnd == i)
                ArrangeStackPanel(parser, openStackPanels.Pop(), resolver);
        }
    }

    /// <summary>
    /// Returns the visible controls under a point relative to the row panel, from the row panel
    /// down to the innermost control. Empty if the point is outside the row.
    /// </summary>
    /// <param name="point">The point relative to the row panel.</param>
    public List<TemplatePart> GetPartsAt(Point point)
    {
        var parts = new List<TemplatePart>();

        if (!Root.Visible || point.X < 0 || point.Y < 0 || point.X >= Root.Width || point.Y >= Root.Height)
            return parts;

        XNAControl current = Root;
        Point local = point;
        parts.Add(new TemplatePart(Root, local));

        while (true)
        {
            XNAControl? hit = null;

            // Later children are drawn on top of earlier ones.
            for (int i = current.Children.Count - 1; i >= 0; i--)
            {
                XNAControl child = current.Children[i];

                if (child.Visible && child.ClientRectangle.Contains(local))
                {
                    hit = child;
                    break;
                }
            }

            if (hit == null)
                return parts;

            local = new Point(local.X - hit.X, local.Y - hit.Y);
            parts.Add(new TemplatePart(hit, local));
            current = hit;
        }
    }

    /// <summary>
    /// Returns the tool tip of the innermost part that has one: an icon's tool tip in an
    /// <see cref="XNAIconStrip"/>, or a control's <c>ToolTip</c> attribute.
    /// </summary>
    /// <param name="parts">The parts under the cursor, from <see cref="GetPartsAt"/>.</param>
    public string? GetToolTip(IReadOnlyList<TemplatePart> parts)
    {
        for (int i = parts.Count - 1; i >= 0; i--)
        {
            if (parts[i].Control is XNAIconStrip strip)
            {
                string? iconToolTip = strip.GetToolTipAt(parts[i].Point);

                if (!string.IsNullOrEmpty(iconToolTip))
                    return iconToolTip;
            }

            if (toolTips.TryGetValue(parts[i].Control, out string? toolTip))
                return toolTip;
        }

        return null;
    }

    /// <summary>
    /// Returns the <c>HoverImage</c> of the innermost part that has one: a <see cref="Texture2D"/>
    /// or a <see cref="ThumbnailSource"/>.
    /// </summary>
    /// <param name="parts">The parts under the cursor, from <see cref="GetPartsAt"/>.</param>
    /// <param name="source">The part the image belongs to, so the image can be shown beside it.</param>
    public object? GetHoverImage(IReadOnlyList<TemplatePart> parts, out TemplatePart source)
    {
        for (int i = parts.Count - 1; i >= 0; i--)
        {
            if (hoverImages.TryGetValue(parts[i].Control, out object? image))
            {
                source = parts[i];
                return image;
            }
        }

        source = default;
        return null;
    }

    /// <summary>
    /// Returns the <c>Command</c> of the innermost part that has one.
    /// </summary>
    /// <param name="parts">The parts under the cursor, from <see cref="GetPartsAt"/>.</param>
    public string? GetCommand(IReadOnlyList<TemplatePart> parts)
    {
        for (int i = parts.Count - 1; i >= 0; i--)
        {
            if (commands.TryGetValue(parts[i].Control, out string? command))
                return command;
        }

        return null;
    }

    private Parser GetParser() => Parser.Instance ?? new Parser(Root.WindowManager);

    /// <summary>
    /// Applies the attributes that do not change between binds.
    /// </summary>
    private void ApplyConstantAttributes()
    {
        Parser parser = GetParser();

        foreach (ItemTemplate.ControlBinding binding in bindings)
        {
            foreach (ItemTemplate.AttributeDefinition attribute in binding.Definition.Attributes)
            {
                if (attribute.ApplyOnce)
                    ApplyAttributeWithContext(parser, binding.Control, attribute, ResolveNoFields);
            }
        }
    }

    private static bool ResolveNoFields(string fieldName, out object? value)
    {
        value = null;
        return false;
    }

    private void ArrangeStackPanel(Parser parser, ItemTemplate.ControlBinding binding, BindingFieldResolver resolver)
    {
        ((XNAStackPanel)binding.Control).Arrange();

        // The panel's position keys ran before its content was arranged; apply them again now
        // that its size is known, so that DistanceFromRightBorder and the like see the final size.
        foreach (ItemTemplate.AttributeDefinition attribute in binding.Definition.Attributes)
        {
            if (positionAttributes.Contains(attribute.Name))
                ApplyAttributeWithContext(parser, binding.Control, attribute, resolver);
        }
    }

    private void ApplyAttributeWithContext(Parser parser, XNAControl control, ItemTemplate.AttributeDefinition attribute, BindingFieldResolver resolver)
    {
        try
        {
            ApplyAttribute(parser, control, attribute, resolver);
        }
        catch (Exception ex) when (ex is not INIConfigException)
        {
            throw new INIConfigException($"Failed to apply attribute '{attribute.Name}={attribute.Value}' of control " +
                $"'{control.Name}' in item template [{template.SectionName}]: {ex.Message}", ex);
        }
        catch (INIConfigException ex)
        {
            throw new INIConfigException($"{ex.Message} (attribute '{attribute.Name}' of control '{control.Name}' " +
                $"in item template [{template.SectionName}])", ex);
        }
    }

    private void ApplyAttribute(Parser parser, XNAControl control, ItemTemplate.AttributeDefinition attribute, BindingFieldResolver resolver)
    {
        if (attribute.Name == ItemTemplate.HOVER_IMAGE_ATTRIBUTE)
        {
            object? image = attribute.Expression != null ? attribute.Expression.EvaluateRaw(resolver) : attribute.Value;

            image = image switch
            {
                TemplateIcon icon => icon.Texture,
                string name when name.Trim().Length > 0 && AssetLoader.AssetExists(name.Trim()) => AssetLoader.LoadTexture(name.Trim()),
                Texture2D or ThumbnailSource => image,
                _ => null
            };

            if (image == null)
                hoverImages.Remove(control);
            else
                hoverImages[control] = image;

            return;
        }

        if (attribute.Name == ItemTemplate.TOOLTIP_ATTRIBUTE || attribute.Name == ItemTemplate.COMMAND_ATTRIBUTE)
        {
            // Handled by the template rather than the control: rows do not receive input, so the
            // list shows tool tips and raises commands for the part under the cursor.
            string text = attribute.Expression != null
                ? BindingExpression.FormatValue(attribute.Expression.EvaluateRaw(resolver))
                : attribute.Value;

            text = attribute.Name == ItemTemplate.TOOLTIP_ATTRIBUTE ? text.FromIniString() : text.Trim();
            Dictionary<XNAControl, string> target = attribute.Name == ItemTemplate.TOOLTIP_ATTRIBUTE ? toolTips : commands;

            if (text.Length == 0)
                target.Remove(control);
            else
                target[control] = text;

            return;
        }

        if (attribute.IsDynamic)
        {
            parser.SetPrimaryControl(Root);
            int result = parser.GetExprValue(attribute.Value, control);
            TemplateAttributeApplier.Apply(control, template.IniFile, attribute.Name, result.ToString(CultureInfo.InvariantCulture));
            return;
        }

        if (attribute.ListExpressions != null)
        {
            var values = new List<object?>(attribute.ListExpressions.Count);
            foreach (BindingExpression expression in attribute.ListExpressions)
                values.Add(expression.EvaluateRaw(resolver));

            TemplateAttributeApplier.ApplyList(control, attribute.Name, values);
            return;
        }

        if (attribute.Expression != null)
        {
            TemplateAttributeApplier.Apply(control, template.IniFile, attribute.Name, attribute.Expression.EvaluateRaw(resolver));
            return;
        }

        if (TemplateAttributeApplier.IsSharedResourceAttribute(attribute.Name))
        {
            TemplateAttributeApplier.Apply(control, template.IniFile, attribute.Name, attribute.Value);
            return;
        }

        control.ParseINIAttribute(template.IniFile, attribute.Name, attribute.Value);
    }
}
