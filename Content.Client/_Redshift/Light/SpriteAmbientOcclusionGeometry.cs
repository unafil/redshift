using System.Numerics;
using System.Runtime.InteropServices;
using Content.Shared.Maps;
using Robust.Client.Graphics;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Client._Redshift.Light;

/// <summary>
/// Builds the floor coverage and conservative field-of-view geometry for the sprite AO mask.
/// </summary>
internal sealed class SpriteAmbientOcclusionGeometry(
    IEntityManager entities,
    IMapManager mapManager,
    ILightManager lighting)
{
    private readonly SharedMapSystem _maps = entities.System<SharedMapSystem>();
    private readonly OccluderSystem _occluders = entities.System<OccluderSystem>();
    private readonly SharedTransformSystem _transforms = entities.System<SharedTransformSystem>();
    private readonly TurfSystem _turfs = entities.System<TurfSystem>();

    private List<Entity<MapGridComponent>> _grids = new();
    private readonly List<Entity<OccluderComponent, TransformComponent>> _nearbyOccluders = new();
    private readonly List<Vector2> _floors = new();
    private readonly List<Vector2> _occlusion = new();

    public bool HasOcclusion => _occlusion.Count > 0;

    public bool CollectFloors(MapId map, Box2 bounds)
    {
        _floors.Clear();
        _grids.Clear();
        mapManager.FindGridsIntersecting(map, bounds, ref _grids, approx: false, includeMap: true);

        foreach (var (uid, grid) in _grids)
        {
            var transform = _transforms.GetWorldMatrix(uid);
            var tiles = _maps.GetTilesEnumerator(uid, grid, bounds);
            Vector2i? start = null;
            Vector2i last = default;
            while (tiles.MoveNext(out var tile))
            {
                if (_turfs.IsSpace(tile))
                    continue;

                var indices = tile.GridIndices;
                // The tile iterator advances Y within each column.
                if (start is { } first && (indices.X != last.X || indices.Y != last.Y + 1))
                {
                    AddFloorRun(first, last, grid.TileSize, transform);
                    start = null;
                }

                start ??= indices;
                last = indices;
            }

            if (start is { } remaining)
                AddFloorRun(remaining, last, grid.TileSize, transform);
        }

        return _floors.Count > 0;
    }

    public bool CollectOcclusion(MapId map, EntityUid mapUid, Box2 bounds, IEye eye)
    {
        _occlusion.Clear();
        if (!UsesFieldOfView(mapUid, eye))
            return true;

        var origin = eye.Position.Position;
        _nearbyOccluders.Clear();
        _occluders.QueryAabb(_nearbyOccluders, map, bounds.Union(new Box2(origin, origin)));

        var reach = Vector2.Distance(origin, bounds.Center) + bounds.Size.Length();
        foreach (var (_, occluder, transform) in _nearbyOccluders)
        {
            if (!occluder.Enabled)
                continue;

            if (!AddOccluder(occluder.BoundingBox, _transforms.GetWorldMatrix(transform), origin, reach))
                return false;
        }

        return true;
    }

    public void DrawFloors(DrawingHandleWorld handle) => DrawGeometry(handle, _floors, Color.White);

    public void DrawOcclusion(DrawingHandleWorld handle) => DrawGeometry(handle, _occlusion, Color.White.WithAlpha(0f));

    private bool UsesFieldOfView(EntityUid map, IEye eye)
    {
        return lighting.Enabled && eye.DrawLight && eye.DrawFov &&
            entities.TryGetComponent(map, out MapComponent? component) && component.LightingEnabled;
    }

    private void AddFloorRun(Vector2i first, Vector2i last, float tileSize, Matrix3x2 transform)
    {
        var box = new Box2(first * tileSize, (last + Vector2i.One) * tileSize);
        AddQuad(_floors,
            Vector2.Transform(box.BottomLeft, transform), Vector2.Transform(box.BottomRight, transform),
            Vector2.Transform(box.TopRight, transform), Vector2.Transform(box.TopLeft, transform));
    }

    private bool AddOccluder(Box2 box, Matrix3x2 transform, Vector2 eye, float reach)
    {
        // Entity transforms are rigid. The transpose of the rotation puts the eye in the occluder's local frame.
        var relativeEye = eye - transform.Translation;
        var localEye = new Vector2(
            Vector2.Dot(relativeEye, new Vector2(transform.M11, transform.M12)),
            Vector2.Dot(relativeEye, new Vector2(transform.M21, transform.M22)));

        // The near faces hide source pixels before they can bleed across the FoV edge.
        var outside = ProjectEdge(box.TopLeft, box.TopRight, localEye.Y - box.Top, transform, eye, reach);
        outside |= ProjectEdge(box.TopRight, box.BottomRight, localEye.X - box.Right, transform, eye, reach);
        outside |= ProjectEdge(box.BottomRight, box.BottomLeft, box.Bottom - localEye.Y, transform, eye, reach);
        outside |= ProjectEdge(box.BottomLeft, box.TopLeft, box.Left - localEye.X, transform, eye, reach);
        return outside;
    }

    private bool ProjectEdge(Vector2 localA, Vector2 localB, float distance, Matrix3x2 transform, Vector2 eye, float reach)
    {
        if (distance <= 0f || localA == localB)
            return false;

        var a = Vector2.Transform(localA, transform);
        var b = Vector2.Transform(localB, transform);
        var projection = reach / distance;
        AddQuad(_occlusion, a, b, b + (b - eye) * projection, a + (a - eye) * projection);
        return true;
    }

    private static void AddQuad(List<Vector2> vertices, Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        vertices.Add(a);
        vertices.Add(b);
        vertices.Add(c);
        vertices.Add(a);
        vertices.Add(c);
        vertices.Add(d);
    }

    private static void DrawGeometry(DrawingHandleWorld handle, List<Vector2> vertices, Color color)
    {
        // The drawing handle builds colored vertices on the stack.
        const int batchSize = 768;
        var geometry = CollectionsMarshal.AsSpan(vertices);
        for (var start = 0; start < geometry.Length; start += batchSize)
        {
            handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList,
                geometry.Slice(start, Math.Min(batchSize, geometry.Length - start)), color);
        }
    }
}
