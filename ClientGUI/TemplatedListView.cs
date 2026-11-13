#nullable enable
using System;
using System.Collections.Generic;

using ClientCore.Extensions;

using ClientGUI.Templating;

using Rampastring.Tools;

namespace ClientGUI;

/// <summary>
/// A named look of an <see cref="XNATemplatedListBox"/>: a set of layout attributes
/// (<c>Layout</c>, <c>ItemTemplate</c>, <c>HeaderTemplate</c>, <c>ItemSize</c>, ...) read from
/// an INI section and applied on top of the list's own attributes when the view is selected.
/// </summary>
public sealed class TemplatedListView
{
    /// <summary>
    /// The list attributes a view may set. Every other key except the descriptive ones is rejected,
    /// because switching back to a view that does not set it would not undo it.
    /// </summary>
    private static readonly HashSet<string> layoutAttributes = new(StringComparer.Ordinal)
    {
        "Layout", "ItemTemplate", "HeaderTemplate", "ItemHeight", "LineHeight", "ItemWidth", "ItemSize",
        "ItemSpacing", "GridColumns", "FocusColor", "HoverColor", "DrawSelectionUnderScrollbar"
    };

    private TemplatedListView(IniFile iniFile, string name)
    {
        IniFile = iniFile;
        Name = name;
        UIName = name;
    }

    /// <summary>
    /// The name of the view's INI section.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// The translated display name of the view.
    /// </summary>
    public string UIName { get; private set; }

    /// <summary>
    /// The texture of a button that represents the view, or null.
    /// </summary>
    public string? Icon { get; private set; }

    /// <summary>
    /// The hovered texture of a button that represents the view, or null.
    /// </summary>
    public string? HoverIcon { get; private set; }

    /// <summary>
    /// The INI file the view (and its templates) were read from.
    /// </summary>
    public IniFile IniFile { get; }

    /// <summary>
    /// The view's item template, or null if the view keeps the list's own.
    /// </summary>
    public ItemTemplate? ItemTemplate { get; private set; }

    /// <summary>
    /// The view's header template, or null if the view keeps the list's own or removes it.
    /// </summary>
    public ItemTemplate? HeaderTemplate { get; private set; }

    /// <summary>
    /// The list attributes of the view, in INI order.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> Attributes => attributes;

    private readonly List<KeyValuePair<string, string>> attributes = new();

    /// <summary>
    /// Reads a view from an INI section.
    /// </summary>
    /// <param name="iniFile">The INI file.</param>
    /// <param name="sectionName">The view's section.</param>
    /// <param name="listName">The name of the list, for translation keys and error messages.</param>
    public static TemplatedListView FromIni(IniFile iniFile, string sectionName, string listName)
    {
        IniSection? section = iniFile.GetSection(sectionName);

        if (section == null)
            throw new INIConfigException($"View section [{sectionName}] of {listName} was not found.");

        var view = new TemplatedListView(iniFile, sectionName);

        foreach (KeyValuePair<string, string> kvp in section.Keys)
        {
            switch (kvp.Key)
            {
                case nameof(UIName):
                    view.UIName = kvp.Value.L10N($"INI:Controls:{listName}:{sectionName}:UIName");
                    continue;
                case nameof(Icon):
                    view.Icon = kvp.Value;
                    continue;
                case nameof(HoverIcon):
                    view.HoverIcon = kvp.Value;
                    continue;
            }

            if (!layoutAttributes.Contains(kvp.Key))
            {
                throw new INIConfigException($"Attribute '{kvp.Key}' of view [{sectionName}] ({listName}) is not supported. " +
                    $"Views can set {string.Join(", ", layoutAttributes)}, {nameof(UIName)}, {nameof(Icon)} and {nameof(HoverIcon)}.");
            }

            switch (kvp.Key)
            {
                // Read now so that mistakes surface when the INI is loaded rather than when the view is first picked.
                case "ItemTemplate":
                    view.ItemTemplate = ItemTemplate.FromIni(iniFile, kvp.Value);
                    break;
                case "HeaderTemplate":
                    view.HeaderTemplate = string.IsNullOrWhiteSpace(kvp.Value) || kvp.Value.Equals("None", StringComparison.OrdinalIgnoreCase)
                        ? null
                        : ItemTemplate.FromIni(iniFile, kvp.Value);
                    break;
            }

            view.attributes.Add(kvp);
        }

        return view;
    }
}
