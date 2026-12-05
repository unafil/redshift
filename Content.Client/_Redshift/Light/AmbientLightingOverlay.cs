using System.Numerics;
using Content.Client.Graphics;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Redshift.Light;

internal sealed class AmbientLightingOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> DustShader = "RedshiftAmbientDust";
    private static readonly Vector2i Right = new(1, 0);
    private static readonly Vector2i Up = new(0, 1);

    [Dependency] private readonly IEntityManager _entities = default!;
    [Dependency] private readonly ILightManager _lighting = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    [Dependency] private readonly IGameTiming _timing = default!;

    private readonly SharedTransformSystem _transforms;
    private readonly LightBloom _bloom;
    private readonly OverlayResourceCache<ViewportResources> _resources = new();
    private readonly Func<IClydeViewport, ViewportResources> _createResources;
    private readonly HashSet<Vector2i> _debugTiles = new();

    public bool DustEnabled;
    public bool BloomEnabled;
    public bool DebugRoomBoundaries;
    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public AmbientLightingOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transforms = _entities.System<SharedTransformSystem>();
        _bloom = new LightBloom(_entities, _prototypes);
        _createResources = _ => new ViewportResources(new RoomDust(_entities),
            _prototypes.Index(DustShader).InstanceUnique());
        ZIndex = 5;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var viewport = args.Viewport;
        var lit = _lighting.Enabled && _lighting.DrawLighting && viewport.Eye is { DrawLight: true } &&
            _entities.TryGetComponent(args.MapUid, out MapComponent? map) && map.LightingEnabled;
        if (!DebugRoomBoundaries && (!lit || !DustEnabled && !BloomEnabled))
            return;

        var resources = _resources.GetForViewport(viewport, _createResources);
        var world = args.WorldHandle;
        var oldTransform = world.GetTransform();
        var oldShader = world.GetShader();
        try
        {
            var rooms = DebugRoomBoundaries || lit && DustEnabled
                ? resources.Rooms.GetRooms(args.MapId, args.WorldAABB, _timing.CurTime)
                : Array.Empty<RoomDust.DustRoom>();
            if (lit && DustEnabled)
                DrawDust(args, resources.Dust, rooms);

            if (lit && BloomEnabled)
                _bloom.Draw(args);

            if (DebugRoomBoundaries)
                DrawRoomBoundaries(world, rooms);
        }
        finally
        {
            world.SetTransform(oldTransform);
            world.UseShader(oldShader);
        }
    }

    private void DrawDust(in OverlayDrawArgs args, ShaderInstance shader, IReadOnlyList<RoomDust.DustRoom> rooms)
    {
        var viewport = args.Viewport;
        if (viewport.Eye is not { } eye ||
            !Matrix3x2.Invert(viewport.RenderTarget.GetWorldToLocalMatrix(eye, viewport.RenderScale), out var targetToWorld))
            return;

        if (rooms.Count == 0)
            return;

        var size = viewport.RenderTarget.Size;
        shader.SetParameter("sceneLight", viewport.LightRenderTarget.Texture);
        shader.SetParameter("worldOrigin", Vector2.Transform(new Vector2(0f, size.Y), targetToWorld));
        shader.SetParameter("worldDx", Vector2.TransformNormal(Vector2.UnitX, targetToWorld));
        shader.SetParameter("worldDy", Vector2.TransformNormal(-Vector2.UnitY, targetToWorld));

        var world = args.WorldHandle;
        world.UseShader(shader);
        foreach (var room in rooms)
        {
            if (!_entities.TryGetComponent(room.Grid, out TransformComponent? transform))
                continue;

            world.SetTransform(_transforms.GetWorldMatrix(transform));
            var color = Color.White.WithAlpha(room.Density);
            var sizeInTiles = new Vector2(room.TileSize);
            foreach (var tile in room.Tiles)
            {
                var corner = (Vector2) tile * room.TileSize;
                world.DrawRect(new Box2(corner, corner + sizeInTiles), color);
            }
        }
    }

    private void DrawRoomBoundaries(DrawingHandleWorld world, IReadOnlyList<RoomDust.DustRoom> rooms)
    {
        world.UseShader(null);
        foreach (var room in rooms)
        {
            if (!_entities.TryGetComponent(room.Grid, out TransformComponent? transform))
                continue;

            world.SetTransform(_transforms.GetWorldMatrix(transform));
            _debugTiles.Clear();
            _debugTiles.UnionWith(room.Tiles);
            var color = (room.Occupied ? Color.Orange : Color.Cyan).WithAlpha(0.8f);
            foreach (var tile in room.Tiles)
            {
                var box = Box2.FromDimensions((Vector2) tile * room.TileSize, new Vector2(room.TileSize));
                if (!_debugTiles.Contains(tile + Right))
                    world.DrawLine(box.BottomRight, box.TopRight, color);
                if (!_debugTiles.Contains(tile - Right))
                    world.DrawLine(box.BottomLeft, box.TopLeft, color);
                if (!_debugTiles.Contains(tile + Up))
                    world.DrawLine(box.TopLeft, box.TopRight, color);
                if (!_debugTiles.Contains(tile - Up))
                    world.DrawLine(box.BottomLeft, box.BottomRight, color);
            }
        }
    }

    protected override void DisposeBehavior()
    {
        _resources.Dispose();
        _bloom.Dispose();
        base.DisposeBehavior();
    }

    private sealed class ViewportResources(RoomDust rooms, ShaderInstance dust) : IDisposable
    {
        public readonly RoomDust Rooms = rooms;
        public readonly ShaderInstance Dust = dust;
        public void Dispose() => Dust.Dispose();
    }
}
