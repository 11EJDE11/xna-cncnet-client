#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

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
        }

        base.ParseControlINIAttribute(iniFile, key, value);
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

        InvalidateLayout();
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
            viewport.ClientRectangle = new Rectangle(MARGIN, MARGIN + HeaderHeight, ViewportWidth, ViewportHeight);
            ScrollBar.ClientRectangle = new Rectangle(Width - ScrollBar.ScrollWidth - 1, 1 + HeaderHeight,
                ScrollBar.ScrollWidth, Math.Max(0, Height - 2 - HeaderHeight));

            RefreshScrollbar();

            if (rowsDirty)
                RebuildRows();
            else
                EnsureRowPoolSize();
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
    }

    public override void OnMouseLeave()
    {
        base.OnMouseLeave();
        HoveredIndex = -1;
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
        // Do not report a double click when the user merely changed the selection quickly.
        if (!selectedIndexChangedOnMouseDown)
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
