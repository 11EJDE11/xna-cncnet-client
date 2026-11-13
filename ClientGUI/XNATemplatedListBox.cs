#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using ClientGUI.Templating;

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

using Rampastring.Tools;
using Rampastring.XNAUI;
using Rampastring.XNAUI.Input;
using Rampastring.XNAUI.XNAControls;

namespace ClientGUI;

/// <summary>
/// How a <see cref="XNATemplatedListBox"/> arranges its items.
/// </summary>
public enum ListLayoutMode
{
    /// <summary>One item per row, each row as wide as the list.</summary>
    List,

    /// <summary>Fixed-size cells filling each row from left to right.</summary>
    Grid
}

/// <summary>
/// Describes a click on a template control that has a <c>Command</c> attribute.
/// </summary>
public class TemplatedListItemCommandEventArgs : EventArgs
{
    public TemplatedListItemCommandEventArgs(string command, int index, XNATemplatedListBoxItem item)
    {
        Command = command;
        Index = index;
        Item = item;
    }

    /// <summary>
    /// The value of the clicked control's <c>Command</c> attribute.
    /// </summary>
    public string Command { get; }

    /// <summary>
    /// The index of the item whose row was clicked.
    /// </summary>
    public int Index { get; }

    /// <summary>
    /// The item whose row was clicked.
    /// </summary>
    public XNATemplatedListBoxItem Item { get; }
}

/// <summary>
/// A list box whose rows are built from an INI item template instead of being drawn in code.
/// <para>
/// Each visible row is an instance of <see cref="ItemTemplate"/>, bound to the item's data through
/// the list's <see cref="FieldProvider"/>. Rows are pooled and re-bound as the list scrolls, so the
/// number of controls stays proportional to the visible area rather than to the item count.
/// Besides the provider's fields, templates can use the built-in fields <c>{$Index}</c>, <c>{$Number}</c>,
/// <c>{$Text}</c>, <c>{$Selected}</c>, <c>{$Hovered}</c> and the theme colors <c>{$TextColor}</c>,
/// <c>{$AltColor}</c>, <c>{$DisabledColor}</c>, <c>{$SubtleTextColor}</c> and <c>{$FocusColor}</c>.
/// </para>
/// </summary>
public class XNATemplatedListBox : XNAPanel
{
    private const int MARGIN = 2;
    private const string BUILT_IN_FIELD_PREFIX = "$";

    public XNATemplatedListBox(WindowManager windowManager) : base(windowManager)
    {
        DrawMode = ControlDrawMode.UNIQUE_RENDER_TARGET;

        defaultItemHeight = UISettings.ActiveSettings.ListBoxDefaultItemHeight
            .GetValueOrDefault((int)Renderer.GetTextDimensions("Test String @", FontIndex).Y - 1);

        ScrollBar = new XNAScrollBar(WindowManager);
        ScrollBar.Name = "XNATemplatedListBoxScrollBar";
        ScrollBar.ScrollStep = defaultItemHeight;

        viewport = new RowViewport(WindowManager, this);

        ClientRectangleUpdated += (sender, args) => InvalidateLayout();
    }

    #region Events

    public event EventHandler? HoveredIndexChanged;
    public event EventHandler? SelectedIndexChanged;
    public event EventHandler? TopIndexChanged;

    /// <summary>
    /// Raised after a different view has been applied.
    /// </summary>
    public event EventHandler? ViewChanged;

    /// <summary>
    /// Raised when the user clicks a template control that has a <c>Command</c> attribute, such as
    /// a Join button drawn on a game card. Double clicks on such controls are not reported.
    /// </summary>
    public event EventHandler<TemplatedListItemCommandEventArgs>? ItemCommand;

    #endregion

    #region Fields

    private readonly int defaultItemHeight;
    private readonly RowViewport viewport;
    private readonly List<Row> rows = new();
    private readonly List<XNATemplatedListBoxItem> items = new();

    private TemplateInstance? header;
    private ItemTemplate? itemTemplate;
    private ItemTemplate? headerTemplate;
    private ItemTemplate? defaultItemTemplate;
    private ItemTemplate? defaultHeaderTemplate;
    private bool headerTemplateCleared;
    private ItemFieldProvider? fieldProvider;

    private ListLayoutMode layout = ListLayoutMode.List;
    private int itemHeight;
    private int itemWidth;
    private Point itemSpacing = Point.Zero;
    private int gridColumns;
    private Color? focusColor;
    private Color? hoverColor;
    private bool enableScrollbar = true;

    private int viewTop;
    private int selectedIndex = -1;
    private int hoveredIndex = -1;

    private bool layoutDirty = true;
    private bool rowsDirty = true;
    private bool itemsDirty = true;
    private bool headerDirty = true;
    private bool scrollDirty = true;
    private bool scrollBarWasDrawn;

    // Keyboard scrolling state, mirroring XNAListBox.
    private TimeSpan scrollKeyTime = TimeSpan.Zero;
    private TimeSpan timeSinceLastScroll = TimeSpan.Zero;
    private bool isScrollingQuickly;
    private bool selectedIndexChangedOnMouseDown;

    // Layout results.
    private int columns = 1;
    private int cellWidth;
    private int rowStride;

    // Views.
    private readonly List<TemplatedListView> views = new();
    private TemplatedListView? currentView;
    private string? requestedViewName;
    private LayoutState? baseLayoutState;
    private bool scrollToSelectionPending;

    // The template controls under the cursor, innermost last, and the tool tip shown for them.
    private List<TemplatePart> hoveredParts = new();
    private XNAControl? hoveredPart;
    private ToolTip? partToolTip;
    private HoverImagePopup? hoverImagePopup;
    private Point hoverImageSize = new(320, 200);

    #endregion

    #region Public members

    protected XNAScrollBar ScrollBar { get; }

    /// <summary>
    /// The items of the list. Call <see cref="RefreshItems"/> after modifying the list directly;
    /// the Add/Insert/Remove/Clear methods do that for you.
    /// </summary>
    public List<XNATemplatedListBoxItem> Items => items;

    public int ItemCount => items.Count;

    /// <summary>
    /// Resolves <c>{Field}</c> placeholders of the item template against item data.
    /// </summary>
    public ItemFieldProvider? FieldProvider
    {
        get => fieldProvider;
        set
        {
            fieldProvider = value;
            itemsDirty = true;
            headerDirty = true;
            ValidateAllTemplates();
        }
    }

    /// <summary>
    /// The template that each row is built from, as set by code or the INI <c>ItemTemplate</c> key.
    /// While it is null, <see cref="DefaultItemTemplate"/> is used.
    /// </summary>
    public ItemTemplate? ItemTemplate
    {
        get => itemTemplate;
        set
        {
            ValidateTemplate(value, isHeader: false);
            itemTemplate = value;
            rowsDirty = true;
            InvalidateLayout();
        }
    }

