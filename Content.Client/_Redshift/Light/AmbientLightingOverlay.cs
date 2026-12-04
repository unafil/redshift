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

    [Dependency] private readonly IEntityManager _entities = default!;
    [Dependency] private readonly ILightManager _lighting = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    [Dependency] private readonly IGameTiming _timing = default!;

    private readonly SharedTransformSystem _transforms;
    private readonly LightBloom _bloom;
    private readonly OverlayResourceCache<ViewportResources> _resources = new();
    private readonly Func<IClydeViewport, ViewportResources> _createResources;

    public bool DustEnabled;
    public bool BloomEnabled;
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
        if ((!DustEnabled && !BloomEnabled) || !_lighting.Enabled || viewport.Eye is not { DrawLight: true } ||
            !_entities.TryGetComponent(args.MapUid, out MapComponent? map) || !map.LightingEnabled)
            return;

        var resources = _resources.GetForViewport(viewport, _createResources);
        var world = args.WorldHandle;
        var oldTransform = world.GetTransform();
        var oldShader = world.GetShader();
        try
        {
            if (DustEnabled)
                DrawDust(args, resources);

            if (BloomEnabled)
                _bloom.Draw(args);
        }
        finally
        {
            world.SetTransform(oldTransform);
            world.UseShader(oldShader);
        }
    }

    private void DrawDust(in OverlayDrawArgs args, ViewportResources resources)
    {
        var viewport = args.Viewport;
        if (viewport.Eye is not { } eye ||
            !Matrix3x2.Invert(viewport.RenderTarget.GetWorldToLocalMatrix(eye, viewport.RenderScale), out var targetToWorld))
            return;

        var rooms = resources.Rooms.GetRooms(args.MapId, args.WorldAABB, _timing.CurTime);
        if (rooms.Count == 0)
            return;

        var size = viewport.RenderTarget.Size;
        var shader = resources.Dust;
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
