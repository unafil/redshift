using Content.Shared._Redshift.Light;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Client._Redshift.Light;

internal sealed class RoomDust(IEntityManager entities)
{
    private readonly SharedMapSystem _maps = entities.System<SharedMapSystem>();
    private readonly IMapManager _mapManager = IoCManager.Resolve<IMapManager>();
    private readonly DustRoomSearch _search = new(entities.System<SharedMapSystem>());
    private readonly Dictionary<(EntityUid Grid, Vector2i Anchor), Fade> _fades = new();
    private readonly HashSet<Vector2i> _seen = new();
    private readonly List<DustRoom> _rooms = new();
    private readonly List<(EntityUid Grid, float TileSize, DustRoomSearch.Room Room)> _layout = new();
    private List<Entity<MapGridComponent>> _grids = new();
    private MapId _mapId;
    private TimeSpan _nextRefresh;

    public IReadOnlyList<DustRoom> GetRooms(MapId mapId, Box2 bounds, TimeSpan now)
    {
        if (mapId != _mapId || now >= _nextRefresh)
            RefreshLayout(mapId, bounds, now);

        _rooms.Clear();
        foreach (var (grid, tileSize, room) in _layout)
        {
            if (!entities.TryGetComponent(grid, out AmbientDustGridComponent? dust))
                continue;

            var since = dust.Vacancy.GetValueOrDefault(room.Anchor, dust.CreatedAt);
            var target = since == null
                ? 0f
                : (float) Math.Clamp((now - since.Value).TotalSeconds / AmbientDustGridComponent.SettledSeconds, 0.0, 1.0);
            var key = (grid, room.Anchor);
            var density = target;
            if (_fades.TryGetValue(key, out var fade))
            {
                var seconds = Math.Max(0f, (float) (now - fade.LastSeen).TotalSeconds);
                density = target + (fade.Density - target) * MathF.Exp(-seconds / 2.5f);
            }

            _fades[key] = new Fade(density, now);
            _rooms.Add(new DustRoom(grid, tileSize, room.Tiles, 0.18f + density * 0.82f, since == null));
        }

        return _rooms;
    }

    private void RefreshLayout(MapId mapId, Box2 bounds, TimeSpan now)
    {
        if (mapId != _mapId)
            _fades.Clear();

        _mapId = mapId;
        _nextRefresh = now + TimeSpan.FromSeconds(0.65);
        _layout.Clear();
        if (bounds.Width > 65f || bounds.Height > 65f)
            return;

        // Discover rooms early so panning a viewport edge into one does not reveal it mid-frame.
        bounds = bounds.Enlarged(3f);
        _grids.Clear();
        _mapManager.FindGridsIntersecting(mapId, bounds, ref _grids, includeMap: true);
        foreach (var grid in _grids)
        {
            if (!entities.TryGetComponent(grid.Owner, out AmbientDustTopologyComponent? topology))
                continue;

            _search.Reset(topology.Barriers);
            _seen.Clear();
            var tiles = _maps.GetTilesEnumerator(grid.Owner, grid, bounds);
            while (tiles.MoveNext(out var tile))
            {
                if (_search.Find(grid, tile.GridIndices) is not { } room || !_seen.Add(room.Anchor))
                    continue;

                _layout.Add((grid.Owner, grid.Comp.TileSize, room));
            }
        }

        foreach (var (key, fade) in _fades)
        {
            if (now - fade.LastSeen > TimeSpan.FromMinutes(2))
                _fades.Remove(key);
        }
    }

    private readonly record struct Fade(float Density, TimeSpan LastSeen);
    public readonly record struct DustRoom(EntityUid Grid, float TileSize, Vector2i[] Tiles, float Density, bool Occupied);
}
