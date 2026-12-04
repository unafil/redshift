using System.Numerics;
using Content.Shared._Redshift.Light;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.Server._Redshift.Light;

public sealed class AmbientRoomVacancySystem : EntitySystem
{
    [Dependency] private readonly SharedMapSystem _maps = default!;
    [Dependency] private readonly SharedTransformSystem _transforms = default!;
    [Dependency] private readonly IGameTiming _timing = default!;

    private readonly Dictionary<EntityUid, HashSet<Vector2i>> _occupants = new();
    private readonly HashSet<Vector2i> _occupiedRooms = new();
    private DustRoomSearch _rooms = default!;
    private TimeSpan _nextSample;

    public override void Initialize()
    {
        base.Initialize();
        _rooms = new DustRoomSearch(EntityManager, _maps);
        SubscribeLocalEvent<MapGridComponent, MapInitEvent>(OnGridInit);
    }

    private void OnGridInit(Entity<MapGridComponent> grid, ref MapInitEvent args)
    {
        var dust = EnsureComp<AmbientDustGridComponent>(grid);
        dust.CreatedAt = _timing.CurTime;
        Dirty(grid, dust);
    }

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        if (now < _nextSample)
            return;

        _nextSample = now + TimeSpan.FromSeconds(1);
        foreach (var tiles in _occupants.Values)
            tiles.Clear();

        var mobs = EntityQueryEnumerator<MobStateComponent, TransformComponent>();
        while (mobs.MoveNext(out _, out var mob, out var xform))
        {
            if (mob.CurrentState == MobState.Dead || xform.GridUid is not { } gridUid ||
                !TryComp(gridUid, out MapGridComponent? grid) || !HasComp<AmbientDustGridComponent>(gridUid))
                continue;

            var local = Vector2.Transform(_transforms.GetWorldPosition(xform), _transforms.GetInvWorldMatrix(gridUid));
            var tile = _maps.LocalToTile(gridUid, grid, new EntityCoordinates(gridUid, local));
            if (!_occupants.TryGetValue(gridUid, out var tiles))
            {
                tiles = new HashSet<Vector2i>();
                _occupants.Add(gridUid, tiles);
            }

            tiles.Add(tile);
        }

        foreach (var (grid, tiles) in _occupants)
        {
            if (tiles.Count == 0)
                _occupants.Remove(grid);
        }

        var grids = EntityQueryEnumerator<AmbientDustGridComponent, MapGridComponent>();
        while (grids.MoveNext(out var uid, out var dust, out var grid))
            UpdateVacancy((uid, grid), dust, now);
    }

    private void UpdateVacancy(Entity<MapGridComponent> grid, AmbientDustGridComponent dust, TimeSpan now)
    {
        _occupiedRooms.Clear();
        if (_occupants.TryGetValue(grid.Owner, out var tiles))
        {
            _rooms.Reset();
            foreach (var tile in tiles)
            {
                if (_rooms.Find(grid, tile) is { } room)
                    _occupiedRooms.Add(room.Anchor);
            }
        }

        var changed = false;
        foreach (var (anchor, vacantSince) in dust.Vacancy)
        {
            if (_occupiedRooms.Contains(anchor))
                continue;

            if (vacantSince == null)
            {
                dust.Vacancy[anchor] = now;
                changed = true;
            }
            else if ((now - vacantSince.Value).TotalSeconds >= AmbientDustGridComponent.SettledSeconds)
            {
                dust.Vacancy.Remove(anchor);
                changed = true;
            }
        }

        foreach (var anchor in _occupiedRooms)
        {
            if (dust.Vacancy.TryGetValue(anchor, out var vacantSince) && vacantSince == null)
                continue;

            dust.Vacancy[anchor] = null;
            changed = true;
        }

        if (changed)
            Dirty(grid, dust);
    }
}
