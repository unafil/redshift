using System.Numerics;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes; // Redshift - Use an explicit unshaded buffer copy.

namespace Content.Client.Light;

/// <summary>
/// This exists just to copy <see cref="BeforeLightTargetOverlay"/> to the light render target
/// </summary>
public sealed class AfterLightTargetOverlay : Overlay
{
    public override OverlaySpace Space => OverlaySpace.BeforeLighting;

    [Dependency] private readonly IOverlayManager _overlay = default!;
    // Redshift - Copy the light buffer directly in pixel coordinates.
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    private static readonly ProtoId<ShaderPrototype> Copy = "RedshiftLightBufferCopy";
    // End Redshift.

    public const int ContentZIndex = LightBlurOverlay.ContentZIndex + 1;

    public AfterLightTargetOverlay()
    {
        IoCManager.InjectDependencies(this);
        ZIndex = ContentZIndex;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var viewport = args.Viewport;

        if (viewport.Eye == null)
            return;

        var lightOverlay = _overlay.GetOverlay<BeforeLightTargetOverlay>();
        var lightRes = lightOverlay.GetCachedForViewport(args.Viewport);
        // Redshift - An exact center crop avoids re-projecting the light buffer as the camera moves.
        var screen = args.RenderHandle.DrawingHandleScreen;
        var size = viewport.LightRenderTarget.Size;
        var padding = (lightRes.EnlargedLightTarget.Size - size) / 2;
        screen.RenderInRenderTarget(viewport.LightRenderTarget,
            () =>
            {
                screen.SetTransform(Matrix3x2.Identity);
                screen.UseShader(_prototypes.Index(Copy).Instance());
                screen.DrawTextureRectRegion(lightRes.EnlargedLightTarget.Texture,
                    UIBox2.FromDimensions(Vector2.Zero, size), UIBox2.FromDimensions(padding, size));
            }, null);
        // End Redshift.
    }
}