    /// <summary>
    /// The template used while no <see cref="ItemTemplate"/> has been set. Lists with a
    /// built-in look set this so that a theme's <c>ItemTemplate</c> key wins regardless
    /// of whether it is read before or after the list is initialized.
    /// </summary>
    public ItemTemplate? DefaultItemTemplate
    {
        get => defaultItemTemplate;
        set
        {
            ValidateTemplate(value, isHeader: false);
            defaultItemTemplate = value;

            if (itemTemplate == null)
            {
                rowsDirty = true;
                InvalidateLayout();
            }
        }
    }

    /// <summary>
    /// The template rows are currently built from.
    /// </summary>
    public ItemTemplate? EffectiveItemTemplate => itemTemplate ?? defaultItemTemplate;

    /// <summary>
    /// An optional template drawn once above the rows, for column headers.
    /// Header templates can use the list's built-in fields but no item fields.
    /// While it is null and the INI has not cleared it, <see cref="DefaultHeaderTemplate"/> is used.
    /// </summary>
    public ItemTemplate? HeaderTemplate
    {
        get => headerTemplate;
        set
        {
            ValidateTemplate(value, isHeader: true);
            headerTemplate = value;
            headerTemplateCleared = false;
            headerDirty = true;
            InvalidateLayout();
        }
    }

    /// <summary>
    /// The header template used while no <see cref="HeaderTemplate"/> has been set.
    /// An empty <c>HeaderTemplate=</c> key in the INI disables it.
    /// </summary>
    public ItemTemplate? DefaultHeaderTemplate
    {
        get => defaultHeaderTemplate;
        set
        {
            ValidateTemplate(value, isHeader: true);
            defaultHeaderTemplate = value;

            if (headerTemplate == null)
            {
                headerDirty = true;
                InvalidateLayout();
            }
        }
    }

    /// <summary>
    /// The header template currently in use, if any.
    /// </summary>
    public ItemTemplate? EffectiveHeaderTemplate => headerTemplate ?? (headerTemplateCleared ? null : defaultHeaderTemplate);

    public ListLayoutMode Layout
    {
        get => layout;
        set
        {
            layout = value;
            InvalidateLayout();
        }
    }

    /// <summary>
    /// The height of an item in pixels. Zero uses the template's Height, or the default
    /// list box line height when the template does not specify one.
    /// </summary>
    public int ItemHeight
    {
        get => itemHeight;
        set
        {
            itemHeight = Math.Max(0, value);
            InvalidateLayout();
        }
    }

    /// <summary>
    /// The width of a grid cell in pixels. Zero uses the template's Width, or divides the
    /// list width evenly between <see cref="GridColumns"/> columns. Ignored in list layout.
    /// </summary>
    public int ItemWidth
    {
        get => itemWidth;
        set
        {
            itemWidth = Math.Max(0, value);
            InvalidateLayout();
        }
    }

    /// <summary>
    /// The horizontal and vertical gap between items.
    /// </summary>
    public Point ItemSpacing
    {
        get => itemSpacing;
        set
        {
            itemSpacing = new Point(Math.Max(0, value.X), Math.Max(0, value.Y));
            InvalidateLayout();
        }
    }

    /// <summary>
    /// The number of columns in grid layout. Zero fits as many <see cref="ItemWidth"/>-wide
    /// cells as the list width allows.
    /// </summary>
    public int GridColumns
    {
        get => gridColumns;
        set
        {
            gridColumns = Math.Max(0, value);
            InvalidateLayout();
        }
    }

    /// <summary>
    /// The highlight color of the selected item.
    /// </summary>
    public Color FocusColor
    {
        get => focusColor ?? UISettings.ActiveSettings.FocusColor;
        set => focusColor = value;
    }

    /// <summary>
    /// The highlight color of the hovered item, or null for no hover highlight.
    /// </summary>
    public Color? HoverColor
    {
        get => hoverColor;
        set => hoverColor = value;
    }

    /// <summary>
    /// The largest size of the images that template controls with a <c>HoverImage</c> show
    /// enlarged beside the control.
    /// </summary>
    public Point HoverImageSize
    {
        get => hoverImageSize;
        set
        {
            hoverImageSize = new Point(Math.Max(1, value.X), Math.Max(1, value.Y));

            if (hoverImagePopup != null)
                hoverImagePopup.MaxImageSize = hoverImageSize;
        }
    }

    /// <summary>
    /// Whether the selection highlight extends under the scroll bar area.
    /// </summary>
    public bool DrawSelectionUnderScrollbar { get; set; }

    /// <summary>
    /// Whether the user can move the selection with the keyboard.
    /// </summary>
    public bool AllowKeyboardInput { get; set; } = true;

    /// <summary>
    /// Whether right-clicking clears the selection.
    /// </summary>
    public bool AllowRightClickUnselect { get; set; } = true;

    /// <summary>
    /// The font used for the default item height. Row text fonts are set by the template.
    /// </summary>
    public int FontIndex { get; set; }

    public bool EnableScrollbar
    {
        get => enableScrollbar;
        set
        {
            enableScrollbar = value;
            ScrollBar.Visible = value;
            ScrollBar.Enabled = value;
            InvalidateLayout();
        }
    }

