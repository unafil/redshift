using System.Numerics;
using Content.Client.Graphics;
using Robust.Client.ComponentTrees;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Graphics;
using Robust.Shared.Prototypes;

namespace Content.Client._Redshift.Light;

/// <summary>
/// Captures powered emissive sprite layers at their rendered position and blurs the capture.
/// </summary>
internal sealed class LightBloom : IDisposable
{
    private static readonly ProtoId<ShaderPrototype> Capture = "RedshiftBloomCapture";
    private static readonly ProtoId<ShaderPrototype> Blur = "RedshiftBloomBlur";
    private static readonly ProtoId<ShaderPrototype> Downsample = "RedshiftLightBufferCopy";
    private static readonly ProtoId<ShaderPrototype> Composite = "RedshiftLightBloom";
    private static readonly Color Empty = new(0f, 0f, 0f, 0f);

    private readonly IEntityManager _entities;
    private readonly IPrototypeManager _prototypes;
    private readonly IClyde _clyde;
    private readonly LightTreeSystem _lights;
    private readonly SpriteSystem _sprites;
    private readonly SharedTransformSystem _transforms;
    private readonly List<Entity<PointLightComponent, TransformComponent>> _visible;
    private readonly List<Emitter> _emitters;
    private readonly OverlayResourceCache<ViewportResources> _resources;
    private readonly SpriteLayerDrawingHandle _layers;
    private readonly Func<IClydeViewport, ViewportResources> _createResources;
    private ShaderInstance? _capture;

    public LightBloom(IEntityManager entities, IPrototypeManager prototypes)
    {
        _entities = entities;
        _prototypes = prototypes;
        _clyde = IoCManager.Resolve<IClyde>();
        _lights = entities.System<LightTreeSystem>();
        _sprites = entities.System<SpriteSystem>();
        _transforms = entities.System<SharedTransformSystem>();
        _visible = new();
        _emitters = new();
        _resources = new();
        _layers = new();
        _createResources = CreateResources;
    }

    private ViewportResources CreateResources(IClydeViewport _) =>
        new(_prototypes.Index(Downsample).Instance(), _prototypes.Index(Blur).InstanceUnique(),
            _prototypes.Index(Composite).InstanceUnique());

    public void Draw(in OverlayDrawArgs args)
    {
        var viewport = args.Viewport;
        var size = viewport.RenderTarget.Size;
        if (viewport.Eye is not { } eye || size.X < 1 || size.Y < 1)
            return;

        CollectEmitters(args);
        if (_emitters.Count == 0)
            return;

        var halfSize = new Vector2i((size.X + 1) / 2, (size.Y + 1) / 2);
        var resources = _resources.GetForViewport(viewport, _createResources);
        var (emission, mask, horizontal) = resources.GetTargets(_clyde, size, halfSize);
        var worldToMask = emission.GetWorldToLocalMatrix(eye, viewport.RenderScale);
        var world = args.WorldHandle;
        world.RenderInRenderTarget(emission, () =>
        {
            world.UseShader(_capture ??= _prototypes.Index(Capture).Instance());
            foreach (var emitter in _emitters)
            {
                var (position, rotation) = _transforms.GetWorldPositionRotation(emitter.Transform);
                _layers.Begin(world, worldToMask, emitter.Tint, emissiveOnly: true);
                _sprites.RenderSprite(emitter.Sprite, _layers, eye.Rotation, rotation, position);
            }
        }, Empty);

        var screen = args.RenderHandle.DrawingHandleScreen;
        var blurRect = UIBox2.FromDimensions(Vector2.Zero, halfSize);
        screen.RenderInRenderTarget(mask, () =>
        {
            screen.SetTransform(Matrix3x2.Identity);
            screen.UseShader(resources.Downsample);
            screen.DrawTextureRect(emission.Texture, blurRect);
        }, null);

        resources.Horizontal.SetParameter("sampleStep", Vector2.UnitX);
        screen.RenderInRenderTarget(horizontal, () =>
        {
            screen.SetTransform(Matrix3x2.Identity);
            screen.UseShader(resources.Horizontal);
            screen.DrawTextureRect(mask.Texture, blurRect);
        }, null);

        resources.Composite.SetParameter("sampleStep", Vector2.UnitY);
        world.SetTransform(Matrix3x2.Identity);
        world.UseShader(resources.Composite);
        world.DrawTextureRect(horizontal.Texture, args.WorldBounds);
    }

    private void CollectEmitters(in OverlayDrawArgs args)
    {
        _visible.Clear();
        _emitters.Clear();
        _lights.QueryAabb(_visible, args.MapId, args.WorldBounds);
        foreach (var (uid, light, transform) in _visible)
        {
            if (!transform.Anchored || !light.Enabled || light.ContainerOccluded || light.Energy <= 0f ||
                !_entities.TryGetComponent(uid, out SpriteComponent? sprite) || !sprite.Visible)
                continue;

            var entity = new Entity<SpriteComponent>(uid, sprite);
            for (var index = 0; _sprites.TryGetLayer((uid, sprite), index, out var layer, logMissing: false); index++)
            {
                if (!layer.Visible || layer.Blank || layer.ShaderPrototype != SpriteSystem.UnshadedId ||
                    layer.CopyToShaderParameters != null)
                    continue;

                var color = light.Color;
                var tint = new Color((1f + color.R) * 0.5f, (1f + color.G) * 0.5f, (1f + color.B) * 0.5f,
                    Math.Clamp(0.42f + light.Energy * 0.17f, 0.42f, 1f));
                _emitters.Add(new Emitter(entity, transform, tint));
                break;
            }
        }
    }

    public void Dispose()
    {
        _resources.Dispose();
        _layers.Dispose();
    }

    private readonly record struct Emitter(Entity<SpriteComponent> Sprite, TransformComponent Transform, Color Tint);

    private sealed class ViewportResources(ShaderInstance downsample, ShaderInstance horizontal, ShaderInstance composite) : IDisposable
    {
        public readonly ShaderInstance Downsample = downsample;
        public readonly ShaderInstance Horizontal = horizontal;
        public readonly ShaderInstance Composite = composite;
        private IRenderTexture? _emission;
        private IRenderTexture? _mask;
        private IRenderTexture? _horizontal;

        public (IRenderTexture Emission, IRenderTexture Mask, IRenderTexture Horizontal) GetTargets(
            IClyde clyde, Vector2i size, Vector2i halfSize)
        {
            if (_emission is { } emission && emission.Size == size && _mask is { } mask && _horizontal is { } blur)
                return (emission, mask, blur);

            _emission?.Dispose();
            _mask?.Dispose();
            _horizontal?.Dispose();
            var sampling = new TextureSampleParameters { Filter = true };
            var captureFormat = new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8);
            var blurFormat = new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba16F);
            _emission = clyde.CreateRenderTarget(size, captureFormat, sampling, "redshift-bloom-emission");
            _mask = clyde.CreateRenderTarget(halfSize, blurFormat, sampling, "redshift-bloom-downsample");
            _horizontal = clyde.CreateRenderTarget(halfSize, blurFormat, sampling, "redshift-bloom-horizontal");
            return (_emission, _mask, _horizontal);
        }

        public void Dispose()
        {
            Horizontal.Dispose();
            Composite.Dispose();
            _emission?.Dispose();
            _mask?.Dispose();
            _horizontal?.Dispose();
        }
    }
}
