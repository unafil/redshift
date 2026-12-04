using System.Numerics;
using Content.Shared._Redshift.Light;
using Content.Shared.Doors.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Client._Redshift.Light;

/// <summary>
/// Estimates room boundaries from the current client grid and tracks activity while rooms are in view.
/// A doorway is a room boundary even when its door is open.
/// </summary>
internal sealed class RoomDust(IEntityManager entities)
{
    private static readonly Vector2i[] Neighbors = [new(1, 0), new(-1, 0), new(0, 1), new(0, -1)];
    private const int MaxRoomTiles = 256;
    private readonly SharedMapSystem _maps = entities.System<SharedMapSystem>();
    private readonly SharedTransformSystem _transforms = entities.System<SharedTransformSystem>();
    private readonly IMapManager _mapManager = IoCManager.Resolve<IMapManager>();
    private readonly Dictionary<(EntityUid Grid, Vector2i Anchor), RoomActivity> _activity = new();
    private readonly HashSet<(EntityUid Grid, Vector2i Tile)> _occupied = new();
    private readonly Dictionary<Vector2i, TileKind> _tileKinds = new();
    private readonly HashSet<Vector2i> _visited = new();
    private readonly List<Vector2i> _room = new();
    private readonly List<DustRoom> _rooms = new();
    private List<Entity<MapGridComponent>> _grids = new();
    private MapId _mapId;
    private TimeSpan _nextRefresh;

    public IReadOnlyList<DustRoom> GetRooms(MapId mapId, Box2 bounds, TimeSpan now)
    {
        if (mapId == _mapId && now < _nextRefresh)
            return _rooms;

        if (mapId != _mapId)
            _activity.Clear();

        _mapId = mapId;
        _nextRefresh = now + TimeSpan.FromSeconds(0.8);
        _rooms.Clear();
        if (bounds.Width > 65f || bounds.Height > 65f)
            return _rooms;

        CollectOccupants(mapId);
        _grids.Clear();
        _mapManager.FindGridsIntersecting(mapId, bounds, ref _grids, includeMap: true);

        foreach (var grid in _grids)
        {
            _tileKinds.Clear();
            _visited.Clear();
            var searchBounds = _transforms.GetInvWorldMatrix(grid.Owner).TransformBox(bounds.Enlarged(10f));
            var tiles = _maps.GetTilesEnumerator(grid.Owner, grid, bounds);
            while (tiles.MoveNext(out var tile))
            {
                var seed = tile.GridIndices;
                if (_visited.Contains(seed) || GetTileKind(grid, seed) != TileKind.Floor)
                    continue;

                FindRoom(grid, seed, searchBounds, now);
            }
        }

        foreach (var (key, value) in _activity)
        {
            if (now - value.LastSeen > TimeSpan.FromMinutes(5))
                _activity.Remove(key);
        }

        return _rooms;
    }

    private void CollectOccupants(MapId mapId)
    {
        _occupied.Clear();
        var occupants = entities.EntityQueryEnumerator<MobStateComponent, TransformComponent>();
        while (occupants.MoveNext(out _, out var mob, out var xform))
        {
            if (mob.CurrentState == MobState.Dead || xform.MapID != mapId || xform.GridUid is not { } gridUid ||
                !entities.TryGetComponent(gridUid, out MapGridComponent? grid))
                continue;

            var world = _transforms.GetWorldPosition(xform);
            var local = Vector2.Transform(world, _transforms.GetInvWorldMatrix(gridUid));
            var tile = _maps.LocalToTile(gridUid, grid, new EntityCoordinates(gridUid, local));
            _occupied.Add((gridUid, tile));
        }
    }

    private void FindRoom(Entity<MapGridComponent> grid, Vector2i seed, Box2 searchBounds, TimeSpan now)
    {
        var enclosed = true;
        var occupied = false;
        var anchor = seed;
        var tileSize = grid.Comp.TileSize;
        _room.Clear();
        _room.Add(seed);
        _visited.Add(seed);

        for (var i = 0; i < _room.Count; i++)
        {
            var tile = _room[i];
            occupied |= _occupied.Contains((grid.Owner, tile));
            if (tile.X < anchor.X || tile.X == anchor.X && tile.Y < anchor.Y)
                anchor = tile;

            foreach (var offset in Neighbors)
            {
                var neighbor = tile + offset;
                if (_visited.Contains(neighbor))
                    continue;

                var kind = GetTileKind(grid, neighbor);
                if (kind == TileKind.Wall)
                    continue;

                var center = (Vector2) neighbor * tileSize + new Vector2(tileSize / 2);
                if (kind == TileKind.Vacuum || !searchBounds.Contains(center))
                {
                    enclosed = false;
                    continue;
                }

                _visited.Add(neighbor);
                _room.Add(neighbor);
            }
        }

        if (!enclosed || _room.Count > MaxRoomTiles)
            return;

        var key = (grid.Owner, anchor);
        if (!_activity.TryGetValue(key, out var activity))
            activity = new RoomActivity(now, 0f, 0f);

        // The client only knows about occupants while this room is being observed.
        var elapsed = Math.Clamp((float) (now - activity.LastSeen).TotalSeconds, 0f, 1.5f);
        var idle = occupied ? 0f : Math.Min(activity.IdleSeconds + elapsed, 60f);
        var target = Math.Clamp((idle - 12f) / 48f, 0f, 1f);
        var density = activity.Density + (target - activity.Density) * (1f - MathF.Exp(-elapsed / 6f));
        _activity[key] = new RoomActivity(now, idle, density);
        _rooms.Add(new DustRoom(grid.Owner, tileSize, _room.ToArray(), 0.25f + density * 0.75f));
    }

    private TileKind GetTileKind(Entity<MapGridComponent> grid, Vector2i index)
    {
        if (_tileKinds.TryGetValue(index, out var kind))
            return kind;

        var anchored = _maps.GetAnchoredEntitiesEnumerator(grid.Owner, grid, index);
        while (anchored.MoveNext(out var uid))
        {
            if (entities.HasComponent<DoorComponent>(uid.Value) ||
                entities.TryGetComponent(uid.Value, out SpriteReflectionSurfaceComponent? glass) && glass.Glass ||
                entities.TryGetComponent(uid.Value, out OccluderComponent? occluder) && occluder.Enabled)
            {
                return _tileKinds[index] = TileKind.Wall;
            }
        }

        kind = _maps.TryGetTileRef(grid, grid, index, out var tile) && !tile.Tile.IsEmpty
            ? TileKind.Floor
            : TileKind.Vacuum;
        return _tileKinds[index] = kind;
    }

    private enum TileKind : byte
    {
        Floor,
        Wall,
        Vacuum,
    }

    private readonly record struct RoomActivity(TimeSpan LastSeen, float IdleSeconds, float Density);
    public readonly record struct DustRoom(EntityUid Grid, float TileSize, Vector2i[] Tiles, float Density);
}
