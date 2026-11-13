#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

using Microsoft.Xna.Framework;

namespace ClientGUI.Templating;

/// <summary>
/// Resolves a field by name for a <see cref="BindingExpression"/>.
/// </summary>
/// <param name="fieldName">The field name without braces.</param>
/// <param name="value">The resolved value.</param>
/// <returns>True if the field exists, otherwise false.</returns>
public delegate bool BindingFieldResolver(string fieldName, out object? value);

/// <summary>
/// A parsed INI attribute value that may contain <c>{Field}</c> placeholders.
/// <para>
/// Syntax:
/// <list type="bullet">
/// <item><c>{Field}</c> substitutes the field value.</item>
/// <item><c>{Field?when true:when false}</c> substitutes one of two texts depending on the truthiness
/// of the field. Both texts may themselves contain placeholders.</item>
/// <item><c>{Repeat(text,CountField)}</c> repeats a literal text as many times as the field value.</item>
/// <item><c>{Upper(Field)}</c> and <c>{Lower(Field)}</c> change the case of a field value.</item>
/// <item><c>\{</c> and <c>\}</c> write literal braces.</item>
/// </list>
/// </para>
/// </summary>
public sealed class BindingExpression
{
    private const char ESCAPE = '\\';

    private readonly List<Node> nodes;

    private BindingExpression(List<Node> nodes, string source)
    {
        this.nodes = nodes;
        Source = source;
    }

    /// <summary>
    /// The original text of the expression.
    /// </summary>
    public string Source { get; }

    /// <summary>
    /// Whether the expression contains at least one placeholder.
    /// </summary>
    public bool HasPlaceholders
    {
        get
        {
            foreach (Node node in nodes)
            {
                if (node is not LiteralNode)
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Whether the expression consists of exactly one <c>{Field}</c> placeholder and nothing else,
    /// in which case <see cref="EvaluateRaw"/> returns the field value without converting it to text.
    /// </summary>
    public bool IsSingleField => nodes.Count == 1 && nodes[0] is FieldNode;

    /// <summary>
    /// The names of all fields the expression reads: placeholders, ternary conditions
    /// (including nested ones) and function arguments.
    /// </summary>
    public IEnumerable<string> FieldNames
    {
        get
        {
            var names = new List<string>();
            CollectFieldNames(nodes, names);
            return names;
        }
    }

    private static void CollectFieldNames(List<Node> nodes, List<string> names)
    {
        foreach (Node node in nodes)
        {
            switch (node)
            {
                case FieldNode field:
                    names.Add(field.FieldName);
                    break;
                case TernaryNode ternary:
                    names.Add(ternary.FieldName);
                    CollectFieldNames(ternary.WhenTrue, names);
                    CollectFieldNames(ternary.WhenFalse, names);
                    break;
                case RepeatNode repeat:
                    names.Add(repeat.CountFieldName);
                    break;
                case CaseNode caseNode:
                    names.Add(caseNode.FieldName);
                    break;
            }
        }
    }

    /// <summary>
    /// Parses an attribute value. Text without placeholders parses into a single literal.
    /// </summary>
    /// <param name="text">The attribute value.</param>
    /// <exception cref="INIConfigException">The text contains malformed placeholders.</exception>
    public static BindingExpression Parse(string text)
    {
        if (text == null)
            throw new ArgumentNullException(nameof(text));

        return new BindingExpression(ParseNodes(text, text), text);
    }

    /// <summary>
    /// Returns true if the text contains unescaped placeholder braces.
    /// </summary>
    public static bool ContainsPlaceholders(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == ESCAPE && i + 1 < text.Length && (text[i + 1] == '{' || text[i + 1] == '}'))
            {
                i++;
                continue;
            }

            if (text[i] == '{')
                return true;
        }

        return false;
    }

    /// <summary>
    /// Evaluates the expression into text.
    /// </summary>
    /// <param name="resolver">Resolves field values.</param>
    /// <exception cref="INIConfigException">A placeholder refers to an unknown field.</exception>
    public string Evaluate(BindingFieldResolver resolver)
    {
        if (nodes.Count == 1 && nodes[0] is LiteralNode literal)
            return literal.Text;

        var builder = new StringBuilder();
        AppendNodes(builder, nodes, resolver);
        return builder.ToString();
    }

    /// <summary>
    /// Evaluates the expression. If it reduces to a single non-text value, such as
    /// <c>{MapPreview}</c> or <c>{Locked?{LockedIcon}:}</c>, that value is returned as-is
    /// (which allows textures and other non-text values to flow into controls);
    /// otherwise the evaluated text is returned.
    /// </summary>
    /// <param name="resolver">Resolves field values.</param>
    public object? EvaluateRaw(BindingFieldResolver resolver)
    {
        if (nodes.Count == 1 && nodes[0] is LiteralNode literal)
            return literal.Text;

        var parts = new List<object?>();
        CollectParts(parts, nodes, resolver);

        if (parts.Count == 0)
            return string.Empty;

        if (parts.Count == 1 && parts[0] is not string)
            return parts[0];

        var builder = new StringBuilder();
        foreach (object? part in parts)
            builder.Append(FormatValue(part));

        return builder.ToString();
    }

    /// <summary>
    /// Splits a list-valued attribute (such as <c>Icons</c>) at the commas that are not
    /// nested inside placeholders, and parses each part.
    /// </summary>
    /// <param name="text">The attribute value.</param>
    public static List<BindingExpression> ParseList(string text)
    {
        if (text == null)
            throw new ArgumentNullException(nameof(text));

        var result = new List<BindingExpression>();
        int start = 0;

        while (true)
        {
            int comma = FindAtDepthZero(text, ',', start);
            string part = comma < 0 ? text.Substring(start) : text.Substring(start, comma - start);

            if (part.Trim().Length > 0)
                result.Add(Parse(part.Trim()));

            if (comma < 0)
                break;

            start = comma + 1;
        }

        return result;
    }

    /// <summary>
    /// Converts a field value to the text form used in INI attribute values.
    /// </summary>
    public static string FormatValue(object? value)
    {
        switch (value)
        {
            case null:
                return string.Empty;
            case string text:
                return text;
            case bool boolean:
                return boolean ? "true" : "false";
            case Color color:
                return string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3}", color.R, color.G, color.B, color.A);
            case Enum enumValue:
                return enumValue.ToString();
            case IFormattable formattable:
                return formattable.ToString(null, CultureInfo.InvariantCulture);
            default:
                return value.ToString() ?? string.Empty;
        }
    }

