using System.Numerics;
using System.Runtime.InteropServices;
using Content.Client.Interactable.Components;
using Content.Client.Movement.Systems;
using Content.Shared._Redshift.Light;
using Content.Shared.Chat.TypingIndicator;
using Content.Shared.Conveyor;
using Content.Shared.Ghost;
using Content.Shared.Projectiles;
using Content.Shared.Stealth.Components;
using Content.Shared.SubFloor;
using Robust.Client.ComponentTrees;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Prototypes;
using static Robust.Client.GameObjects.SpriteComponent;
using SpriteDepth = Content.Shared.DrawDepth.DrawDepth;

namespace Content.Client._Redshift.Light;

/// <summary>
/// Selects world sprites that can be redrawn with their normal layer transforms.
/// </summary>
internal sealed class GroundEffectSpriteCasters(IEntityManager entities, IPrototypeManager prototypes) : IDisposable
{
    private static readonly ProtoId<ShaderPrototype> Shaded = "shaded";

    private readonly ContainerSystem _containers = entities.System<ContainerSystem>();
    private readonly SpriteSystem _sprites = entities.System<SpriteSystem>();
    private readonly SpriteTreeSystem _tree = entities.System<SpriteTreeSystem>();
    private readonly SharedTransformSystem _transforms = entities.System<SharedTransformSystem>();
    private readonly OccluderSystem _occluders = entities.System<OccluderSystem>();
    private readonly FloorOcclusionSystem _floorOcclusion = entities.System<FloorOcclusionSystem>();
    private readonly EntityQuery<SpriteReflectionPivotComponent> _pivotQuery = entities.GetEntityQuery<SpriteReflectionPivotComponent>();
    private readonly List<Caster> _casters = new();
    private readonly List<DisplacementHelper> _displacementHelpers = new();
    private readonly List<Reflection> _reflections = new();
    private readonly SpriteLayerDrawingHandle _handle = new(prototypes.Index(Shaded).Instance());

    public bool Collect(MapId map, Box2Rotated bounds)
    {
        _casters.Clear();
        _displacementHelpers.Clear();
        var query = this;
        _tree.QueryAabb(ref query, static (ref GroundEffectSpriteCasters query, in ComponentTreeEntry<SpriteComponent> entry) =>
        {
            query.CollectCaster(entry);
            return true;
        }, map, bounds);

        return _casters.Count > 0;
    }

    public void Draw(DrawingHandleWorld target, Matrix3x2 worldToMask, Angle eyeRotation)
    {
        _handle.Begin(target, worldToMask, Color.White);

        foreach (var caster in _casters)
        {
            var (position, rotation) = _transforms.GetWorldPositionRotation(caster.Transform);
            DrawCaster(caster, eyeRotation, rotation, position);
        }
    }

