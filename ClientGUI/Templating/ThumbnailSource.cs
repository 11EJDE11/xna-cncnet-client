#nullable enable
using Microsoft.Xna.Framework.Graphics;

namespace ClientGUI.Templating;

/// <summary>
/// A lazily resolved, size-aware image, such as a map preview that is decoded and
/// downscaled in the background. Field providers return instances of this type for
/// image fields whose texture may not be ready yet; controls that display them call
/// <see cref="GetTexture"/> every time they draw and show a placeholder until a
/// texture is available.
/// </summary>
public abstract class ThumbnailSource
{
    /// <summary>
    /// Returns a texture that fits within the given bounds, or null if it is not available yet.
    /// Calling this method may queue background work; the texture is owned by the source
    /// (or its cache) and must not be disposed by the caller.
    /// </summary>
    /// <param name="maxWidth">The maximum width of the texture in pixels.</param>
    /// <param name="maxHeight">The maximum height of the texture in pixels.</param>
    public abstract Texture2D? GetTexture(int maxWidth, int maxHeight);
}