    /// <summary>
    /// The vertical scroll position in pixels.
    /// </summary>
    public int ViewTop
    {
        get => viewTop;
        set
        {
            int clamped = Math.Max(0, Math.Min(value, MaxViewTop));

            if (clamped == viewTop)
                return;

            viewTop = clamped;
            ScrollBar.RefreshButtonY(viewTop);
            scrollDirty = true;
            TopIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// The index of the first item whose row is at least partially visible.
    /// </summary>
    public int TopIndex
    {
        get
        {
            EnsureLayoutMetrics();
            return rowStride <= 0 ? 0 : (viewTop / rowStride) * columns;
        }
        set
        {
            EnsureLayoutMetrics();
            int row = Math.Max(0, value) / Math.Max(1, columns);
            ViewTop = row * rowStride;
        }
    }

    /// <summary>
    /// The index of the last item whose row is entirely visible.
    /// </summary>
    public int LastIndex
    {
        get
        {
            EnsureLayoutMetrics();

            if (items.Count == 0 || rowStride <= 0)
                return -1;

            int firstRow = viewTop / rowStride;
            int lastFullRow = (viewTop + ViewportHeight - EffectiveItemHeight) / rowStride;
            lastFullRow = Math.Max(lastFullRow, firstRow);

            return Math.Min(items.Count - 1, lastFullRow * columns + columns - 1);
        }
    }

    public int SelectedIndex
    {
        get => selectedIndex;
        set
        {
            int oldIndex = selectedIndex;
            selectedIndex = value;

            if (value != oldIndex)
            {
                RebindRow(oldIndex);
                RebindRow(value);
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public XNATemplatedListBoxItem? SelectedItem
        => selectedIndex >= 0 && selectedIndex < items.Count ? items[selectedIndex] : null;

    public int HoveredIndex
    {
        get => hoveredIndex;
        set
        {
            int oldIndex = hoveredIndex;
            hoveredIndex = value;

            if (value != oldIndex)
            {
                RebindRow(oldIndex);
                RebindRow(value);
                HoveredIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public XNATemplatedListBoxItem? HoveredItem
        => hoveredIndex >= 0 && hoveredIndex < items.Count ? items[hoveredIndex] : null;

    /// <summary>
    /// The height of an item after the template and defaults have been taken into account.
    /// </summary>
    public int EffectiveItemHeight
    {
        get
        {
            if (itemHeight > 0)
                return itemHeight;

            ItemTemplate? template = EffectiveItemTemplate;

            if (template != null && template.TryGetStaticSize(out _, out int templateHeight) && templateHeight > 0)
                return templateHeight;

            return GetDefaultItemHeight();
        }
    }

    /// <summary>
    /// The item height used when neither <see cref="ItemHeight"/> nor the template defines one.
    /// Derived lists can grow it to fit their icons.
    /// </summary>
    protected virtual int GetDefaultItemHeight() => defaultItemHeight;

    /// <summary>
    /// The number of columns the current layout produces.
    /// </summary>
    public int ColumnCount
    {
        get
        {
            EnsureLayoutMetrics();
            return columns;
        }
    }

    public bool IsValidIndexSelected() => selectedIndex > -1 && selectedIndex < items.Count;

    #endregion

    #region Item management

    public void AddItem(XNATemplatedListBoxItem item)
    {
        if (item == null)
            throw new ArgumentNullException(nameof(item));

        items.Add(item);
        RefreshItems();
    }

    public XNATemplatedListBoxItem AddItem(string text, object? tag = null)
    {
        var item = new XNATemplatedListBoxItem(text, tag);
        AddItem(item);
        return item;
    }

    public void InsertItem(int index, XNATemplatedListBoxItem item)
    {
        if (item == null)
            throw new ArgumentNullException(nameof(item));

        items.Insert(index, item);

        if (selectedIndex >= index)
            selectedIndex++;

        RefreshItems();
    }

    public void RemoveItem(int index)
    {
        items.RemoveAt(index);

        if (selectedIndex == index)
            SelectedIndex = -1;
        else if (selectedIndex > index)
            selectedIndex--;

        if (hoveredIndex >= items.Count)
            HoveredIndex = -1;

        RefreshItems();
    }

    public bool RemoveItem(XNATemplatedListBoxItem item)
    {
        int index = items.IndexOf(item);
        if (index < 0)
            return false;

        RemoveItem(index);
        return true;
    }

    public bool RemoveItem(Predicate<XNATemplatedListBoxItem> condition)
    {
        int index = items.FindIndex(condition);
        if (index < 0)
            return false;

        RemoveItem(index);
        return true;
    }

    public void Clear()
    {
        items.Clear();
        SelectedIndex = -1;
        HoveredIndex = -1;
        RefreshItems();
    }

    /// <summary>
    /// Re-binds every visible row. Call after changing item data in place or after
    /// modifying <see cref="Items"/> directly.
    /// </summary>
    public void RefreshItems()
    {
        itemsDirty = true;
        InvalidateLayout();
    }

    /// <summary>
    /// Re-binds the row that shows the given item, if it is visible.
    /// </summary>
    public void RefreshItem(int index)
    {
        RebindRow(index);
    }

    #endregion

    #region Scrolling

    private int ViewportHeight => Math.Max(0, Height - MARGIN * 2 - HeaderHeight);

    private int ViewportWidth => Math.Max(0, Width - MARGIN * 2);

    private int HeaderHeight => header?.Root.Height ?? 0;

    private int ContentHeight
    {
        get
        {
            EnsureLayoutMetrics();

            if (items.Count == 0 || columns <= 0)
                return 0;

            int rowCount = (items.Count + columns - 1) / columns;
            return rowCount * rowStride - itemSpacing.Y;
        }
    }

    private int MaxViewTop => Math.Max(0, ContentHeight - ViewportHeight);

    public bool IsScrolledToBottom() => viewTop >= MaxViewTop;

    public void ScrollToBottom() => ViewTop = MaxViewTop;

    /// <summary>
    /// Scrolls so that the selected item is entirely visible, if it is not already.
    /// </summary>
    public void ScrollToSelectedElement() => ScrollIntoView(selectedIndex);

    /// <summary>
    /// Returns the top of an item's row in the coordinates that <see cref="ViewTop"/> scrolls
    /// through, so that callers can keep an item in place while the items around it change.
    /// </summary>
    /// <param name="index">The item index.</param>
    public int GetItemTop(int index)
    {
        EnsureLayoutMetrics();
        return Math.Max(0, index) / Math.Max(1, columns) * rowStride;
    }

    /// <summary>
    /// Scrolls so that the given item is entirely visible, if it is not already.
    /// </summary>
    public void ScrollIntoView(int index)
    {
        if (index < 0 || index >= items.Count)
            return;

        EnsureLayoutMetrics();

        int row = index / Math.Max(1, columns);
        int itemTop = row * rowStride;
        int itemBottom = itemTop + EffectiveItemHeight;

        if (itemTop < viewTop)
            ViewTop = itemTop;
        else if (itemBottom > viewTop + ViewportHeight)
            ViewTop = itemBottom - ViewportHeight;
    }

    private void RefreshScrollbar()
    {
        ScrollBar.Length = ContentHeight;
        ScrollBar.DisplayedPixelCount = ViewportHeight;
        ScrollBar.ScrollStep = Math.Max(1, rowStride);
        ScrollBar.Refresh();

        if (viewTop > MaxViewTop)
            ViewTop = MaxViewTop;
        else
            ScrollBar.RefreshButtonY(viewTop);
    }

    private void ScrollBar_Scrolled(object? sender, EventArgs e)
    {
        ViewTop = ScrollBar.ViewTop;
    }

    #endregion

    #region INI

    protected override void ParseControlINIAttribute(IniFile iniFile, string key, string value)
    {
        switch (key)
        {
            case nameof(ItemTemplate):
                ItemTemplate = ItemTemplate.FromIni(iniFile, value);
                return;
            case nameof(HeaderTemplate):
                if (string.IsNullOrWhiteSpace(value) || value.Equals("None", StringComparison.OrdinalIgnoreCase))
                {
                    HeaderTemplate = null;
                    headerTemplateCleared = true;
                }
                else
                {
                    HeaderTemplate = ItemTemplate.FromIni(iniFile, value);
                }

                return;
            case nameof(Layout):
                if (Enum.TryParse(value, true, out ListLayoutMode parsedLayout))
                    Layout = parsedLayout;
                else
                    throw new INIConfigException($"Invalid Layout value '{value}' for {Name}. Valid values: List, Grid.");

                return;
            case nameof(ItemHeight):
            case "LineHeight":
                ItemHeight = Conversions.IntFromString(value, ItemHeight);
                return;
            case nameof(ItemWidth):
                ItemWidth = Conversions.IntFromString(value, ItemWidth);
                return;
            case "ItemSize":
                string[] size = value.Split(',');
                if (size.Length != 2)
                    throw new INIConfigException($"ItemSize of {Name} expects two integers: width,height");

                ItemWidth = Conversions.IntFromString(size[0], ItemWidth);
                ItemHeight = Conversions.IntFromString(size[1], ItemHeight);
                return;
            case nameof(ItemSpacing):
                string[] spacing = value.Split(',');
                if (spacing.Length == 1)
                    ItemSpacing = new Point(Conversions.IntFromString(spacing[0], 0), Conversions.IntFromString(spacing[0], 0));
                else if (spacing.Length == 2)
                    ItemSpacing = new Point(Conversions.IntFromString(spacing[0], 0), Conversions.IntFromString(spacing[1], 0));
                else
                    throw new INIConfigException($"ItemSpacing of {Name} expects one or two integers.");

                return;
            case nameof(GridColumns):
                GridColumns = Conversions.IntFromString(value, GridColumns);
                return;
            case nameof(FocusColor):
                FocusColor = AssetLoader.GetColorFromString(value);
                return;
            case nameof(HoverColor):
                HoverColor = string.IsNullOrWhiteSpace(value) ? null : AssetLoader.GetColorFromString(value);
                return;
            case nameof(DrawSelectionUnderScrollbar):
                DrawSelectionUnderScrollbar = Conversions.BooleanFromString(value, true);
                return;
            case nameof(EnableScrollbar):
                EnableScrollbar = Conversions.BooleanFromString(value, true);
                return;
            case nameof(AllowKeyboardInput):
                AllowKeyboardInput = Conversions.BooleanFromString(value, AllowKeyboardInput);
                return;
            case nameof(AllowRightClickUnselect):
                AllowRightClickUnselect = Conversions.BooleanFromString(value, AllowRightClickUnselect);
                return;
            case nameof(FontIndex):
                FontIndex = Conversions.IntFromString(value, FontIndex);
                return;
            case nameof(Views):
                ParseViews(iniFile, value);
                return;
            case nameof(HoverImageSize):
                string[] hoverImageParts = value.Split(',');
                if (hoverImageParts.Length != 2)
                    throw new INIConfigException($"HoverImageSize of {Name} expects two integers: width,height");

                HoverImageSize = new Point(Conversions.IntFromString(hoverImageParts[0], hoverImageSize.X),
                    Conversions.IntFromString(hoverImageParts[1], hoverImageSize.Y));
                return;
        }

        base.ParseControlINIAttribute(iniFile, key, value);
    }

    #endregion

    #region Views

    /// <summary>
    /// The views the list can switch between, in the order of the INI <c>Views</c> key.
    /// </summary>
    public IReadOnlyList<TemplatedListView> Views => views;

    /// <summary>
    /// The view currently applied, or null when the list has no views.
    /// </summary>
    public TemplatedListView? CurrentView
    {
        get
        {
            EnsureViewApplied();
            return currentView;
        }
    }

    /// <summary>
    /// The view <see cref="CycleView"/> switches to, or null when the list has fewer than two views.
    /// </summary>
    public TemplatedListView? NextView
    {
        get
        {
            EnsureViewApplied();

            if (views.Count < 2)
                return null;

            int index = currentView == null ? -1 : views.IndexOf(currentView);
            return views[(index + 1) % views.Count];
        }
    }

    /// <summary>
    /// Switches to the view with the given name. If the views have not been read yet, the
    /// name is remembered and applied once they are.
    /// </summary>
    /// <param name="name">The view's section name.</param>
    /// <returns>True if the view exists and is now applied.</returns>
    public bool SetView(string name)
    {
        requestedViewName = name;

        TemplatedListView? view = views.Find(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));

        if (view == null)
            return false;

        ApplyView(view);
        return true;
    }

    /// <summary>
    /// Switches to the next view, wrapping around.
    /// </summary>
    public void CycleView()
    {
        TemplatedListView? next = NextView;

        if (next != null)
            SetView(next.Name);
    }

    private void ParseViews(IniFile iniFile, string value)
    {
        // Re-reading the views (for example on a theme reload) starts again from the list's own attributes.
        if (baseLayoutState != null)
            RestoreLayoutState(baseLayoutState);

        baseLayoutState = null;

        if (currentView != null)
            requestedViewName ??= currentView.Name;

        currentView = null;
        views.Clear();

        foreach (string part in value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string viewName = part.Trim();

            if (viewName.Length > 0)
                views.Add(TemplatedListView.FromIni(iniFile, viewName, Name));
        }

        foreach (TemplatedListView view in views)
        {
            ValidateTemplate(view.ItemTemplate, isHeader: false);
            ValidateTemplate(view.HeaderTemplate, isHeader: true);
        }
    }

    /// <summary>
    /// Applies the requested view, or the first one, once the views are known.
    /// </summary>
    private void EnsureViewApplied()
    {
        if (currentView != null || views.Count == 0)
            return;

        TemplatedListView? view = requestedViewName == null ? null
            : views.Find(v => string.Equals(v.Name, requestedViewName, StringComparison.OrdinalIgnoreCase));

        ApplyView(view ?? views[0]);
    }

    private void ApplyView(TemplatedListView view)
    {
        if (ReferenceEquals(view, currentView))
            return;

        // The state before the first view is the list's own INI attributes and code defaults.
        // Each view starts from it, so a key one view sets does not leak into the next.
        baseLayoutState ??= CaptureLayoutState();
        RestoreLayoutState(baseLayoutState);

        foreach (KeyValuePair<string, string> attribute in view.Attributes)
        {
            switch (attribute.Key)
            {
                // Parsed and validated when the view was read.
                case nameof(ItemTemplate):
                    ItemTemplate = view.ItemTemplate;
                    break;
                case nameof(HeaderTemplate):
                    HeaderTemplate = view.HeaderTemplate;
                    headerTemplateCleared = view.HeaderTemplate == null;
                    break;
                default:
                    ParseControlINIAttribute(view.IniFile, attribute.Key, attribute.Value);
                    break;
            }
        }

        currentView = view;
        rowsDirty = true;
        headerDirty = true;
        itemsDirty = true;
        scrollToSelectionPending = true;
        InvalidateLayout();

        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private LayoutState CaptureLayoutState() => new()
    {
        Layout = layout,
        ItemTemplate = itemTemplate,
        HeaderTemplate = headerTemplate,
        HeaderTemplateCleared = headerTemplateCleared,
        ItemHeight = itemHeight,
        ItemWidth = itemWidth,
        ItemSpacing = itemSpacing,
        GridColumns = gridColumns,
        FocusColor = focusColor,
        HoverColor = hoverColor,
        DrawSelectionUnderScrollbar = DrawSelectionUnderScrollbar
    };

    private void RestoreLayoutState(LayoutState state)
    {
        Layout = state.Layout;
        ItemTemplate = state.ItemTemplate;
        HeaderTemplate = state.HeaderTemplate;
        headerTemplateCleared = state.HeaderTemplateCleared;
        ItemHeight = state.ItemHeight;
        ItemWidth = state.ItemWidth;
        ItemSpacing = state.ItemSpacing;
        GridColumns = state.GridColumns;
        focusColor = state.FocusColor;
        hoverColor = state.HoverColor;
        DrawSelectionUnderScrollbar = state.DrawSelectionUnderScrollbar;
    }

    #region Template validation

    /// <summary>
    /// Checks every template the list can show: the current and default ones and those of all views.
    /// </summary>
    private void ValidateAllTemplates()
    {
        ValidateTemplate(itemTemplate, isHeader: false);
        ValidateTemplate(defaultItemTemplate, isHeader: false);
        ValidateTemplate(headerTemplate, isHeader: true);
        ValidateTemplate(defaultHeaderTemplate, isHeader: true);

        foreach (TemplatedListView view in views)
        {
            ValidateTemplate(view.ItemTemplate, isHeader: false);
            ValidateTemplate(view.HeaderTemplate, isHeader: true);
        }
    }

    /// <summary>
    /// Rejects a template that reads fields the list cannot resolve, so that a misspelled field
    /// fails when the INI is loaded instead of when a row first shows it. Item templates are
    /// checked once a <see cref="FieldProvider"/> is set.
    /// </summary>
    private void ValidateTemplate(ItemTemplate? template, bool isHeader)
    {
        if (template == null || (!isHeader && fieldProvider == null))
            return;

        List<string> unknown = template.FindUnknownFields(name => IsKnownField(name, isHeader));

        if (unknown.Count == 0)
            return;

        string fields = string.Join(", ", unknown.Select(name => "{" + name + "}"));
        string hint = isHeader
            ? "Header templates can only use the list's built-in fields, which start with $."
            : "Fields of this list: " + string.Join(", ", fieldProvider!.FieldNames.OrderBy(name => name, StringComparer.OrdinalIgnoreCase)) + ".";

        throw new INIConfigException($"{(isHeader ? "Header" : "Item")} template [{template.SectionName}] of {Name} uses unknown " +
            $"field(s) {fields}. {hint}");
    }

    private bool IsKnownField(string fieldName, bool isHeader)
    {
        if (fieldName.StartsWith(BUILT_IN_FIELD_PREFIX, StringComparison.Ordinal))
            return ResolveBuiltInField(null, -1, fieldName, out _);

        return !isHeader && fieldProvider != null && fieldProvider.HasField(fieldName);
    }

    #endregion

    private sealed class LayoutState
    {
        public ListLayoutMode Layout { get; init; }
        public ItemTemplate? ItemTemplate { get; init; }
        public ItemTemplate? HeaderTemplate { get; init; }
        public bool HeaderTemplateCleared { get; init; }
        public int ItemHeight { get; init; }
        public int ItemWidth { get; init; }
        public Point ItemSpacing { get; init; }
        public int GridColumns { get; init; }
        public Color? FocusColor { get; init; }
        public Color? HoverColor { get; init; }
        public bool DrawSelectionUnderScrollbar { get; init; }
    }

    #endregion

    #region Lifecycle

    public override void Initialize()
    {
        base.Initialize();

#if WINFORMS
        Keyboard.OnKeyPressed += Keyboard_OnKeyPressed;
#endif

#if !XNA
        Game.Window.TextInput += Window_TextInput;
#else
        KeyboardEventInput.CharEntered += KeyboardEventInput_CharEntered;
#endif

        viewport.Name = Name + "_Viewport";
        viewport.DrawBorders = false;
        viewport.InputEnabled = false;
        viewport.ClientRectangle = new Rectangle(MARGIN, MARGIN, ViewportWidth, ViewportHeight);
        AddChild(viewport);

        ScrollBar.ClientRectangle = new Rectangle(Width - ScrollBar.ScrollWidth - 1, 1, ScrollBar.ScrollWidth, Height - 2);
        ScrollBar.Scrolled += ScrollBar_Scrolled;
        AddChild(ScrollBar);
        ScrollBar.Refresh();

        EnsurePartToolTip();
        InvalidateLayout();
    }

    /// <summary>
    /// Creates the tool tip that shows the <c>ToolTip</c> of the template control under the cursor.
    /// It needs the list to be inside a window, which is not always the case during initialization.
    /// </summary>
    private void EnsurePartToolTip()
    {
        if (Parent == null)
            return;

        partToolTip ??= new ToolTip(WindowManager, this);
        hoverImagePopup ??= new HoverImagePopup(WindowManager, this) { MaxImageSize = hoverImageSize };
    }

    public override void Kill()
    {
#if WINFORMS
        Keyboard.OnKeyPressed -= Keyboard_OnKeyPressed;
#endif

#if !XNA
        Game.Window.TextInput -= Window_TextInput;
#else
        KeyboardEventInput.CharEntered -= KeyboardEventInput_CharEntered;
#endif

        base.Kill();
    }

    #endregion

    #region Layout

    private void InvalidateLayout()
    {
        layoutDirty = true;
    }

    /// <summary>
    /// Recomputes column count, cell width and row stride if the layout is dirty.
    /// Does not touch rows.
    /// </summary>
    private void EnsureLayoutMetrics()
    {
        if (!layoutDirty)
            return;

        int availableWidth = ViewportWidth - (enableScrollbar && ScrollBarTakesSpace ? ScrollBar.ScrollWidth : 0);
        availableWidth = Math.Max(0, availableWidth);

        int effectiveItemHeight = EffectiveItemHeight;
        rowStride = effectiveItemHeight + itemSpacing.Y;

        if (layout == ListLayoutMode.List)
        {
            columns = 1;
            cellWidth = availableWidth;
        }
        else
        {
            int templateWidth = 0;
            if (itemWidth <= 0 && EffectiveItemTemplate != null)
                EffectiveItemTemplate.TryGetStaticSize(out templateWidth, out _);

            int requestedWidth = itemWidth > 0 ? itemWidth : templateWidth;

            if (gridColumns > 0)
            {
                columns = gridColumns;
                cellWidth = requestedWidth > 0
                    ? requestedWidth
                    : Math.Max(1, (availableWidth - (columns - 1) * itemSpacing.X) / columns);
            }
            else
            {
                if (requestedWidth <= 0)
                    requestedWidth = effectiveItemHeight;

                cellWidth = requestedWidth;
                columns = Math.Max(1, (availableWidth + itemSpacing.X) / (cellWidth + itemSpacing.X));
            }
        }

        layoutDirty = false;
    }

    /// <summary>
    /// Whether the scroll bar currently reserves space on the right. Mirrors the hand-drawn
    /// list boxes, which let rows widen while the bar is not needed.
    /// </summary>
    private bool ScrollBarTakesSpace => ScrollBar.IsDrawn();

    /// <summary>
    /// Brings header, row pool, row assignments and bindings up to date.
    /// </summary>
    private void EnsureLayout()
    {
        if (!Initialized)
            return;

        EnsureViewApplied();

        bool scrollBarDrawn = enableScrollbar && ScrollBar.IsDrawn();
        if (scrollBarDrawn != scrollBarWasDrawn)
        {
            scrollBarWasDrawn = scrollBarDrawn;
            layoutDirty = true;
        }

        if (headerDirty)
            RebuildHeader();

        if (!layoutDirty && !rowsDirty && !itemsDirty && !scrollDirty)
            return;

        bool metricsChanged = layoutDirty;
        EnsureLayoutMetrics();

        if (metricsChanged || rowsDirty || itemsDirty)
        {
            if (header != null)
            {
                // In list layout the header spans the same width as the rows, so columns anchored
                // to the right edge line up with the rows whether or not the scroll bar is shown.
                int headerWidth = layout == ListLayoutMode.List ? cellWidth : ViewportWidth;

                if (header.Root.Width != headerWidth)
                {
                    header.Root.Width = headerWidth;
                    header.Bind(ResolveBuiltInFieldOnly);
                }
            }

            viewport.ClientRectangle = new Rectangle(MARGIN, MARGIN + HeaderHeight, ViewportWidth, ViewportHeight);
            ScrollBar.ClientRectangle = new Rectangle(Width - ScrollBar.ScrollWidth - 1, 1 + HeaderHeight,
                ScrollBar.ScrollWidth, Math.Max(0, Height - 2 - HeaderHeight));

            RefreshScrollbar();

            if (rowsDirty)
                RebuildRows();
            else
                EnsureRowPoolSize();
        }

        if (scrollToSelectionPending)
        {
            // After a view change the selected item may sit at a different scroll position.
            scrollToSelectionPending = false;
            ScrollToSelectedElement();
        }

        AssignRows(forceRebind: itemsDirty || metricsChanged || rowsDirty);

        rowsDirty = false;
        itemsDirty = false;
        layoutDirty = false;
        scrollDirty = false;
    }

    private int VisibleRowCapacity
    {
        get
        {
            if (rowStride <= 0)
                return 0;

            return (ViewportHeight + rowStride - 1) / rowStride + 1;
        }
    }

    private void RebuildHeader()
    {
        headerDirty = false;

        if (header != null)
        {
            header.Root.Kill();
            RemoveChild(header.Root);
            header = null;
        }

        ItemTemplate? template = EffectiveHeaderTemplate;

        if (template == null)
        {
            InvalidateLayout();
            return;
        }

        header = template.Instantiate(WindowManager);
        header.Root.ClientRectangle = new Rectangle(MARGIN, MARGIN, ViewportWidth, header.Root.Height);
        header.Root.DrawOrder = int.MaxValue;
        AddChild(header.Root);
        header.Bind(ResolveBuiltInFieldOnly);
        InvalidateLayout();
    }

    private void RebuildRows()
    {
        foreach (Row row in rows)
        {
            row.Instance.Root.Kill();
            viewport.RemoveChild(row.Instance.Root);
        }

        rows.Clear();
        EnsureRowPoolSize();
    }

    private void EnsureRowPoolSize()
    {
        ItemTemplate? template = EffectiveItemTemplate;

        if (template == null)
            return;

        int required = VisibleRowCapacity * Math.Max(1, columns);

        while (rows.Count < required)
        {
            TemplateInstance instance = template.Instantiate(WindowManager);
            instance.Root.InputEnabled = false;
            instance.Root.Visible = false;
            viewport.AddChild(instance.Root);
            rows.Add(new Row(instance));
        }

        while (rows.Count > required)
        {
            Row row = rows[rows.Count - 1];
            row.Instance.Root.Kill();
            viewport.RemoveChild(row.Instance.Root);
            rows.RemoveAt(rows.Count - 1);
        }
    }

    private void AssignRows(bool forceRebind)
    {
        if (rows.Count == 0)
            return;

        int firstRow = rowStride > 0 ? viewTop / rowStride : 0;
        int firstIndex = firstRow * columns;

        for (int i = 0; i < rows.Count; i++)
        {
            Row row = rows[i];
            int index = firstIndex + i;

            if (index >= items.Count)
            {
                row.ItemIndex = -1;
                row.Item = null;
                row.Instance.Root.Visible = false;
                continue;
            }

            XNATemplatedListBoxItem item = items[index];
            Rectangle cell = GetCellRectangle(index);

            bool rebind = forceRebind || row.ItemIndex != index || !ReferenceEquals(row.Item, item)
                || row.Instance.Root.Width != cell.Width || row.Instance.Root.Height != cell.Height;

            row.ItemIndex = index;
            row.Item = item;
            row.Instance.Root.ClientRectangle = cell;
            row.Instance.Root.Visible = true;

            if (rebind)
                BindRow(row);
        }
    }

    /// <summary>
    /// Returns the rectangle of an item's cell relative to the viewport.
    /// </summary>
    private Rectangle GetCellRectangle(int index)
    {
        int row = index / Math.Max(1, columns);
        int column = index % Math.Max(1, columns);

        return new Rectangle(
            column * (cellWidth + itemSpacing.X),
            row * rowStride - viewTop,
            cellWidth,
            EffectiveItemHeight);
    }

    private void BindRow(Row row)
    {
        if (row.Item == null)
            return;

        XNATemplatedListBoxItem item = row.Item;
        int index = row.ItemIndex;

        row.Instance.Bind((string fieldName, out object? value) => ResolveField(item, index, fieldName, out value));
    }

    private void RebindRow(int index)
    {
        if (index < 0)
            return;

        if (index >= items.Count)
            return;

        foreach (Row row in rows)
        {
            if (row.ItemIndex == index && row.Instance.Root.Visible && ReferenceEquals(row.Item, items[index]))
            {
                BindRow(row);
                return;
            }
        }
    }

    #endregion

    #region Field resolution

    private bool ResolveField(XNATemplatedListBoxItem item, int index, string fieldName, out object? value)
    {
        if (fieldName.StartsWith(BUILT_IN_FIELD_PREFIX, StringComparison.Ordinal))
            return ResolveBuiltInField(item, index, fieldName, out value);

        if (item.Tag != null && fieldProvider != null && fieldProvider.TryGetField(item.Tag, fieldName, out value))
            return true;

        value = null;
        return false;
    }

    private bool ResolveBuiltInFieldOnly(string fieldName, out object? value)
        => ResolveBuiltInField(null, -1, fieldName, out value);

    /// <summary>
    /// Resolves the list's own fields: item position and state, and theme colors.
    /// Derived classes can add fields by overriding this and falling back to the base method.
    /// </summary>
    protected virtual bool ResolveBuiltInField(XNATemplatedListBoxItem? item, int index, string fieldName, out object? value)
    {
        if (fieldName.StartsWith(ItemTemplate.HOVERED_PART_FIELD_PREFIX, StringComparison.OrdinalIgnoreCase))
        {
            // {$Hovered:name}: whether the cursor is over the control called name (or one of its children) in this row.
            string partName = fieldName.Substring(ItemTemplate.HOVERED_PART_FIELD_PREFIX.Length);
            value = index >= 0 && index == hoveredIndex
                && hoveredParts.Exists(part => string.Equals(part.Control.Name, partName, StringComparison.OrdinalIgnoreCase));
            return true;
        }

        switch (fieldName.ToUpperInvariant())
        {
            case "$INDEX":
                value = index;
                return true;
            case "$NUMBER":
                value = index + 1;
                return true;
            case "$TEXT":
                value = item?.Text ?? string.Empty;
                return true;
            case "$SELECTED":
                value = index >= 0 && index == selectedIndex;
                return true;
            case "$HOVERED":
                value = index >= 0 && index == hoveredIndex;
                return true;
            case "$SELECTABLE":
                value = item?.Selectable ?? false;
                return true;
            case "$TEXTCOLOR":
                value = UISettings.ActiveSettings.TextColor;
                return true;
            case "$ALTCOLOR":
                value = UISettings.ActiveSettings.AltColor;
                return true;
            case "$DISABLEDCOLOR":
                value = UISettings.ActiveSettings.DisabledItemColor;
                return true;
            case "$SUBTLETEXTCOLOR":
                value = UISettings.ActiveSettings.SubtleTextColor;
                return true;
            case "$FOCUSCOLOR":
                value = FocusColor;
                return true;
            case "$PANELBORDERCOLOR":
                value = UISettings.ActiveSettings.PanelBorderColor;
                return true;
            case "$ITEMCOUNT":
                value = items.Count;
                return true;
            case "$FONTINDEX":
                value = FontIndex;
                return true;
        }

        value = null;
        return false;
    }

    #endregion

    #region Input

    public override void OnMouseOnControl()
    {
        base.OnMouseOnControl();
        HoveredIndex = GetItemIndexAt(GetCursorPoint());
        UpdateHoveredPart();
    }

    public override void OnMouseLeave()
    {
        base.OnMouseLeave();
        HoveredIndex = -1;
        UpdateHoveredPart();
    }

    public override void OnLeftClick(InputEventArgs inputEventArgs)
    {
        string? command = GetCommandAtCursor(out int index);

        if (command != null)
            ItemCommand?.Invoke(this, new TemplatedListItemCommandEventArgs(command, index, items[index]));

        base.OnLeftClick(inputEventArgs);
    }

    /// <summary>
    /// Returns the <c>Command</c> of the template control under the cursor, if any.
    /// </summary>
    private string? GetCommandAtCursor(out int index)
    {
        index = GetItemIndexAt(GetCursorPoint());
        Row? row = FindVisibleRow(index);

        if (row == null)
            return null;

        return row.Instance.GetCommand(row.Instance.GetPartsAt(GetPointInRow(row, GetCursorPoint())));
    }

    private Row? FindVisibleRow(int index)
    {
        if (index < 0 || index >= items.Count)
            return null;

        foreach (Row row in rows)
        {
            if (row.ItemIndex == index && row.Instance.Root.Visible && ReferenceEquals(row.Item, items[index]))
                return row;
        }

        return null;
    }

    private Point GetPointInRow(Row row, Point listPoint)
        => new(listPoint.X - MARGIN - row.Instance.Root.X, listPoint.Y - MARGIN - HeaderHeight - row.Instance.Root.Y);

    /// <summary>
    /// Finds the template controls under the cursor, re-binds the hovered row when its
    /// <c>{$Hovered:control}</c> fields change, and shows the tool tip of the control under the cursor.
    /// </summary>
    private void UpdateHoveredPart()
    {
        List<TemplatePart> parts;
        string? toolTip = null;
        object? hoverImage = null;
        Rectangle hoverImageAnchor = Rectangle.Empty;
        Row? row = null;

        if (!IsActive && hoveredIndex < 0)
        {
            parts = new List<TemplatePart>();
        }
        else if (header != null && GetCursorPoint().Y < MARGIN + HeaderHeight)
        {
            // The header has no item, so only tool tips apply to it.
            Point cursor = GetCursorPoint();
            parts = header.GetPartsAt(new Point(cursor.X - header.Root.X, cursor.Y - header.Root.Y));
            toolTip = header.GetToolTip(parts);
            parts = new List<TemplatePart>();
        }
        else
        {
            row = FindVisibleRow(hoveredIndex);
            parts = row == null ? new List<TemplatePart>() : row.Instance.GetPartsAt(GetPointInRow(row, GetCursorPoint()));
            toolTip = row?.Instance.GetToolTip(parts);
            if (row != null)
            {
                hoverImage = row.Instance.GetHoverImage(parts, out TemplatePart source);

                // The control's area in cursor coordinates, worked out from where the cursor is inside it.
                if (hoverImage != null)
                {
                    Point cursor = WindowManager.Cursor.Location;
                    hoverImageAnchor = new Rectangle(cursor.X - source.Point.X, cursor.Y - source.Point.Y,
                        source.Control.Width, source.Control.Height);
                }
            }
        }

        XNAControl? innermost = parts.Count > 0 ? parts[parts.Count - 1].Control : null;
        bool partChanged = !ReferenceEquals(innermost, hoveredPart);
        hoveredParts = parts;
        hoveredPart = innermost;

        if (partChanged && row != null && row.Instance.Template.UsesHoveredPartFields)
            BindRow(row);

        // An enlarged image takes the place of the tool tip and shows the tool tip text as its caption.
        if (hoverImage != null)
        {
            EnsurePartToolTip();
            hoverImagePopup?.Show(hoverImage, toolTip, hoverImageAnchor);
            toolTip = null;
        }
        else
        {
            hoverImagePopup?.Hide();
        }

        ShowPartToolTip(toolTip);
    }

    private void ShowPartToolTip(string? text)
    {
        EnsurePartToolTip();

        if (partToolTip == null)
            return;

        text ??= string.Empty;

        if (string.Equals(partToolTip.Text ?? string.Empty, text, StringComparison.Ordinal))
            return;

        partToolTip.Text = text;
        partToolTip.RestartDelay();
    }

    public override void OnMouseLeftDown(InputEventArgs inputEventArgs)
    {
        inputEventArgs.Handled = true;
        int index = GetItemIndexAt(GetCursorPoint());

        if (index == -1)
            return;

        selectedIndexChangedOnMouseDown = false;

        if (items[index].Selectable && index != selectedIndex)
        {
            selectedIndexChangedOnMouseDown = true;
            SelectedIndex = index;
        }

        base.OnMouseLeftDown(inputEventArgs);
    }

    public override void OnDoubleLeftClick(InputEventArgs inputEventArgs)
    {
        // Do not report a double click when the user merely changed the selection quickly,
        // or when the clicks hit a command control, whose command the first click already ran.
        if (!selectedIndexChangedOnMouseDown && GetCommandAtCursor(out _) == null)
            base.OnDoubleLeftClick(inputEventArgs);
    }

    public override void OnRightClick(InputEventArgs inputEventArgs)
    {
        if (AllowRightClickUnselect)
        {
            inputEventArgs.Handled = true;
            SelectedIndex = -1;
        }

        base.OnRightClick(inputEventArgs);
    }

    public override void OnMouseScrolled(InputEventArgs inputEventArgs)
    {
        inputEventArgs.Handled = true;
        EnsureLayoutMetrics();
        ViewTop -= Cursor.ScrollWheelValue * Math.Max(1, rowStride);
        base.OnMouseScrolled(inputEventArgs);
    }

    /// <summary>
    /// Returns the index of the item under the given point (relative to the list), or -1.
    /// </summary>
    public int GetItemIndexAt(Point point)
    {
        EnsureLayoutMetrics();

        if (rowStride <= 0 || columns <= 0)
            return -1;

        int x = point.X - MARGIN;
        int y = point.Y - MARGIN - HeaderHeight;

        if (x < 0 || y < 0 || y >= ViewportHeight)
            return -1;

        if (enableScrollbar && point.X >= Width - ScrollBar.ScrollWidth - 1)
            return -1;

        int contentY = y + viewTop;
        int row = contentY / rowStride;

        if (contentY - row * rowStride >= EffectiveItemHeight)
            return -1;

        int columnStride = cellWidth + itemSpacing.X;
        int column = columnStride > 0 ? x / columnStride : 0;

        if (column >= columns || (columnStride > 0 && x - column * columnStride >= cellWidth))
            return -1;

        int index = row * columns + column;
        return index < items.Count ? index : -1;
    }

#if WINFORMS
    private void Keyboard_OnKeyPressed(object sender, KeyPressEventArgs e)
    {
        if (!IsActive || !Enabled || SelectedItem == null)
            return;

        if (e.PressedKey == Keys.C && Keyboard.IsCtrlHeldDown())
            Clipboard.SetText(SelectedItem.Text);
    }
#endif

#if XNA
    private void KeyboardEventInput_CharEntered(object sender, KeyboardEventArgs e)
    {
        HandleCharInput(e.Character);
    }
#else
    private void Window_TextInput(object? sender, TextInputEventArgs e)
    {
        HandleCharInput(e.Character);
    }
#endif

    /// <summary>
    /// Selects the next item whose text starts with the typed character.
    /// </summary>
    private void HandleCharInput(char character)
    {
        if (WindowManager.SelectedControl != this || !Enabled || (Parent != null && !Parent.Enabled)
            || !WindowManager.HasFocus || !AllowKeyboardInput)
        {
            return;
        }

        string charString = character.ToString();

        for (int i = selectedIndex + 1; i < items.Count; i++)
        {
            XNATemplatedListBoxItem item = items[i];

            if (!item.Selectable)
                return;

            if (item.Text.StartsWith(charString, true, CultureInfo.CurrentCulture))
            {
                SelectedIndex = i;
                ScrollIntoView(i);
                break;
            }
        }
    }

    public override void Update(GameTime gameTime)
    {
        if (IsActive && AllowKeyboardInput)
        {
            if (Keyboard.IsKeyHeldDown(Keys.Up))
                HandleScrollKeyDown(gameTime, () => MoveSelection(-columns));
            else if (Keyboard.IsKeyHeldDown(Keys.Down))
                HandleScrollKeyDown(gameTime, () => MoveSelection(columns));
            else if (layout == ListLayoutMode.Grid && Keyboard.IsKeyHeldDown(Keys.Left))
                HandleScrollKeyDown(gameTime, () => MoveSelection(-1));
            else if (layout == ListLayoutMode.Grid && Keyboard.IsKeyHeldDown(Keys.Right))
                HandleScrollKeyDown(gameTime, () => MoveSelection(1));
            else
                ResetKeyboardScrolling();
        }

        EnsureLayout();

        base.Update(gameTime);
    }

    private void ResetKeyboardScrolling()
    {
        isScrollingQuickly = false;
        timeSinceLastScroll = TimeSpan.Zero;
        scrollKeyTime = TimeSpan.Zero;
    }

    private void HandleScrollKeyDown(GameTime gameTime, Action action)
    {
        if (scrollKeyTime.Equals(TimeSpan.Zero))
            action();

        WindowManager.SelectedControl = this;

        scrollKeyTime += gameTime.ElapsedGameTime;

        if (isScrollingQuickly)
        {
            timeSinceLastScroll += gameTime.ElapsedGameTime;

            if (timeSinceLastScroll > TimeSpan.FromSeconds(XNAUIConstants.KEYBOARD_SCROLL_REPEAT_TIME))
            {
                timeSinceLastScroll = TimeSpan.Zero;
                action();
            }
        }

        if (scrollKeyTime > TimeSpan.FromSeconds(XNAUIConstants.KEYBOARD_FAST_SCROLL_TRIGGER_TIME) && !isScrollingQuickly)
        {
            isScrollingQuickly = true;
            timeSinceLastScroll = TimeSpan.Zero;
        }
    }

    /// <summary>
    /// Moves the selection by the given number of items, skipping unselectable ones.
    /// </summary>
    private void MoveSelection(int delta)
    {
        if (items.Count == 0 || delta == 0)
            return;

        if (selectedIndex >= items.Count)
        {
            SelectedIndex = items.Count - 1;
            return;
        }

        int step = Math.Sign(delta);
        int target = selectedIndex < 0 ? (step > 0 ? 0 : items.Count - 1) : selectedIndex + delta;

        while (target >= 0 && target < items.Count && !items[target].Selectable)
            target += step;

        if (target < 0 || target >= items.Count)
            return;

        SelectedIndex = target;
        ScrollIntoView(target);
    }

    #endregion

    #region Drawing

    public override void Draw(GameTime gameTime)
    {
        EnsureLayout();

        DrawPanel();
        DrawChildren(gameTime);

        if (DrawBorders)
            DrawPanelBorders();
    }

    /// <summary>
    /// Draws the selection and hover highlights into the viewport, beneath the rows.
    /// </summary>
    private void DrawHighlights(RowViewport target)
    {
        if (hoverColor.HasValue && hoveredIndex >= 0 && hoveredIndex != selectedIndex)
            DrawHighlight(target, hoveredIndex, hoverColor.Value);

        if (selectedIndex >= 0)
            DrawHighlight(target, selectedIndex, FocusColor);
    }

    private void DrawHighlight(RowViewport target, int index, Color color)
    {
        if (index >= items.Count)
            return;

        Rectangle cell = GetCellRectangle(index);

        if (cell.Bottom <= 0 || cell.Y >= ViewportHeight)
            return;

        if (layout == ListLayoutMode.List && DrawSelectionUnderScrollbar)
            cell.Width = ViewportWidth;

        target.FillRectangle(cell, color);
    }

    #endregion

    private sealed class Row
    {
        public Row(TemplateInstance instance)
        {
            Instance = instance;
        }

        public TemplateInstance Instance { get; }

        public int ItemIndex { get; set; } = -1;

        public XNATemplatedListBoxItem? Item { get; set; }
    }

    /// <summary>
    /// The clipped area that hosts the rows. Having its own render target cuts rows off at the
    /// edges of the visible area and under the header.
    /// </summary>
    private sealed class RowViewport : XNAPanel
    {
        private readonly XNATemplatedListBox owner;

        public RowViewport(WindowManager windowManager, XNATemplatedListBox owner) : base(windowManager)
        {
            this.owner = owner;
            DrawMode = ControlDrawMode.UNIQUE_RENDER_TARGET;
            DrawBorders = false;
        }

        public override void Draw(GameTime gameTime)
        {
            owner.DrawHighlights(this);
            DrawChildren(gameTime);
        }
    }
}