    public void DrawReflections(DrawingHandleWorld target, Matrix3x2 worldToTarget, IEye eye,
        Box2 surfaceBounds, SpriteReflectionContacts contacts, bool checkOcclusion)
    {
        const float compression = 0.78f;
        _reflections.Clear();
        var eyeRotation = Matrix3x2.CreateRotation((float) eye.Rotation);
        var inverseEyeRotation = Matrix3x2.CreateRotation(-(float) eye.Rotation);
        var flip = Matrix3x2.CreateScale(1f, -compression);
        var viewSurface = eyeRotation.TransformBox(surfaceBounds);

        foreach (var caster in _casters)
        {
            var (position, rotation) = _transforms.GetWorldPositionRotation(caster.Transform);
            var viewBounds = eyeRotation.TransformBox(_sprites.CalculateBounds(caster.Sprite, position, rotation, eye.Rotation));
            var viewY = Vector2.Transform(position, eyeRotation).Y;
            var depth = (SpriteDepth) caster.Sprite.Comp.DrawDepth;
            var hasOverride = _pivotQuery.TryComp(caster.Sprite.Owner, out var anchor);
            var fallback = viewY - (anchor?.FootOffset ?? (depth is SpriteDepth.Items or SpriteDepth.SmallObjects ? 0.14f : 0.31f));

            // Cull before recording any layers, allowing any pivot within the sprite or at the fallback.
            var bottomPivot = hasOverride ? fallback : Math.Min(viewBounds.Bottom, fallback);
            var topPivot = hasOverride ? fallback : Math.Max(viewBounds.Top, fallback);
            var potential = new Box2(viewBounds.Left, bottomPivot + (bottomPivot - viewBounds.Top) * compression,
                viewBounds.Right, topPivot + (topPivot - viewBounds.Bottom) * compression);

            if (!potential.Intersects(viewSurface))
                continue;

            // A reflection on the visible side of a wall must not reveal a hidden source sprite.
            if (checkOcclusion &&
                !_occluders.InRangeUnoccluded(eye.Position, new MapCoordinates(position, eye.Position.MapId),
                    OccluderSystem.MaxRaycastRange, ignoreTouching: false))
                continue;

            _reflections.Add(new Reflection(caster, position, rotation, viewY, fallback, hasOverride));
        }

        _reflections.Sort(static (a, b) =>
        {
            var first = a.Caster.Sprite.Comp;
            var second = b.Caster.Sprite.Comp;
            var order = first.DrawDepth.CompareTo(second.DrawDepth);
            if (order != 0)
                return order;

            order = first.RenderOrder.CompareTo(second.RenderOrder);
            if (order != 0)
                return order;

            order = b.ViewY.CompareTo(a.ViewY);
            return order != 0 ? order : a.Caster.Sprite.Owner.CompareTo(b.Caster.Sprite.Owner);
        });

        _handle.BeginReflection(target);
        foreach (var reflection in _reflections)
        {
            _handle.ClearReflection();
            DrawCaster(reflection.Caster, eye.Rotation, reflection.Rotation, reflection.Position);

            var contact = reflection.HasOverride
                ? reflection.Fallback
                : _handle.GetLowestContact(contacts, eyeRotation, reflection.Fallback);
            var mirror = eyeRotation * flip * Matrix3x2.CreateTranslation(0f, contact * (1f + compression)) * inverseEyeRotation;
            _handle.DrawReflection(mirror * worldToTarget);
        }
        _handle.ClearReflection();
    }

    private void DrawCaster(in Caster caster, Angle eyeRotation, Angle rotation, Vector2 position)
    {
        if (caster.HelperCount == 0)
        {
            _sprites.RenderSprite(caster.Sprite, _handle, eyeRotation, rotation, position);
            return;
        }

        var helpers = CollectionsMarshal.AsSpan(_displacementHelpers).Slice(caster.HelperStart, caster.HelperCount);
        try
        {
            // RenderSprite handles parameter uploads before calling the drawing handle.
            // Treat these helpers as shader draws so the overlay skips them.
            foreach (var helper in helpers)
            {
                helper.Layer.CopyToShaderParameters = null;
                helper.Layer.Shader = helper.DisplacementShader;
            }

            _sprites.RenderSprite(caster.Sprite, _handle, eyeRotation, rotation, position);
        }
        finally
        {
            foreach (var helper in helpers)
            {
                helper.Layer.Shader = null;
                helper.Layer.CopyToShaderParameters = helper.Parameters;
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
        if (!sprite.Visible || sprite.Color.A <= 0f)
            return false;

        if (!IsCasterDepth((SpriteDepth) sprite.DrawDepth))
            return false;

        var uid = entry.Uid;
        if (IsFloorDetail(uid) || IsTransient(uid) || HasWallOcclusion(uid) || IsConcealed(uid, entry.Transform))
            return false;

        // The ground passes redraw sprite layers without the hover outline or the waterline fade.
        // Other post shaders can change the sprite's visibility or shape.
        if (sprite.PostShader is { } shader && !_floorOcclusion.UsesShader(shader) &&
            !(entities.TryGetComponent(uid, out InteractionOutlineComponent? outline) && outline.UsesShader(shader)))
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

            // Powered visualizers can explicitly assign the stock "shaded" shader to ordinary layers.
            if (!_handle.CanDrawWithShader(layer.Shader))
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

    private readonly record struct Reflection(
        Caster Caster, Vector2 Position, Angle Rotation, float ViewY, float Fallback, bool HasOverride);

    private readonly record struct DisplacementHelper(
        Layer Layer, CopyToShaderParameters Parameters, ShaderInstance DisplacementShader);
}
