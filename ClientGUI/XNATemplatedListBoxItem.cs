#nullable enable
namespace ClientGUI;

/// <summary>
/// An item of a <see cref="XNATemplatedListBox"/>.
/// </summary>
public class XNATemplatedListBoxItem
{
    public XNATemplatedListBoxItem() { }

    public XNATemplatedListBoxItem(string text, object? tag = null)
    {
        Text = text;
        Tag = tag;
    }

    /// <summary>
    /// The primary text of the item. The list uses it for keyboard navigation by first letter
    /// and for copying the item to the clipboard; templates can read it through <c>{$Text}</c>.
    /// </summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>
    /// The data object behind the item. Template placeholders are resolved against it
    /// through the list's field provider.
    /// </summary>
    public object? Tag { get; set; }

    /// <summary>
    /// Whether the item can be selected.
    /// </summary>
    public bool Selectable { get; set; } = true;
}