    /// <summary>
    /// Determines whether a field value counts as "true" for the ternary placeholder.
    /// Null, false, zero, empty text and the texts "false", "no", "0" and "none" count as false.
    /// </summary>
    public static bool IsTruthy(object? value)
    {
        switch (value)
        {
            case null:
                return false;
            case bool boolean:
                return boolean;
            case string text:
                return !string.IsNullOrWhiteSpace(text)
                    && !text.Equals("false", StringComparison.OrdinalIgnoreCase)
                    && !text.Equals("no", StringComparison.OrdinalIgnoreCase)
                    && !text.Equals("none", StringComparison.OrdinalIgnoreCase)
                    && text.Trim() != "0";
            case IConvertible convertible when value is not Enum:
                try
                {
                    return convertible.ToDouble(CultureInfo.InvariantCulture) != 0.0;
                }
                catch (InvalidCastException)
                {
                    return true;
                }
            case System.Collections.ICollection collection:
                return collection.Count > 0;
            default:
                return true;
        }
    }

    private static object? ResolveField(string fieldName, BindingFieldResolver resolver)
    {
        if (!resolver(fieldName, out object? value))
            throw new INIConfigException($"Unknown field '{fieldName}' in template binding.");

        return value;
    }

    private static void CollectParts(List<object?> parts, List<Node> nodes, BindingFieldResolver resolver)
    {
        foreach (Node node in nodes)
        {
            switch (node)
            {
                case LiteralNode literal:
                    if (literal.Text.Length > 0)
                        parts.Add(literal.Text);

                    break;
                case FieldNode field:
                    object? value = ResolveField(field.FieldName, resolver);
                    if (value != null && !(value is string text && text.Length == 0))
                        parts.Add(value);

                    break;
                case TernaryNode ternary:
                    bool condition = IsTruthy(ResolveField(ternary.FieldName, resolver));
                    CollectParts(parts, condition ? ternary.WhenTrue : ternary.WhenFalse, resolver);
                    break;
                case FunctionNode function:
                    string result = function.Evaluate(resolver);
                    if (result.Length > 0)
                        parts.Add(result);

                    break;
            }
        }
    }

