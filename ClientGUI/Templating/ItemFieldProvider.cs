#nullable enable
using System;
using System.Collections.Generic;

namespace ClientGUI.Templating;

/// <summary>
/// Resolves named fields of a data item for item template bindings.
/// A list control asks its provider for the value of every <c>{Field}</c>
/// placeholder found in its item template.
/// </summary>
public abstract class ItemFieldProvider
{
    /// <summary>
    /// Attempts to resolve a field of the given item.
    /// </summary>
    /// <param name="item">The data item.</param>
    /// <param name="fieldName">The field name as written in the template, without braces.</param>
    /// <param name="value">The resolved value. Supported types are string, bool, numbers, enums,
    /// <see cref="Microsoft.Xna.Framework.Color"/>, <see cref="Microsoft.Xna.Framework.Graphics.Texture2D"/>,
    /// lists of textures and <see cref="ThumbnailSource"/>.</param>
    /// <returns>True if the field exists for the item, otherwise false.</returns>
    public abstract bool TryGetField(object item, string fieldName, out object? value);

    /// <summary>
    /// Whether the provider can resolve a field of the given name. Lists use it to reject
    /// templates with misspelled fields when the template is loaded rather than when a row is first shown.
    /// </summary>
    /// <param name="fieldName">The field name as written in the template, without braces.</param>
    public abstract bool HasField(string fieldName);

    /// <summary>
    /// The names of the fields this provider can resolve, for documentation and error messages.
    /// </summary>
    public abstract IEnumerable<string> FieldNames { get; }
}

/// <summary>
/// A field provider that resolves fields of items of type <typeparamref name="T"/>
/// through registered getter delegates.
/// </summary>
/// <typeparam name="T">The item type.</typeparam>
public class ItemFieldProvider<T> : ItemFieldProvider
{
    private readonly Dictionary<string, Func<T, object?>> fields = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Prefix, Func<T, string, object?> Resolver)> prefixedFields = new();

    /// <summary>
    /// Registers a field.
    /// </summary>
    /// <param name="name">The field name. Field names are case-insensitive.</param>
    /// <param name="getter">Returns the field value for an item.</param>
    public ItemFieldProvider<T> Add(string name, Func<T, object?> getter)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Field name cannot be empty.", nameof(name));

        fields[name] = getter ?? throw new ArgumentNullException(nameof(getter));
        return this;
    }

    /// <summary>
    /// Registers a family of fields that share a prefix, such as <c>Option:</c>.
    /// The resolver receives the part of the field name after the prefix.
    /// </summary>
    /// <param name="prefix">The prefix, including any separator character.</param>
    /// <param name="resolver">Returns the field value for an item and the field name remainder.</param>
    public ItemFieldProvider<T> AddPrefixed(string prefix, Func<T, string, object?> resolver)
    {
        if (string.IsNullOrWhiteSpace(prefix))
            throw new ArgumentException("Prefix cannot be empty.", nameof(prefix));

        prefixedFields.Add((prefix, resolver ?? throw new ArgumentNullException(nameof(resolver))));
        return this;
    }

    public override bool TryGetField(object item, string fieldName, out object? value)
    {
        if (item is not T typedItem)
        {
            value = null;
            return false;
        }

        if (fields.TryGetValue(fieldName, out Func<T, object?>? getter))
        {
            value = getter(typedItem);
            return true;
        }

        foreach ((string prefix, Func<T, string, object?> resolver) in prefixedFields)
        {
            if (fieldName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                value = resolver(typedItem, fieldName.Substring(prefix.Length));
                return true;
            }
        }

        value = null;
        return false;
    }

    public override bool HasField(string fieldName)
    {
        if (fields.ContainsKey(fieldName))
            return true;

        foreach ((string prefix, _) in prefixedFields)
        {
            if (fieldName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public override IEnumerable<string> FieldNames
    {
        get
        {
            foreach (string name in fields.Keys)
                yield return name;

            foreach ((string prefix, _) in prefixedFields)
                yield return prefix + "*";
        }
    }
}
