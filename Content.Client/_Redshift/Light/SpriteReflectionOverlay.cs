using System.Numerics;
using Content.Client.Graphics;
using Content.Shared._Redshift.Light;
using Content.Shared.Fluids;
using Content.Shared.Maps;
using Robust.Client.ComponentTrees;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Prototypes;
using SpriteDepth = Content.Shared.DrawDepth.DrawDepth;

namespace Content.Client._Redshift.Light;

internal sealed class SpriteReflectionOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> CaptureShader = "RedshiftSpriteReflectionCapture";
    private static readonly ProtoId<ShaderPrototype> SurfaceShader = "RedshiftSpriteReflectionSurface";
    private static readonly Color Ice = new(0f, 0f, 0f);
    private static readonly Color Puddle = new(0f, 1f, 0f);
    private static readonly Color Glass = new(0f, 0f, 1f);

    [Dependency] private readonly IClyde _clyde = default!;
    [Dependency] private readonly IEntityManager _entities = default!;
    [Dependency] private readonly ILightManager _lighting = default!;
    [Dependency] private readonly IMapManager _mapManager = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    [Dependency] private readonly SpriteReflectionContacts _contacts = default!;

    private readonly SharedMapSystem _maps;
    private readonly SpriteSystem _sprites;
    private readonly SpriteTreeSystem _spriteTree;
    private readonly SharedTransformSystem _transforms;
    private readonly TurfSystem _turfs;
    private readonly EntityQuery<SpriteReflectionSurfaceComponent> _surfaces;
    private readonly GroundEffectSpriteCasters _casters;
    private readonly SpriteLayerDrawingHandle _surfaceHandle = new();
    private readonly OverlayResourceCache<ViewportResources> _resources = new();
    private readonly Func<IClydeViewport, ViewportResources> _createResources;
    private ShaderInstance? _capture;

    private List<Entity<MapGridComponent>> _grids = new();
    private readonly List<TileSurface> _tiles = new();
    private readonly List<SpriteSurface> _spriteSurfaces = new();
    private Box2? _surfaceBounds;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceEntities;

    public SpriteReflectionOverlay()
    {
        IoCManager.InjectDependencies(this);
        _maps = _entities.System<SharedMapSystem>();
        _sprites = _entities.System<SpriteSystem>();
        _spriteTree = _entities.System<SpriteTreeSystem>();
        _transforms = _entities.System<SharedTransformSystem>();
        _turfs = _entities.System<TurfSystem>();
        _surfaces = _entities.GetEntityQuery<SpriteReflectionSurfaceComponent>();
        _casters = new GroundEffectSpriteCasters(_entities, _prototypes);
        _createResources = _ => new ViewportResources(_prototypes.Index(SurfaceShader).InstanceUnique());
        ZIndex = (int) SpriteDepth.Puddles + 1;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var viewport = args.Viewport;
        var size = viewport.RenderTarget.Size;
        if (viewport.Eye is not { } eye || size.X < 1 || size.Y < 1)
            return;

        var worldToTarget = viewport.RenderTarget.GetWorldToLocalMatrix(eye, viewport.RenderScale);
        if (!Matrix3x2.Invert(worldToTarget, out var targetToWorld))
            return;

        CollectSurfaces(args, eye);
        if (_surfaceBounds is not { } bounds)
            return;

        // Sprites immediately outside the viewport can still project a reflection into it.
        var casterBounds = args.WorldBounds.Enlarged(2f);
        var hasCasters = _casters.Collect(args.MapId, casterBounds);
        var checkOcclusion = _lighting.Enabled && eye.DrawLight && eye.DrawFov &&
            _entities.TryGetComponent(args.MapUid, out MapComponent? map) && map.LightingEnabled;

        var resources = _resources.GetForViewport(viewport, _createResources);
        var target = resources.GetTarget(_clyde, size);
        var world = args.WorldHandle;
        var previousTransform = world.GetTransform();
        var previousShader = world.GetShader();
        try
        {
            world.RenderInRenderTarget(target, () =>
            {
                if (!hasCasters)
                    return;

                world.UseShader(_capture ??= _prototypes.Index(CaptureShader).Instance());
                _casters.DrawReflections(world, worldToTarget, eye, bounds.Enlarged(0.10f), _contacts, checkOcclusion);
            }, new Color(0f, 0f, 0f, 0f));

            var shader = resources.Surface;
            shader.SetParameter("worldOrigin", Vector2.Transform(new Vector2(0f, size.Y), targetToWorld));
            shader.SetParameter("worldDx", Vector2.TransformNormal(Vector2.UnitX, targetToWorld));
            shader.SetParameter("worldDy", Vector2.TransformNormal(-Vector2.UnitY, targetToWorld));
            shader.SetParameter("spritePixel", eye.Scale * viewport.RenderScale / (Vector2) size);
            world.UseShader(shader);

            foreach (var tile in _tiles)
            {
                world.SetTransform(tile.GridTransform);
                world.DrawRect(tile.Bounds, tile.Material);
            }

            foreach (var surface in _spriteSurfaces)
            {
                _surfaceHandle.Begin(world, Matrix3x2.Identity, surface.Material);
                _sprites.RenderSprite(surface.Sprite, _surfaceHandle, eye.Rotation, surface.Rotation, surface.Position);
            }
        }
        finally
        {
            world.SetTransform(previousTransform);
            world.UseShader(previousShader);
        }
    }

    private void CollectSurfaces(in OverlayDrawArgs args, IEye eye)
    {
        _tiles.Clear();
        _spriteSurfaces.Clear();
        _surfaceBounds = null;
        _grids.Clear();
        _mapManager.FindGridsIntersecting(args.MapId, args.WorldAABB, ref _grids, approx: false, includeMap: true);
        foreach (var (uid, grid) in _grids)
        {
            var transform = _transforms.GetWorldMatrix(uid);
            var tiles = _maps.GetTilesEnumerator(uid, grid, args.WorldAABB);
            Vector2i? start = null;
            Vector2i last = default;
            Color material = default;
            while (tiles.MoveNext(out var tile))
            {
                var definition = _turfs.GetContentTileDefinition(tile);
                if (!definition.ReflectSprites && !definition.GlassReflection)
                    continue;

                var nextMaterial = definition.GlassReflection ? Glass : Ice;
                var indices = tile.GridIndices;
                if (start is { } first && (indices.X != last.X || indices.Y != last.Y + 1 || material != nextMaterial))
                {
                    AddTileRun(first, last, grid.TileSize, transform, material);
                    start = null;
                }

                start ??= indices;
                last = indices;
                material = nextMaterial;
            }

            if (start is { } remaining)
                AddTileRun(remaining, last, grid.TileSize, transform, material);
        }

        var query = (Overlay: this, EyeRotation: eye.Rotation);
        _spriteTree.QueryAabb(ref query,
            static (ref (SpriteReflectionOverlay Overlay, Angle EyeRotation) state, in ComponentTreeEntry<SpriteComponent> entry) =>
            {
                state.Overlay.AddSpriteSurface(entry, state.EyeRotation);
                return true;
            }, args.MapId, args.WorldBounds);
    }

    private void AddTileRun(Vector2i first, Vector2i last, float tileSize, Matrix3x2 transform, Color material)
    {
        var bounds = new Box2(first * tileSize, (last + Vector2i.One) * tileSize);
        _tiles.Add(new TileSurface(transform, bounds, material));
        ExpandSurfaceBounds(transform.TransformBox(bounds));
    }

    private void AddSpriteSurface(in ComponentTreeEntry<SpriteComponent> entry, Angle eyeRotation)
    {
        if (!entry.Component.Visible || entry.Component.Color.A <= 0f || !_surfaces.TryComp(entry.Uid, out var surface))
            return;

        var sprite = new Entity<SpriteComponent>(entry.Uid, entry.Component);
        Color material;
        if (surface.Glass)
        {
            if (!entry.Transform.Anchored)
                return;

            material = Glass.WithAlpha(entry.Component.Color.A);
        }
        else if (surface.AnimatedWater)
        {
            var frame = _sprites.TryGetLayer((entry.Uid, entry.Component), 0, out var layer, logMissing: false)
                ? layer.AnimationFrame
                : 0;
            material = Color.ToSrgb(new Color(1f, 0f, frame % 8 / 8f));
        }
        else
        {
            // Puddle appearance already blends solution opacity as its contents change.
            // Fade reflections quickly as a spill approaches the opacity of blood.
            var translucency = Math.Clamp((1f - sprite.Comp.Color.A) / (1f - SharedPuddleSystem.DefaultPuddleOpacity), 0f, 1f);
            if (translucency <= 0f)
                return;

            material = Puddle.WithAlpha(translucency * translucency);
        }

        var (position, rotation) = _transforms.GetWorldPositionRotation(entry.Transform);
        _spriteSurfaces.Add(new SpriteSurface(sprite, position, rotation, material));
        ExpandSurfaceBounds(_sprites.CalculateBounds(sprite, position, rotation, eyeRotation).CalcBoundingBox());
    }

    private void ExpandSurfaceBounds(Box2 bounds)
    {
        _surfaceBounds = _surfaceBounds is { } current ? current.Union(bounds) : bounds;
    }

    protected override void DisposeBehavior()
    {
        _resources.Dispose();
        _casters.Dispose();
        _surfaceHandle.Dispose();
        base.DisposeBehavior();
    }

    private readonly record struct TileSurface(Matrix3x2 GridTransform, Box2 Bounds, Color Material);
    private readonly record struct SpriteSurface(
        Entity<SpriteComponent> Sprite, Vector2 Position, Angle Rotation, Color Material);

    private sealed class ViewportResources(ShaderInstance surface) : IDisposable
    {
        public readonly ShaderInstance Surface = surface;
        private IRenderTexture? _target;

        public IRenderTexture GetTarget(IClyde clyde, Vector2i size)
        {
            if (_target is { } target && target.Size == size)
                return target;

            _target?.Dispose();
            _target = null;
            _target = clyde.CreateRenderTarget(size, new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8),
                new TextureSampleParameters { Filter = true }, "sprite-reflections");
            Surface.SetParameter("reflections", _target.Texture);
            return _target;
        }

        public void Dispose()
        {
            Surface.Dispose();
            _target?.Dispose();
        }
    }
}
