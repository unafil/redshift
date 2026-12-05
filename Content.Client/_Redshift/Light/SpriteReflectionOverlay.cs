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
using Robust.Shared.Timing;
using SpriteDepth = Content.Shared.DrawDepth.DrawDepth;

namespace Content.Client._Redshift.Light;

internal sealed class SpriteReflectionOverlay : GridOverlay
{
    private static readonly ProtoId<ShaderPrototype> CaptureShader = "RedshiftSpriteReflectionCapture";
    private static readonly ProtoId<ShaderPrototype> VisibleCaptureShader = "RedshiftSpriteReflectionVisibleCapture";
    private static readonly ProtoId<ShaderPrototype> MaskFillShader = "RedshiftSpriteAOMaskFill";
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
    [Dependency] private readonly IGameTiming _timing = default!;

    private readonly SharedMapSystem _maps;
    private readonly SpriteSystem _sprites;
    private readonly SpriteTreeSystem _spriteTree;
    private readonly SharedTransformSystem _transforms;
    private readonly TurfSystem _turfs;
    private readonly EntityQuery<SpriteReflectionSurfaceComponent> _surfaces;
    private readonly GroundEffectSpriteCasters _casters;
    private readonly SpriteAmbientOcclusionGeometry _visibility;
    private readonly SpriteLayerDrawingHandle _surfaceHandle = new();
    private readonly OverlayResourceCache<ViewportResources> _resources = new();
    private readonly Func<IClydeViewport, ViewportResources> _createResources;
    private ShaderInstance? _capture;

    private List<Entity<MapGridComponent>> _grids = new();
    public override OverlaySpace Space => OverlaySpace.WorldSpaceGrids | OverlaySpace.WorldSpaceEntities;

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
        _visibility = new SpriteAmbientOcclusionGeometry(_entities, _mapManager, _lighting);
        _createResources = _ => new ViewportResources(_prototypes.Index(SurfaceShader).InstanceUnique(),
            _prototypes.Index(VisibleCaptureShader).InstanceUnique());
        // This depth follows liquid surfaces in the entity pass and precedes decals in the grid pass.
        ZIndex = (int) SpriteDepth.Puddles + 1;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var viewport = args.Viewport;
        var size = viewport.RenderTarget.Size;
        if (viewport.Eye is not { } eye || size.X < 1 || size.Y < 1)
            return;

        var resources = _resources.GetForViewport(viewport, _createResources);
        if (resources.Frame != _timing.CurFrame)
        {
            resources.Frame = _timing.CurFrame;
            resources.Captured = false;
            CollectSurfaces(args, eye, resources);
        }

        // Grid tiles reflect beneath decals and floor entities. Water and puddles are drawn later as entities.
        var drawTiles = args.Space == OverlaySpace.WorldSpaceGrids;
        if (drawTiles ? !resources.TileGrids.Contains(Grid.Owner) : resources.Sprites.Count == 0)
            return;

        var worldToTarget = viewport.RenderTarget.GetWorldToLocalMatrix(eye, viewport.RenderScale);
        if (!Matrix3x2.Invert(worldToTarget, out var targetToWorld))
            return;

