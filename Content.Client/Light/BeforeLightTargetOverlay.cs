using System.Numerics; // Redshift - Scale roof coverage to match the light buffer.
using Content.Client.Graphics;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Graphics; // Redshift - Filter the floating-point light buffer.

namespace Content.Client.Light;

/// <summary>
/// Handles an enlarged lighting target so content can use large blur radii.
/// </summary>
public sealed class BeforeLightTargetOverlay : Overlay
{
    public override OverlaySpace Space => OverlaySpace.BeforeLighting;

    [Dependency] private readonly IClyde _clyde = default!;

    private readonly OverlayResourceCache<CachedResources> _resources = new();

    public Box2Rotated EnlargedBounds;

    private const int PaddingPixels = EyeManager.PixelsPerMeter; // Redshift - Padding on each side of the light buffer.

    public const int ContentZIndex = -10;

    public BeforeLightTargetOverlay()
    {
        IoCManager.InjectDependencies(this);
        ZIndex = ContentZIndex;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        // Code is weird but I don't think engine should be enlarging the lighting render target arbitrarily either, maybe via cvar?
        // The problem is the blur has no knowledge of pixels outside the viewport so with a large enough blur radius you get sampling issues.
        // Redshift - Query exactly the area the padded render target can draw, including at fractional zoom.
        var lightSize = args.Viewport.LightRenderTarget.Size;
        var size = lightSize + 2 * PaddingPixels;
        var bounds = args.WorldBounds;
        var expanded = Box2.CenteredAround(bounds.Box.Center, bounds.Box.Size * ((Vector2) size / (Vector2) lightSize));
        EnlargedBounds = new Box2Rotated(expanded, bounds.Rotation, bounds.Origin);
        // End Redshift.

        var res = _resources.GetForViewport(args.Viewport, static _ => new CachedResources());

        // This just exists to copy the lightrendertarget and write back to it.
        if (res.EnlargedLightTarget?.Size != size)
        {
            // Redshift - Keep faint gradients through the blur instead of quantizing after each pass.
            res.EnlargedLightTarget?.Dispose();
            res.EnlargedLightTarget = _clyde.CreateRenderTarget(size,
                new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba16F),
                new TextureSampleParameters { Filter = true }, name: "enlarged-light-copy");
            // End Redshift.
        }

        args.WorldHandle.RenderInRenderTarget(res.EnlargedLightTarget,
            () =>
            {
            }, _clyde.GetClearColor(args.MapUid));
    }

    internal CachedResources GetCachedForViewport(IClydeViewport viewport)
    {
        return _resources.GetForViewport(viewport,
            static _ => throw new InvalidOperationException(
                "Expected BeforeLightTargetOverlay to have created its resources"));
    }

    protected override void DisposeBehavior()
    {
        _resources.Dispose();

        base.DisposeBehavior();
    }

    internal sealed class CachedResources : IDisposable
    {
        public IRenderTexture EnlargedLightTarget = default!;

        public void Dispose()
        {
            EnlargedLightTarget?.Dispose();
        }
    }
}
