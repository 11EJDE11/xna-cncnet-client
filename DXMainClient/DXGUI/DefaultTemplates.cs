#nullable enable
using System;
using System.IO;
using System.Reflection;

using ClientGUI.Templating;

namespace DTAClient.DXGUI;

/// <summary>
/// Loads the item templates embedded in the client, which reproduce the classic look of
/// the lists when a theme does not provide its own templates.
/// </summary>
public static class DefaultTemplates
{
    private const string RESOURCE_PREFIX = "DTAClient.Templates.";

    /// <summary>
    /// Reads a template from an embedded template file.
    /// </summary>
    /// <param name="fileName">The file name under the Templates folder, such as <c>GameListDefault.ini</c>.</param>
    /// <param name="sectionName">The template section to read.</param>
    public static ItemTemplate Load(string fileName, string sectionName)
    {
        return ItemTemplate.FromIniText(ReadText(fileName), sectionName);
    }

    /// <summary>
    /// Reads the text of an embedded template file.
    /// </summary>
    public static string ReadText(string fileName)
    {
        Assembly assembly = typeof(DefaultTemplates).Assembly;
        string resourceName = RESOURCE_PREFIX + fileName;

        using Stream? stream = assembly.GetManifestResourceStream(resourceName);

        if (stream == null)
            throw new InvalidOperationException($"Embedded template '{resourceName}' was not found.");

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
