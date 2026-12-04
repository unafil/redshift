using Content.Shared.Doors.Components;
using Robust.Shared.Map.Components;

namespace Content.Shared._Redshift.Light;

/// <summary>
/// Finds small enclosed areas on one grid at a time. Doors remain boundaries when open.
/// The lowest tile coordinate identifies the same room from any seed tile.
/// </summary>
public sealed class DustRoomSearch(IEntityManager entities, SharedMapSystem maps)
{
    private const int MaxRoomTiles = 256;
    private static readonly Vector2i[] Neighbors = [new(1, 0), new(-1, 0), new(0, 1), new(0, -1)];
    private readonly Dictionary<Vector2i, TileKind> _kinds = new();
    private readonly Dictionary<Vector2i, Room?> _results = new();
    private readonly HashSet<Vector2i> _queued = new();
    private readonly List<Vector2i> _frontier = new();

    public void Reset()
    {
        _kinds.Clear();
        _results.Clear();
    }

    public Room? Find(Entity<MapGridComponent> grid, Vector2i seed)
    {
        if (_results.TryGetValue(seed, out var known))
            return known;

        if (GetKind(grid, seed) != TileKind.Floor)
            return null;

        _frontier.Clear();
        _queued.Clear();
        _frontier.Add(seed);
        _queued.Add(seed);
        var anchor = seed;
        var enclosed = true;
        for (var i = 0; i < _frontier.Count && enclosed; i++)
        {
            var tile = _frontier[i];
            if (tile.X < anchor.X || tile.X == anchor.X && tile.Y < anchor.Y)
                anchor = tile;

            foreach (var offset in Neighbors)
            {
                var neighbor = tile + offset;
                var kind = GetKind(grid, neighbor);
                if (kind == TileKind.Barrier)
                    continue;

                if (kind == TileKind.Open || _results.ContainsKey(neighbor))
                {
                    enclosed = false;
                    break;
                }

                if (!_queued.Add(neighbor))
                    continue;

                _frontier.Add(neighbor);
                if (_frontier.Count <= MaxRoomTiles)
                    continue;

                enclosed = false;
                break;
            }
        }

        Room? room = enclosed ? new Room(anchor, _frontier.ToArray()) : null;
        foreach (var tile in _frontier)
            _results[tile] = room;

        return room;
    }

    private TileKind GetKind(Entity<MapGridComponent> grid, Vector2i tile)
    {
        if (_kinds.TryGetValue(tile, out var cached))
            return cached;

        var anchored = maps.GetAnchoredEntitiesEnumerator(grid.Owner, grid, tile);
        while (anchored.MoveNext(out var uid))
        {
            if (entities.HasComponent<DoorComponent>(uid.Value) ||
                entities.TryGetComponent(uid.Value, out SpriteReflectionSurfaceComponent? surface) && surface.Glass ||
                entities.TryGetComponent(uid.Value, out OccluderComponent? occluder) && occluder.Enabled)
                return _kinds[tile] = TileKind.Barrier;
        }

        return _kinds[tile] = maps.TryGetTileRef(grid, grid, tile, out var tileRef) && !tileRef.Tile.IsEmpty
            ? TileKind.Floor
            : TileKind.Open;
    }

    public sealed record Room(Vector2i Anchor, Vector2i[] Tiles);

    private enum TileKind : byte
    {
        Floor,
        Barrier,
        Open,
    }
}