        var target = resources.GetTarget(_clyde, size);
        var world = args.WorldHandle;
        var previousTransform = world.GetTransform();
        var previousShader = world.GetShader();
        try
        {
            if (!resources.Captured && resources.Bounds is { } bounds)
            {
                CaptureReflections(args, eye, resources, target, worldToTarget, bounds);
                resources.Captured = true;
            }

            var shader = resources.Surface;
            shader.SetParameter("worldOrigin", Vector2.Transform(new Vector2(0f, size.Y), targetToWorld));
            shader.SetParameter("worldDx", Vector2.TransformNormal(Vector2.UnitX, targetToWorld));
            shader.SetParameter("worldDy", Vector2.TransformNormal(-Vector2.UnitY, targetToWorld));
            shader.SetParameter("spritePixel", eye.Scale * viewport.RenderScale / (Vector2) size);
            world.UseShader(shader);

            if (drawTiles)
            {
                // Flush these reflections and decals before Clyde draws the next grid's tiles.
                RequiresFlush = true;
                foreach (var tile in resources.Tiles)
                {
                    if (tile.Grid != Grid.Owner)
                        continue;

                    world.SetTransform(tile.GridTransform);
                    world.DrawRect(tile.Bounds, tile.Material);
                }

                return;
            }

            foreach (var surface in resources.Sprites)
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

    private void CaptureReflections(in OverlayDrawArgs args, IEye eye, ViewportResources resources,
        IRenderTexture target, Matrix3x2 worldToTarget, Box2 bounds)
    {
        // A caster just outside the viewport can still project into the reflection target.
        var casterBounds = args.WorldBounds.Enlarged(2f);
        var hasCasters = _casters.Collect(args.MapId, casterBounds);
        var allowCapture = hasCasters && _visibility.CollectOcclusion(args.MapId, args.MapUid, casterBounds.CalcBoundingBox(), eye);
        var world = args.WorldHandle;
        Matrix3x2? visibilityUv = null;
        if (allowCapture && _visibility.HasOcclusion)
        {
            // Match the source pixels to the render target, with padding for offscreen casters.
            var pixelsPerMeter = Math.Max(new Vector2(worldToTarget.M11, worldToTarget.M12).Length(),
                new Vector2(worldToTarget.M21, worldToTarget.M22).Length());
            var padding = (int) Math.Clamp(MathF.Ceiling(pixelsPerMeter * 2f), 16f, 256f);
            var mask = resources.GetVisibility(_clyde, target.Size + 2 * padding);
            var worldToMask = worldToTarget * Matrix3x2.CreateTranslation(padding, padding);
            world.RenderInRenderTarget(mask, () =>
            {
                world.SetTransform(worldToMask);
                world.UseShader(_prototypes.Index(MaskFillShader).Instance());
                _visibility.DrawOcclusion(world);
            }, Color.White);

            visibilityUv = worldToMask * Matrix3x2.CreateScale(1f / mask.Size.X, -1f / mask.Size.Y) *
                Matrix3x2.CreateTranslation(0f, 1f);
            resources.VisibleCapture.SetParameter("sourceVisibility", mask.Texture);
        }

        world.RenderInRenderTarget(target, () =>
        {
            if (!allowCapture)
                return;

            world.UseShader(visibilityUv.HasValue
                ? resources.VisibleCapture
                : _capture ??= _prototypes.Index(CaptureShader).Instance());
            _casters.DrawReflections(world, worldToTarget, eye, bounds.Enlarged(0.10f), _contacts, visibilityUv);
        }, new Color(0f, 0f, 0f, 0f));
    }

    private void CollectSurfaces(in OverlayDrawArgs args, IEye eye, ViewportResources resources)
    {
        resources.Tiles.Clear();
        resources.TileGrids.Clear();
        resources.Sprites.Clear();
        resources.Bounds = null;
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
                    AddTileRun(resources, uid, first, last, grid.TileSize, transform, material);
                    start = null;
                }

                start ??= indices;
                last = indices;
                material = nextMaterial;
            }

            if (start is { } remaining)
                AddTileRun(resources, uid, remaining, last, grid.TileSize, transform, material);
        }

        var query = (Overlay: this, EyeRotation: eye.Rotation, Resources: resources);
        _spriteTree.QueryAabb(ref query,
            static (ref (SpriteReflectionOverlay Overlay, Angle EyeRotation, ViewportResources Resources) state,
                in ComponentTreeEntry<SpriteComponent> entry) =>
            {
                state.Overlay.AddSpriteSurface(entry, state.EyeRotation, state.Resources);
                return true;
            }, args.MapId, args.WorldBounds);
    }

    private static void AddTileRun(ViewportResources resources, EntityUid grid, Vector2i first, Vector2i last,
        float tileSize, Matrix3x2 transform, Color material)
    {
        var bounds = new Box2(first * tileSize, (last + Vector2i.One) * tileSize);
        resources.Tiles.Add(new TileSurface(grid, transform, bounds, material));
        resources.TileGrids.Add(grid);
        resources.ExpandBounds(transform.TransformBox(bounds));
    }

    private void AddSpriteSurface(in ComponentTreeEntry<SpriteComponent> entry, Angle eyeRotation, ViewportResources resources)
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
        resources.Sprites.Add(new SpriteSurface(sprite, position, rotation, material));
        resources.ExpandBounds(_sprites.CalculateBounds(sprite, position, rotation, eyeRotation).CalcBoundingBox());
    }

    protected override void DisposeBehavior()
    {
        _resources.Dispose();
        _casters.Dispose();
        _surfaceHandle.Dispose();
        base.DisposeBehavior();
    }

    private readonly record struct TileSurface(EntityUid Grid, Matrix3x2 GridTransform, Box2 Bounds, Color Material);
    private readonly record struct SpriteSurface(
        Entity<SpriteComponent> Sprite, Vector2 Position, Angle Rotation, Color Material);

    private sealed class ViewportResources(ShaderInstance surface, ShaderInstance visibleCapture) : IDisposable
    {
        public readonly ShaderInstance Surface = surface;
        public readonly ShaderInstance VisibleCapture = visibleCapture;
        public readonly List<TileSurface> Tiles = new();
        public readonly HashSet<EntityUid> TileGrids = new();
        public readonly List<SpriteSurface> Sprites = new();
        public uint? Frame;
        public bool Captured;
        public Box2? Bounds;
        private IRenderTexture? _target;
        private IRenderTexture? _visibility;

        public void ExpandBounds(Box2 bounds) => Bounds = Bounds is { } current ? current.Union(bounds) : bounds;

        public IRenderTexture GetVisibility(IClyde clyde, Vector2i size)
        {
            if (_visibility is { } mask && mask.Size == size)
                return mask;

            _visibility?.Dispose();
            _visibility = clyde.CreateRenderTarget(size, new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8),
                name: "sprite-reflection-visibility");
            return _visibility;
        }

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
            VisibleCapture.Dispose();
            _target?.Dispose();
            _visibility?.Dispose();
        }
    }
}
