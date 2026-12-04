using System.Numerics;
using Content.Client.Graphics;
using Robust.Client.ComponentTrees;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Redshift.Light;

internal sealed class AmbientLightingOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> DustShader = "RedshiftAmbientDust";
    private static readonly ProtoId<ShaderPrototype> BloomShader = "RedshiftLightBloom";

    [Dependency] private readonly IEntityManager _entities = default!;
    [Dependency] private readonly ILightManager _lighting = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    [Dependency] private readonly IGameTiming _timing = default!;

    private readonly SharedTransformSystem _transforms;
    private readonly LightTreeSystem _lights;
    private readonly List<Entity<PointLightComponent, TransformComponent>> _visibleLights = new();
    private readonly OverlayResourceCache<ViewportResources> _resources = new();
    private readonly Func<IClydeViewport, ViewportResources> _createResources;

    public bool DustEnabled;
    public bool BloomEnabled;
    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public AmbientLightingOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transforms = _entities.System<SharedTransformSystem>();
        _lights = _entities.System<LightTreeSystem>();
        _createResources = _ => new ViewportResources(new RoomDust(_entities),
            _prototypes.Index(DustShader).InstanceUnique(), _prototypes.Index(BloomShader).InstanceUnique());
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
                DrawBloom(args, resources.Bloom);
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

        var rooms = resources.Rooms.GetRooms(args.MapId, args.WorldAABB, _timing.RealTime);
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

    private void DrawBloom(in OverlayDrawArgs args, ShaderInstance shader)
    {
        _visibleLights.Clear();
        _lights.QueryAabb(_visibleLights, args.MapId, args.WorldBounds);
        if (_visibleLights.Count == 0)
            return;

        shader.SetParameter("sceneLight", args.Viewport.LightRenderTarget.Texture);
        var world = args.WorldHandle;
        world.SetTransform(Matrix3x2.Identity);
        world.UseShader(shader);
        foreach (var (_, light, transform) in _visibleLights)
        {
            if (!transform.Anchored || !light.Enabled || light.ContainerOccluded || light.Energy < 0.45f || light.Radius < 1.2f)
                continue;

            var position = Vector2.Transform(light.Offset, _transforms.GetWorldMatrix(transform));
            var radius = new Vector2(Math.Clamp(light.Radius * 0.20f + 0.12f, 0.28f, 0.98f));
            var strength = Math.Clamp(light.Energy * 0.095f, 0.045f, 0.27f);
            var color = light.Color;
            world.DrawRect(new Box2(position - radius, position + radius), color.WithAlpha(strength));
        }
    }

    protected override void DisposeBehavior()
    {
        _resources.Dispose();
        base.DisposeBehavior();
    }

    private sealed class ViewportResources(RoomDust rooms, ShaderInstance dust, ShaderInstance bloom) : IDisposable
    {
        public readonly RoomDust Rooms = rooms;
        public readonly ShaderInstance Dust = dust;
        public readonly ShaderInstance Bloom = bloom;

        public void Dispose()
        {
            Dust.Dispose();
            Bloom.Dispose();
        }
    }
}