    private static void AppendNodes(StringBuilder builder, List<Node> nodes, BindingFieldResolver resolver)
    {
        foreach (Node node in nodes)
        {
            switch (node)
            {
                case LiteralNode literal:
                    builder.Append(literal.Text);
                    break;
                case FieldNode field:
                    builder.Append(FormatValue(ResolveField(field.FieldName, resolver)));
                    break;
                case TernaryNode ternary:
                    bool condition = IsTruthy(ResolveField(ternary.FieldName, resolver));
                    AppendNodes(builder, condition ? ternary.WhenTrue : ternary.WhenFalse, resolver);
                    break;
                case FunctionNode function:
                    builder.Append(function.Evaluate(resolver));
                    break;
            }
        }
    }

    #region Parsing

    private static List<Node> ParseNodes(string text, string fullSource)
    {
        var result = new List<Node>();
        var literal = new StringBuilder();

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (c == ESCAPE && i + 1 < text.Length && (text[i + 1] == '{' || text[i + 1] == '}'))
            {
                literal.Append(text[i + 1]);
                i++;
                continue;
            }

            if (c == '}')
                throw new INIConfigException($"Unexpected '}}' in template binding '{fullSource}'. Write \\}} for a literal brace.");

            if (c != '{')
            {
                literal.Append(c);
                continue;
            }

            int end = FindClosingBrace(text, i);
            if (end < 0)
                throw new INIConfigException($"Unclosed '{{' in template binding '{fullSource}'.");

            if (literal.Length > 0)
            {
                result.Add(new LiteralNode(literal.ToString()));
                literal.Clear();
            }

            result.Add(ParsePlaceholder(text.Substring(i + 1, end - i - 1), fullSource));
            i = end;
        }

        if (literal.Length > 0 || result.Count == 0)
            result.Add(new LiteralNode(literal.ToString()));

