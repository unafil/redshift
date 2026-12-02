using System.Numerics;
using Content.Client.Graphics;
using Content.Client.Light;
using Content.Shared._Redshift.CCVars;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Profiling;
using Robust.Shared.Prototypes;

namespace Content.Client._Redshift.Light;

/// <summary>
/// Draws one shared contact shadow beneath the viewport's world sprites.
/// </summary>
internal sealed class SpriteAmbientOcclusionOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> MaskShader = "RedshiftSpriteAOMask";
    private static readonly ProtoId<ShaderPrototype> MaskFillShader = "RedshiftSpriteAOMaskFill";
    private static readonly ProtoId<ShaderPrototype> HorizontalShader = "RedshiftSpriteAOHorizontalBlur";
    private static readonly ProtoId<ShaderPrototype> CompositeShader = "RedshiftSpriteAOBlur";
    private static readonly Vector4 ShadowTint = Color.FromSrgb(Color.FromHex("#04080F")).RGBA;
    private static readonly Color EmptyMask = Color.White.WithAlpha(0f);

    [Dependency] private readonly IClyde _clyde = default!;
    [Dependency] private readonly IConfigurationManager _config = default!;
    [Dependency] private readonly IEntityManager _entities = default!;
    [Dependency] private readonly ILightManager _lighting = default!;
    [Dependency] private readonly IMapManager _mapManager = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    [Dependency] private readonly ProfManager _prof = default!;

    private readonly SpriteAmbientOcclusionCasters _casters;
    private readonly SpriteAmbientOcclusionGeometry _geometry;
    private readonly OverlayResourceCache<ViewportResources> _resources = new();
    private readonly Func<IClydeViewport, ViewportResources> _createResources;
    private readonly DrawVertexUV2D[] _compositeQuad = new DrawVertexUV2D[4];

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowEntities;

    public SpriteAmbientOcclusionOverlay()
    {
        IoCManager.InjectDependencies(this);
        _casters = new SpriteAmbientOcclusionCasters(_entities);
        _geometry = new SpriteAmbientOcclusionGeometry(_entities, _mapManager, _lighting);
        _createResources = _ => new ViewportResources(_prototypes);
        ZIndex = AfterLightTargetOverlay.ContentZIndex + 2;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        using var profile = Profile("Sprite Ambient Occlusion");

        var opacity = ReadSetting(RedshiftCCVars.SpriteAmbientOcclusionOpacity, 1f);
        if (opacity <= 0f || args.Viewport.Eye is not { } eye)
            return;

        if (!TryGetProjection(args.Viewport, eye, out var projection))
            return;

        if (!CollectScene(args, eye))
            return;

        var resources = _resources.GetForViewport(args.Viewport, _createResources);
        var (mask, blurred) = resources.GetTargets(_clyde, projection.ViewSize, projection.BlurSize);
        var world = args.WorldHandle;
        var screen = args.RenderHandle.DrawingHandleScreen;
        var previousTransform = world.GetTransform();
        var previousShader = world.GetShader();
        var step = ReadSetting(RedshiftCCVars.SpriteAmbientOcclusionBlur, 4f) * projection.SpritePixelUv;
        var offset = ReadSetting(RedshiftCCVars.SpriteAmbientOcclusionOffset, 8f) * projection.SpritePixelUv.Y;

        try
        {
            DrawMask(world, mask, resources, projection.WorldToMask, eye.Rotation);
            BlurHorizontally(screen, mask, blurred, resources.Horizontal, step.X);
            Composite(world, blurred, resources.Composite, projection, step.Y, offset, opacity);
        }
        finally
        {
            world.SetTransform(previousTransform);
            world.UseShader(previousShader);
        }
    }

    private bool CollectScene(in OverlayDrawArgs args, IEye eye)
    {
        using var profile = Profile("Collect sprite AO scene");

        if (!_casters.Collect(args.MapId, args.WorldBounds))
            return false;

        return _geometry.CollectFloors(args.MapId, args.WorldAABB) &&
            _geometry.CollectOcclusion(args.MapId, args.MapUid, args.WorldAABB, eye);
    }

    private void DrawMask(DrawingHandleWorld world, IRenderTexture mask, ViewportResources resources,
        Matrix3x2 worldToMask, Angle eyeRotation)
    {
        using var profile = Profile("Draw sprite AO mask");

        // RGB stores how much of the sprite silhouette is uncovered. Alpha marks visible floor.
        world.RenderInRenderTarget(mask, () =>
        {
            world.SetTransform(worldToMask);
            world.UseShader(resources.MaskFill);
            _geometry.DrawFloors(world);

            world.UseShader(resources.Mask);
            _casters.Draw(world, worldToMask, eyeRotation);

            // Occluders erase hidden sprites from RGB and keep shadows off the corresponding floor in alpha.
            world.SetTransform(worldToMask);
            world.UseShader(resources.MaskFill);
            _geometry.DrawOcclusion(world);
        }, EmptyMask);
    }

    private void BlurHorizontally(DrawingHandleScreen screen, IRenderTexture mask, IRenderTexture blurred,
        ShaderInstance shader, float step)
    {
        using var profile = Profile("Blur sprite AO mask");

        shader.SetParameter("sampleStep", new Vector2(step, 0f));
        screen.RenderInRenderTarget(blurred, () =>
        {
            screen.SetTransform(Matrix3x2.Identity);
            screen.UseShader(shader);
            screen.DrawTextureRect(mask.Texture, UIBox2.FromDimensions(Vector2.Zero, blurred.Size));
        }, null);
    }

    private void Composite(DrawingHandleWorld world, IRenderTexture blurred,
        ShaderInstance shader, in Projection projection, float step, float offset, float opacity)
    {
        // Clyde submits the final quad with the surrounding world draw queue.
        shader.SetParameter("sampleStep", new Vector2(0f, step));
        shader.SetParameter("offset", offset);
        shader.SetParameter("opacity", opacity);

        var size = projection.ViewSize;
        var matrix = projection.ViewportToWorld;
        _compositeQuad[0] = new(Vector2.Transform(new Vector2(0f, size.Y), matrix), Vector2.Zero);
        _compositeQuad[1] = new(Vector2.Transform(size, matrix), Vector2.UnitX);
        _compositeQuad[2] = new(Vector2.Transform(Vector2.Zero, matrix), Vector2.UnitY);
        _compositeQuad[3] = new(Vector2.Transform(new Vector2(size.X, 0f), matrix), Vector2.One);

        world.SetTransform(Matrix3x2.Identity);
        world.UseShader(shader);
        world.DrawPrimitives(DrawPrimitiveTopology.TriangleStrip, blurred.Texture, _compositeQuad, Color.White);
    }

    private bool TryGetProjection(IClydeViewport viewport, IEye eye, out Projection projection)
    {
        projection = default;
        var size = viewport.RenderTarget.Size;
        if (size.X < 1 || size.Y < 1)
            return false;

        var renderScale = viewport.RenderScale;
        var pixelsPerSpritePixel = eye.Scale * renderScale;
        var worldToViewport = viewport.RenderTarget.GetWorldToLocalMatrix(eye, renderScale);
        if (!Matrix3x2.Invert(worldToViewport, out var viewportToWorld))
            return false;

        // Clyde snaps vertices to render-target pixels. Mask the sprites on the viewport's grid,
        // and downsample the horizontal blur when there is at least one texel per native sprite pixel.
        var downsample = !_config.GetCVar(RedshiftCCVars.SpriteAmbientOcclusionFullResolution)
            && pixelsPerSpritePixel.X >= 2 && pixelsPerSpritePixel.Y >= 2;
        var blurSize = downsample ? new Vector2i((size.X + 1) / 2, (size.Y + 1) / 2) : size;
        projection = new Projection(size, blurSize, worldToViewport, viewportToWorld, pixelsPerSpritePixel / (Vector2) size);
        return true;
    }

    private float ReadSetting(CVarDef<float> setting, float maximum)
    {
        var value = _config.GetCVar(setting);
        return float.IsFinite(value) ? Math.Clamp(value, 0f, maximum) : setting.DefaultValue;
    }

    private ProfManager.GroupGuard? Profile(string stage) => _prof.IsEnabled ? _prof.Group(stage) : null;

    protected override void DisposeBehavior()
    {
        _resources.Dispose();
        _casters.Dispose();
        base.DisposeBehavior();
    }

    private readonly record struct Projection(
        Vector2i ViewSize,
        Vector2i BlurSize,
        Matrix3x2 WorldToMask,
        Matrix3x2 ViewportToWorld,
        Vector2 SpritePixelUv);

    private sealed class ViewportResources : IDisposable
    {
        public readonly ShaderInstance Mask;
        public readonly ShaderInstance MaskFill;
        public readonly ShaderInstance Horizontal;
        public readonly ShaderInstance Composite;

        private IRenderTexture? _mask;
        private IRenderTexture? _blurred;

        public ViewportResources(IPrototypeManager prototypes)
        {
            Mask = prototypes.Index(MaskShader).Instance();
            MaskFill = prototypes.Index(MaskFillShader).Instance();
            Horizontal = prototypes.Index(HorizontalShader).InstanceUnique();
            Composite = prototypes.Index(CompositeShader).InstanceUnique();
            Composite.SetParameter("tint", ShadowTint);
        }

        public (IRenderTexture Mask, IRenderTexture Blurred) GetTargets(IClyde clyde, Vector2i maskSize, Vector2i blurSize)
        {
            if (_mask is { } mask && _blurred is { } blurred && mask.Size == maskSize && blurred.Size == blurSize)
                return (mask, blurred);

            DisposeTargets();
            var format = new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8);
            var samples = new TextureSampleParameters { Filter = true };
            try
            {
                _mask = clyde.CreateRenderTarget(maskSize, format, samples, "sprite-ao-mask");
                _blurred = clyde.CreateRenderTarget(blurSize, format, samples, "sprite-ao-blurred");
                Composite.SetParameter("clipMask", _mask.Texture);
                return (_mask, _blurred);
            }
            catch
            {
                DisposeTargets();
                throw;
            }
        }

        private void DisposeTargets()
        {
            _mask?.Dispose();
            _blurred?.Dispose();
            _mask = null;
            _blurred = null;
        }

        public void Dispose()
        {
            Horizontal.Dispose();
            Composite.Dispose();
            DisposeTargets();
        }
    }
}
