using System.Numerics;
using Content.Shared.Chat.TypingIndicator;
using Content.Shared.Conveyor;
using Content.Shared.Ghost;
using Content.Shared.Projectiles;
using Content.Shared.Stealth.Components;
using Content.Shared.SubFloor;
using Robust.Client.ComponentTrees;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using SpriteDepth = Content.Shared.DrawDepth.DrawDepth;

namespace Content.Client._Redshift.Light;

/// <summary>
/// Selects world sprites that can be rendered into the AO mask with their normal layer transforms.
/// </summary>
internal sealed class SpriteAmbientOcclusionCasters(IEntityManager entities) : IDisposable
{
    private readonly ContainerSystem _containers = entities.System<ContainerSystem>();
    private readonly SpriteSystem _sprites = entities.System<SpriteSystem>();
    private readonly SpriteTreeSystem _tree = entities.System<SpriteTreeSystem>();
    private readonly SharedTransformSystem _transforms = entities.System<SharedTransformSystem>();
    private readonly List<Entity<SpriteComponent, TransformComponent>> _casters = new();
    private readonly SpriteAmbientOcclusionDrawingHandle _handle = new();

    public bool Collect(MapId map, Box2Rotated bounds)
    {
        _casters.Clear();
        var query = this;
        _tree.QueryAabb(ref query, static (ref SpriteAmbientOcclusionCasters query, in ComponentTreeEntry<SpriteComponent> entry) =>
        {
            if (query.CastsShadow(entry))
                query._casters.Add((entry.Uid, entry.Component, entry.Transform));
            return true;
        }, map, bounds);

        return _casters.Count > 0;
    }

    public void Draw(DrawingHandleWorld target, Matrix3x2 worldToMask, Angle eyeRotation)
    {
        _handle.BeginMask(target, worldToMask);

        foreach (var (uid, sprite, transform) in _casters)
        {
            var (position, rotation) = _transforms.GetWorldPositionRotation(transform);
            _sprites.RenderSprite((uid, sprite), _handle, eyeRotation, rotation, position);
        }
    }

    private bool CastsShadow(in ComponentTreeEntry<SpriteComponent> entry)
    {
        var sprite = entry.Component;
        if (!sprite.Visible || sprite.Color.A <= 0f || sprite.PostShader != null)
            return false;

        if (!IsCasterDepth((SpriteDepth) sprite.DrawDepth))
            return false;

        var uid = entry.Uid;
        if (IsFloorDetail(uid) || IsTransient(uid) || HasWallOcclusion(uid) || IsConcealed(uid, entry.Transform))
            return false;

        return HasUsableLayers((uid, sprite));
    }

    private static bool IsCasterDepth(SpriteDepth depth)
    {
        return depth is >= SpriteDepth.HighFloorObjects and <= SpriteDepth.Overdoors
            and not (SpriteDepth.Walls or SpriteDepth.WallTops or SpriteDepth.WallMountedItems
                or SpriteDepth.BelowMobs or SpriteDepth.OverMobs);
    }

    private bool IsFloorDetail(EntityUid uid) =>
        entities.HasComponent<ConveyorComponent>(uid) || entities.HasComponent<SubFloorHideComponent>(uid);

    private bool IsTransient(EntityUid uid) =>
        entities.HasComponent<GhostComponent>(uid) || entities.HasComponent<ProjectileComponent>(uid);

    private bool HasWallOcclusion(EntityUid uid) =>
        entities.TryGetComponent(uid, out OccluderComponent? occluder) && occluder.Enabled;

    private bool IsConcealed(EntityUid uid, TransformComponent transform)
    {
        if (entities.TryGetComponent(uid, out StealthComponent? stealth) && stealth.Enabled)
            return true;

        return _containers.IsEntityOrParentInContainer(uid, xform: transform);
    }

    private bool HasUsableLayers(Entity<SpriteComponent?> sprite)
    {
        var hasSilhouette = false;
        for (var i = 0; _sprites.TryGetLayer(sprite, i, out var layer, logMissing: false); i++)
        {
            if (!layer.Visible || layer.Blank)
                continue;

            // RenderSprite updates shader parameters before it reaches the drawing handle.
            if (layer.CopyToShaderParameters != null)
                return false;

            if (layer.Shader != null)
            {
                // The world renderer uses these stencil layers to clip clothing. The mask handle
                // skips them, leaving the ordinary body layers to cast the shadow.
                if (layer.ShaderPrototype?.Id is "StencilClear" or "StencilMask" or "StencilDraw" or "StencilEqualDraw")
                    continue;

                // The mask handle skips this draw. The body should still cast while the bubble is visible.
                if (_sprites.LayerMapTryGet(sprite, TypingIndicatorLayers.Base, out var typingLayer, false) &&
                    i == typingLayer)
                {
                    continue;
                }

                return false;
            }

            hasSilhouette |= layer.Color.A > 0f;
        }

        return hasSilhouette;
    }

    public void Dispose() => _handle.Dispose();
}