        return result;
    }

    private static int FindClosingBrace(string text, int openIndex)
    {
        int depth = 0;

        for (int i = openIndex; i < text.Length; i++)
        {
            char c = text[i];

            if (c == ESCAPE && i + 1 < text.Length && (text[i + 1] == '{' || text[i + 1] == '}'))
            {
                i++;
                continue;
            }

            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                    return i;
            }
        }

        return -1;
    }

    private static Node ParsePlaceholder(string body, string fullSource)
    {
        if (string.IsNullOrWhiteSpace(body))
            throw new INIConfigException($"Empty placeholder in template binding '{fullSource}'.");

        int questionIndex = FindAtDepthZero(body, '?');
        if (questionIndex >= 0)
        {
            string fieldName = body.Substring(0, questionIndex).Trim();
            if (fieldName.Length == 0)
                throw new INIConfigException($"Missing field name before '?' in template binding '{fullSource}'.");

            string branches = body.Substring(questionIndex + 1);
            int colonIndex = FindAtDepthZero(branches, ':');
            string whenTrue = colonIndex >= 0 ? branches.Substring(0, colonIndex) : branches;
            string whenFalse = colonIndex >= 0 ? branches.Substring(colonIndex + 1) : string.Empty;

            return new TernaryNode(fieldName, ParseNodes(whenTrue, fullSource), ParseNodes(whenFalse, fullSource));
        }

        int parenIndex = body.IndexOf('(');
        if (parenIndex > 0 && body.TrimEnd().EndsWith(")", StringComparison.Ordinal))
        {
            string functionName = body.Substring(0, parenIndex).Trim();
            string argumentText = body.Substring(parenIndex + 1, body.TrimEnd().Length - parenIndex - 2);
            string[] arguments = argumentText.Split(',');

            for (int i = 0; i < arguments.Length; i++)
                arguments[i] = arguments[i].Trim();

            return FunctionNode.Create(functionName, arguments, fullSource);
        }

        return new FieldNode(body.Trim());
    }

    /// <summary>
    /// Finds the first occurrence of a character that is not nested inside braces or parentheses.
    /// </summary>
    private static int FindAtDepthZero(string text, char target, int startIndex = 0)
    {
        int braceDepth = 0;
        int parenDepth = 0;

        for (int i = startIndex; i < text.Length; i++)
        {
            char c = text[i];

            if (c == ESCAPE && i + 1 < text.Length && (text[i + 1] == '{' || text[i + 1] == '}'))
            {
                i++;
                continue;
            }

            if (c == '{')
                braceDepth++;
            else if (c == '}')
                braceDepth--;
            else if (c == '(')
                parenDepth++;
            else if (c == ')')
                parenDepth--;
            else if (c == target && braceDepth == 0 && parenDepth == 0)
                return i;
        }

        return -1;
    }

    #endregion

    #region Nodes

    private abstract class Node { }

    private sealed class LiteralNode : Node
    {
        public LiteralNode(string text)
        {
            Text = text;
        }

        public string Text { get; }
    }

    private sealed class FieldNode : Node
    {
        public FieldNode(string fieldName)
        {
            FieldName = fieldName;
        }

        public string FieldName { get; }
    }

    private sealed class TernaryNode : Node
    {
        public TernaryNode(string fieldName, List<Node> whenTrue, List<Node> whenFalse)
        {
            FieldName = fieldName;
            WhenTrue = whenTrue;
            WhenFalse = whenFalse;
        }

        public string FieldName { get; }
        public List<Node> WhenTrue { get; }
        public List<Node> WhenFalse { get; }
    }

    private abstract class FunctionNode : Node
    {
        public static FunctionNode Create(string name, string[] arguments, string fullSource)
        {
            switch (name.ToUpperInvariant())
            {
                case "REPEAT":
                    if (arguments.Length != 2)
                        throw new INIConfigException($"Repeat(text,CountField) takes two arguments in template binding '{fullSource}'.");

                    return new RepeatNode(arguments[0], arguments[1]);
                case "UPPER":
                    if (arguments.Length != 1)
                        throw new INIConfigException($"Upper(Field) takes one argument in template binding '{fullSource}'.");

                    return new CaseNode(arguments[0], upper: true);
                case "LOWER":
                    if (arguments.Length != 1)
                        throw new INIConfigException($"Lower(Field) takes one argument in template binding '{fullSource}'.");

                    return new CaseNode(arguments[0], upper: false);
                default:
                    throw new INIConfigException($"Unknown function '{name}' in template binding '{fullSource}'. Supported functions: Repeat, Upper, Lower.");
            }
        }

        public abstract string Evaluate(BindingFieldResolver resolver);
    }

    private sealed class RepeatNode : FunctionNode
    {
        private readonly string text;
        private readonly string countFieldName;

        public RepeatNode(string text, string countFieldName)
        {
            this.text = text;
            this.countFieldName = countFieldName;
        }

        public string CountFieldName => countFieldName;

        public override string Evaluate(BindingFieldResolver resolver)
        {
            object? value = ResolveField(countFieldName, resolver);
            int count = value switch
            {
                null => 0,
                bool boolean => boolean ? 1 : 0,
                IConvertible convertible when value is not string => (int)convertible.ToDouble(CultureInfo.InvariantCulture),
                string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) => parsed,
                _ => 0
            };

            if (count <= 0 || text.Length == 0)
                return string.Empty;

            var builder = new StringBuilder(text.Length * count);
            for (int i = 0; i < count; i++)
                builder.Append(text);

            return builder.ToString();
        }
    }

    private sealed class CaseNode : FunctionNode
    {
        private readonly string fieldName;
        private readonly bool upper;

        public CaseNode(string fieldName, bool upper)
        {
            this.fieldName = fieldName;
            this.upper = upper;
        }

        public string FieldName => fieldName;

        public override string Evaluate(BindingFieldResolver resolver)
        {
            string text = FormatValue(ResolveField(fieldName, resolver));
            return upper ? text.ToUpperInvariant() : text.ToLowerInvariant();
        }
    }

    #endregion
}
