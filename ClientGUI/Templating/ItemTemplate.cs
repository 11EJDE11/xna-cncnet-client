#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

using ClientCore.I18N;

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

    private readonly ControlDefinition root;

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
        bindings.Add(new ControlBinding(rootPanel, root));
        CreateChildren(windowManager, rootPanel, root, bindings);

        return new TemplateInstance(this, rootPanel, bindings);
    }

    private static void CreateChildren(WindowManager windowManager, XNAControl parent, ControlDefinition definition, List<ControlBinding> bindings)
    {
        foreach (ControlDefinition childDefinition in definition.Children)
        {
            XNAControl child = ClientGUICreator.GetXnaControl(childDefinition.TypeName!);
            child.Name = childDefinition.Name;
            parent.AddChildWithoutInitialize(child);
            bindings.Add(new ControlBinding(child, childDefinition));
            CreateChildren(windowManager, child, childDefinition, bindings);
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

        path.RemoveAt(path.Count - 1);
        return definition;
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
    }
}

/// <summary>
/// The controls created from an <see cref="ItemTemplate"/> for one row.
/// </summary>
public sealed class TemplateInstance
{
    private readonly ItemTemplate template;
    private readonly List<ItemTemplate.ControlBinding> bindings;

    internal TemplateInstance(ItemTemplate template, XNAPanel root, List<ItemTemplate.ControlBinding> bindings)
    {
        this.template = template;
        Root = root;
        this.bindings = bindings;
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
    /// Applies every template attribute, substituting field values from the resolver.
    /// </summary>
    /// <param name="resolver">Resolves placeholder fields for the bound item.</param>
    public void Bind(BindingFieldResolver resolver)
    {
        if (resolver == null)
            throw new ArgumentNullException(nameof(resolver));

        Parser parser = Parser.Instance ?? new Parser(Root.WindowManager);

        foreach (ItemTemplate.ControlBinding binding in bindings)
        {
            foreach (ItemTemplate.AttributeDefinition attribute in binding.Definition.Attributes)
            {
                try
                {
                    ApplyAttribute(parser, binding.Control, attribute, resolver);
                }
                catch (Exception ex) when (ex is not INIConfigException)
                {
                    throw new INIConfigException($"Failed to apply attribute '{attribute.Name}={attribute.Value}' of control " +
                        $"'{binding.Control.Name}' in item template [{template.SectionName}]: {ex.Message}", ex);
                }
                catch (INIConfigException ex)
                {
                    throw new INIConfigException($"{ex.Message} (attribute '{attribute.Name}' of control '{binding.Control.Name}' " +
                        $"in item template [{template.SectionName}])", ex);
                }
            }
        }
    }

    private void ApplyAttribute(Parser parser, XNAControl control, ItemTemplate.AttributeDefinition attribute, BindingFieldResolver resolver)
    {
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
