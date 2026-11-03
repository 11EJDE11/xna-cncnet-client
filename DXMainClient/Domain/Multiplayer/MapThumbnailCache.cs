#nullable enable
using System;
using System.Collections.Generic;

using ClientCore.Caching;

using ClientGUI.Templating;

using Microsoft.Xna.Framework.Graphics;

using Rampastring.Tools;
using Rampastring.XNAUI;

using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;

namespace DTAClient.Domain.Multiplayer;

/// <summary>
/// Provides downscaled map preview textures for lists that show many previews at once.
/// <para>
/// Decoding and resizing happen on a worker thread through a <see cref="CacheManagerBase{TInput, TOutput}"/>;
/// the resulting small images are turned into textures on the main thread and kept in a
/// bounded LRU texture cache that disposes textures as they are evicted. Full-size previews
/// never stay resident for list rows.
/// </para>
/// </summary>
public sealed class MapThumbnailCache : IDisposable
{
    private const int DEFAULT_TEXTURE_CAPACITY = 256;
    private const int DEFAULT_IMAGE_CAPACITY = 256;

    private readonly MapLoader mapLoader;
    private readonly int textureCapacity;
    private readonly ThumbnailImageCache imageCache;
    private readonly Dictionary<ThumbnailKey, LinkedListNode<CachedTexture>> textures = new();
    private readonly LinkedList<CachedTexture> lruList = new();
    private readonly HashSet<ThumbnailKey> unavailable = new();
    private bool isDisposed;

    public MapThumbnailCache(MapLoader mapLoader, int textureCapacity = DEFAULT_TEXTURE_CAPACITY, int imageCapacity = DEFAULT_IMAGE_CAPACITY)
    {
        this.mapLoader = mapLoader ?? throw new ArgumentNullException(nameof(mapLoader));
        this.textureCapacity = Math.Max(1, textureCapacity);
        imageCache = new ThumbnailImageCache(mapLoader, imageCapacity);
    }

    /// <summary>
    /// The number of thumbnail textures currently resident.
    /// </summary>
    public int TextureCount => textures.Count;

    /// <summary>
    /// Creates a lazily resolved thumbnail for a map, for use as an image field value.
    /// </summary>
    public ThumbnailSource? GetSource(Map? map) => map == null ? null : new MapThumbnailSource(this, map);

    /// <summary>
    /// Returns a thumbnail of the map's preview that fits within the given bounds, or null if
    /// it is not available yet (in which case it has been queued) or the map has no preview.
    /// Must be called on the main thread.
    /// </summary>
    public Texture2D? GetThumbnail(Map map, int maxWidth, int maxHeight)
    {
        if (isDisposed || map == null || maxWidth <= 0 || maxHeight <= 0)
            return null;

        var key = new ThumbnailKey(map, maxWidth, maxHeight);

        if (textures.TryGetValue(key, out LinkedListNode<CachedTexture>? node))
        {
            lruList.Remove(node);
            lruList.AddFirst(node);
            return node.Value.Texture;
        }

        if (unavailable.Contains(key))
            return null;

        if (!imageCache.Request(key, out CacheLease<Image>? lease, syncLoadOnCacheMiss: false, addToQueue: true))
            return null;

        if (lease == null)
        {
            // Computed, but the map has no preview; remember that so we do not keep asking.
            unavailable.Add(key);
            return null;
        }

        Texture2D? texture;
        using (lease)
        {
            texture = AssetLoader.TextureFromImage(lease.Value);
        }

        if (texture == null)
        {
            unavailable.Add(key);
            return null;
        }

        AddTexture(key, texture);
        return texture;
    }

    /// <summary>
    /// Queues the thumbnail of a map for background preparation without waiting for it.
    /// </summary>
    public void Prefetch(Map? map, int maxWidth, int maxHeight)
    {
        if (isDisposed || map == null || maxWidth <= 0 || maxHeight <= 0)
            return;

        var key = new ThumbnailKey(map, maxWidth, maxHeight);

        if (textures.ContainsKey(key) || unavailable.Contains(key))
            return;

        if (imageCache.Request(key, out CacheLease<Image>? lease, syncLoadOnCacheMiss: false, addToQueue: true))
            lease?.Dispose();
    }

    /// <summary>
    /// Drops every cached thumbnail, for example after the map list has been reloaded.
    /// </summary>
    public void Clear()
    {
        foreach (CachedTexture cached in lruList)
            cached.Texture.Dispose();

        lruList.Clear();
        textures.Clear();
        unavailable.Clear();
        imageCache.Clear();
    }

    private void AddTexture(ThumbnailKey key, Texture2D texture)
    {
        while (textures.Count >= textureCapacity && lruList.Last != null)
        {
            CachedTexture evicted = lruList.Last.Value;
            lruList.RemoveLast();
            textures.Remove(evicted.Key);
            evicted.Texture.Dispose();
        }

        var node = new LinkedListNode<CachedTexture>(new CachedTexture(key, texture));
        lruList.AddFirst(node);
        textures[key] = node;
    }

    public void Dispose()
    {
        if (isDisposed)
            return;

        isDisposed = true;
        imageCache.Dispose();

        foreach (CachedTexture cached in lruList)
            cached.Texture.Dispose();

        lruList.Clear();
        textures.Clear();
    }

    private readonly record struct ThumbnailKey(Map Map, int MaxWidth, int MaxHeight);

    private sealed class CachedTexture
    {
        public CachedTexture(ThumbnailKey key, Texture2D texture)
        {
            Key = key;
            Texture = texture;
        }

        public ThumbnailKey Key { get; }
        public Texture2D Texture { get; }
    }

    /// <summary>
    /// Decodes and downscales preview images on the cache worker thread.
    /// </summary>
    private sealed class ThumbnailImageCache : DisposableCacheManagerBase<ThumbnailKey, Image>
    {
        private readonly MapLoader mapLoader;

        public ThumbnailImageCache(MapLoader mapLoader, int capacity) : base(capacity)
        {
            this.mapLoader = mapLoader;
        }

        public override string Name => nameof(MapThumbnailCache);

        protected override Image? ComputeOutputForInput(ThumbnailKey key)
        {
            // Decoding the full preview synchronously here keeps the work on this worker
            // thread; the shared preview cache stays available for the information panel.
            using CacheLease<Image>? lease = mapLoader.GetCachedPreviewImageFromMap(key.Map, syncLoadOnCacheMiss: true);

            if (lease == null)
                return null;

            Image source = lease.Value;

            if (source.Width <= key.MaxWidth && source.Height <= key.MaxHeight)
                return source.Clone(context => { });

            return source.Clone(context => context.Resize(new ResizeOptions
            {
                Size = new Size(key.MaxWidth, key.MaxHeight),
                Mode = ResizeMode.Max,
                Sampler = KnownResamplers.Bicubic
            }));
        }
    }

    private sealed class MapThumbnailSource : ThumbnailSource
    {
        private readonly MapThumbnailCache cache;
        private readonly Map map;

        public MapThumbnailSource(MapThumbnailCache cache, Map map)
        {
            this.cache = cache;
            this.map = map;
        }

        public override Texture2D? GetTexture(int maxWidth, int maxHeight) => cache.GetThumbnail(map, maxWidth, maxHeight);
    }
}
