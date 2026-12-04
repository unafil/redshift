using System.Runtime.CompilerServices;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Dependency = Robust.Shared.IoC.DependencyAttribute;

namespace Content.Client._Redshift.Light;

/// <summary>
/// Caches the opaque bounds of world sprite textures while their decoded pixels are available.
/// </summary>
internal sealed class SpriteReflectionContacts : IPostInjectInit
{
    private const byte AlphaThreshold = 26;

    [Dependency] private readonly IResourceCache _resources = default!;

    private readonly ConditionalWeakTable<Texture, Contact> _contacts = new();

    public void PostInject()
    {
        _resources.OnRawTextureLoaded += OnTextureLoaded;
        _resources.OnRsiLoaded += OnRsiLoaded;
    }

    public bool TryGetBounds(Texture texture, out Box2 bounds)
    {
        if (_contacts.TryGetValue(texture, out var contact))
        {
            bounds = contact.Bounds;
            return true;
        }

        bounds = default;
        return false;
    }

    private void OnTextureLoaded(TextureLoadedEventArgs args)
    {
        if (args.Image is Image<Rgba32> image &&
            FindBounds(image, Vector2i.Zero, args.Resource.Texture.Size) is { } bounds)
            _contacts.AddOrUpdate(args.Resource.Texture, new Contact(bounds));
    }

    private void OnRsiLoaded(RsiLoadedEventArgs args)
    {
        if (args.Atlas is not Image<Rgba32> image)
            return;

        foreach (var state in args.Resource.RSI)
        {
            var offsets = args.AtlasOffsets[state.StateId];
            for (var direction = 0; direction < offsets.Length; direction++)
            {
                var frames = offsets[direction];
                Box2? directionBounds = null;
                for (var frame = 0; frame < frames.Length; frame++)
                {
                    // Folded directional timings can repeat the same frame in the atlas.
                    if (frame > 0 && frames[frame] == frames[frame - 1])
                        continue;

                    if (FindBounds(image, frames[frame], state.Size) is { } bounds)
                        directionBounds = directionBounds?.Union(bounds) ?? bounds;
                }

                // Use the same contact throughout an animation to keep the reflection steady.
                if (directionBounds is not { } contactBounds)
                    continue;

                var contact = new Contact(contactBounds);
                foreach (var texture in state.Icons[direction])
                    _contacts.AddOrUpdate(texture, contact);
            }
        }
    }

    private static Box2? FindBounds(Image<Rgba32> image, Vector2i origin, Vector2i size)
    {
        var left = size.X;
        var right = 0;
        var top = size.Y;
        var bottom = 0;
        image.ProcessPixelRows(pixels =>
        {
            for (var y = 0; y < size.Y; y++)
            {
                var row = pixels.GetRowSpan(origin.Y + y).Slice(origin.X, size.X);
                var first = 0;
                while (first < row.Length && row[first].A < AlphaThreshold)
                    first++;

                if (first == row.Length)
                    continue;

                var last = row.Length - 1;
                while (row[last].A < AlphaThreshold)
                    last--;

                left = Math.Min(left, first);
                right = Math.Max(right, last + 1);
                top = Math.Min(top, y);
                bottom = y + 1;
            }
        });

        // Texture rows run downward. The world draw quad's Y axis runs upward.
        return bottom == 0 ? null : new Box2(
            left / (float) size.X, 1f - bottom / (float) size.Y,
            right / (float) size.X, 1f - top / (float) size.Y);
    }

    private sealed record Contact(Box2 Bounds);
}
