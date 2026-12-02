using System.Numerics;
using Robust.Client.Graphics;

namespace Content.Client._Redshift.Light;

/// <summary>
/// Projects the engine's sprite-layer draws into a screen-space mask.
/// </summary>
internal sealed class SpriteAmbientOcclusionDrawingHandle() : DrawingHandleWorld(Texture.White)
{
    private DrawingHandleWorld _target = default!;
    private Matrix3x2 _worldToMask;
    private Matrix3x2 _transform;
    private ShaderInstance? _shader;

    public void BeginMask(DrawingHandleWorld target, Matrix3x2 worldToMask)
    {
        _target = target;
        _worldToMask = worldToMask;
        _shader = null;
    }

    public override void SetTransform(in Matrix3x2 matrix)
    {
        _transform = matrix;
    }

    public override Matrix3x2 GetTransform() => _transform;

    public override void UseShader(ShaderInstance? shader)
    {
        _shader = shader;
    }

    public override ShaderInstance? GetShader() => _shader;

    public override void DrawTextureRectRegion(Texture texture, Box2 quad, Color? modulate = null,
        UIBox2? subRegion = null)
    {
        var alpha = modulate?.A ?? 1f;
        // The sprite renderer encodes its unshaded layers with negative modulation.
        if (_shader != null || alpha <= 0f)
            return;

        _target.SetTransform(_transform * _worldToMask);
        _target.DrawTextureRectRegion(texture, quad, Color.White.WithAlpha(alpha), subRegion);
    }

    // SpriteSystem.RenderSprite only draws axis-aligned texture quads with a layer transform.
    public override void DrawTextureRectRegion(Texture texture, in Box2Rotated quad, Color? modulate = null,
        UIBox2? subRegion = null) => throw new NotSupportedException();

    public override void DrawRect(Box2 rect, Color color, bool filled = true) => throw new NotSupportedException();
    public override void DrawRect(in Box2Rotated rect, Color color, bool filled = true) => throw new NotSupportedException();
    public override void DrawCircle(Vector2 position, float radius, Color color, bool filled = true) => throw new NotSupportedException();
    public override void DrawLine(Vector2 from, Vector2 to, Color color) => throw new NotSupportedException();
    public override void RenderInRenderTarget(IRenderTarget target, Action draw, Color? clear) => throw new NotSupportedException();

    public override void DrawPrimitives(DrawPrimitiveTopology topology, Texture texture,
        ReadOnlySpan<DrawVertexUV2DColor> vertices) => throw new NotSupportedException();

    public override void DrawPrimitives(DrawPrimitiveTopology topology, Texture texture, ReadOnlySpan<ushort> indices,
        ReadOnlySpan<DrawVertexUV2DColor> vertices) => throw new NotSupportedException();
}
