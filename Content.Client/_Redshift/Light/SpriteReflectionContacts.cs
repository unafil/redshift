using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.Client._Redshift.Light;

/// <summary>
/// Caches the opaque bounds of world sprite textures while their decoded pixels are available.
/// </summary>
internal sealed class SpriteReflectionContacts : IPostInjectInit
{
    private const byte AlphaThreshold = 26;

    [Dependency] private readonly IResourceCache _resources = default!;

    private readonly Dictionary<Texture, Box2> _contacts = new();
    private readonly Dictionary<Texture, ContactStrip[]> _strips = new();

    public void PostInject()
    {
        _resources.OnRawTextureLoaded += OnTextureLoaded;
        _resources.OnRsiLoaded += OnRsiLoaded;
    }

    public bool TryGetBounds(Texture texture, out Box2 bounds) => _contacts.TryGetValue(texture, out bounds);

    public bool TryGetStrips(Texture texture, out ContactStrip[]? strips) => _strips.TryGetValue(texture, out strips);

    private void OnTextureLoaded(TextureLoadedEventArgs args)
    {
        if (args.Image is Image<Rgba32> image &&
            FindBounds(image.GetPixelSpan(), image.Width, Vector2i.Zero, args.Resource.Texture.Size) is { } bounds)
            _contacts[args.Resource.Texture] = bounds;
    }

    private void OnRsiLoaded(RsiLoadedEventArgs args)
    {
        if (args.Atlas is not Image<Rgba32> image)
            return;

        var pixels = image.GetPixelSpan();
        var railing = args.Path.Filename == "railing.rsi";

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

                    if (FindBounds(pixels, image.Width, frames[frame], state.Size) is { } bounds)
                        directionBounds = directionBounds?.Union(bounds) ?? bounds;
                }

                // Use the same contact throughout an animation to keep the reflection steady.
                if (directionBounds is not { } contactBounds)
                    continue;

                foreach (var texture in state.Icons[direction])
                    _contacts[texture] = contactBounds;

                // A corner railing can meet the floor at different depths across one sprite.
                if (railing && state.StateId.Name != null && !state.StateId.Name.StartsWith("side", StringComparison.Ordinal))
                {
                    for (var frame = 0; frame < frames.Length; frame++)
                        _strips[state.Icons[direction][frame]] = FindStrips(pixels, image.Width, frames[frame], state.Size);
                }
            }
        }
    }

    private static Box2? FindBounds(ReadOnlySpan<Rgba32> pixels, int stride, Vector2i origin, Vector2i size)
    {
        var left = size.X;
        var right = 0;
        var top = size.Y;
        var bottom = 0;
        for (var y = 0; y < size.Y; y++)
        {
            var row = pixels.Slice((origin.Y + y) * stride + origin.X, size.X);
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

        // Texture rows run downward. The world draw quad's Y axis runs upward.
        return bottom == 0 ? null : new Box2(
            left / (float) size.X, 1f - bottom / (float) size.Y,
            right / (float) size.X, 1f - top / (float) size.Y);
    }

    private static ContactStrip[] FindStrips(ReadOnlySpan<Rgba32> pixels, int stride, Vector2i origin, Vector2i size)
    {
        var strips = new List<ContactStrip>();
        var runStart = 0;
        var runBottom = 0;
        for (var x = 0; x <= size.X; x++)
        {
            var bottom = x == size.X ? 0 : size.Y;
            while (bottom > 0 && pixels[(origin.Y + bottom - 1) * stride + origin.X + x].A < AlphaThreshold)
                bottom--;

            if (bottom == runBottom)
                continue;

            if (runBottom > 0)
                strips.Add(new ContactStrip(runStart, x, runBottom));

            runStart = x;
            runBottom = bottom;
        }

        return strips.ToArray();
    }

    public readonly record struct ContactStrip(int Left, int Right, int Bottom);
}
