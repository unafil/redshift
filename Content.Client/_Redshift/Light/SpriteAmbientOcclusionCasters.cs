using System.Numerics;
using System.Runtime.InteropServices;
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
using static Robust.Client.GameObjects.SpriteComponent;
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
    private readonly List<Caster> _casters = new();
    private readonly List<DisplacementHelper> _displacementHelpers = new();
    private readonly SpriteAmbientOcclusionDrawingHandle _handle = new();

    public bool Collect(MapId map, Box2Rotated bounds)
    {
        _casters.Clear();
        _displacementHelpers.Clear();
        var query = this;
        _tree.QueryAabb(ref query, static (ref SpriteAmbientOcclusionCasters query, in ComponentTreeEntry<SpriteComponent> entry) =>
        {
            query.CollectCaster(entry);
            return true;
        }, map, bounds);

        return _casters.Count > 0;
    }

    public void Draw(DrawingHandleWorld target, Matrix3x2 worldToMask, Angle eyeRotation)
    {
        _handle.BeginMask(target, worldToMask);

        var helpers = CollectionsMarshal.AsSpan(_displacementHelpers);
        foreach (var (sprite, transform, helperStart, helperCount) in _casters)
        {
            var (position, rotation) = _transforms.GetWorldPositionRotation(transform);
            if (helperCount == 0)
            {
                _sprites.RenderSprite(sprite, _handle, eyeRotation, rotation, position);
                continue;
            }

            var spriteHelpers = helpers.Slice(helperStart, helperCount);
            try
            {
                // RenderSprite handles parameter uploads before calling the drawing handle.
                // Treat these helpers as shader draws so the mask handle skips them.
                foreach (var helper in spriteHelpers)
                {
                    helper.Layer.CopyToShaderParameters = null;
                    helper.Layer.Shader = helper.DisplacementShader;
                }

                _sprites.RenderSprite(sprite, _handle, eyeRotation, rotation, position);
            }
            finally
            {
                foreach (var helper in spriteHelpers)
                {
                    helper.Layer.Shader = null;
                    helper.Layer.CopyToShaderParameters = helper.Parameters;
                }
            }
        }
    }

    private void CollectCaster(in ComponentTreeEntry<SpriteComponent> entry)
    {
        var helperStart = _displacementHelpers.Count;
        if (CastsShadow(entry))
        {
            _casters.Add(new Caster((entry.Uid, entry.Component), entry.Transform, helperStart,
                _displacementHelpers.Count - helperStart));
        }
        else
        {
            _displacementHelpers.RemoveRange(helperStart, _displacementHelpers.Count - helperStart);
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

            if (layer.CopyToShaderParameters is { } parameters)
            {
                if (!TryCollectDisplacementHelper(sprite, layer, parameters))
                    return false;

                continue;
            }

            if (layer.Shader != null)
            {
                // Skip clothing stencils and displaced layers while keeping the ordinary body silhouette.
                if (layer.ShaderPrototype?.Id is "StencilClear" or "StencilMask" or "StencilDraw" or "StencilEqualDraw" or "DisplacedDraw")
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

    private bool TryCollectDisplacementHelper(Entity<SpriteComponent?> sprite, Layer layer, CopyToShaderParameters parameters)
    {
        if (layer.ShaderPrototype != null || layer.Shader != null ||
            parameters is not { LayerKey: string key, ParameterTexture: "displacementMap", ParameterUV: "displacementUV" } ||
            !_sprites.TryGetLayer(sprite, key, out var target, logMissing: false) ||
            target.ShaderPrototype?.Id != "DisplacedDraw" ||
            target.Shader is not { } shader)
        {
            return false;
        }

        _displacementHelpers.Add(new DisplacementHelper(layer, parameters, shader));
        return true;
    }

    public void Dispose() => _handle.Dispose();

    private readonly record struct Caster(
        Entity<SpriteComponent> Sprite, TransformComponent Transform, int HelperStart, int HelperCount);

    private readonly record struct DisplacementHelper(
        Layer Layer, CopyToShaderParameters Parameters, ShaderInstance DisplacementShader);
}
