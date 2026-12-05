using System.Numerics;
using Robust.Client.Graphics;

namespace Content.Client._Redshift.Light;

/// <summary>
/// Routes ordinary sprite layers through the shader and transform of an overlay pass.
/// </summary>
internal sealed class SpriteLayerDrawingHandle(ShaderInstance? defaultShader = null) : DrawingHandleWorld(Texture.White)
{
    private DrawingHandleWorld _target = default!;
    private Matrix3x2 _worldToTarget;
    private Matrix3x2 _transform;
    private ShaderInstance? _shader;
    private Color? _tint;
    private bool _emissiveOnly;
    private bool _recording;
    private readonly List<LayerDraw> _recorded = new();

    private readonly record struct LayerDraw(Texture Texture, Box2 Quad, Color Color, UIBox2? SubRegion, Matrix3x2 Transform);

    public void Begin(DrawingHandleWorld target, Matrix3x2 worldToTarget, Color? tint = null, bool emissiveOnly = false)
    {
        _target = target;
        _worldToTarget = worldToTarget;
        _shader = null;
        _tint = tint;
        _emissiveOnly = emissiveOnly;
        _recording = false;
    }

    public void BeginReflection(DrawingHandleWorld target)
    {
        Begin(target, Matrix3x2.Identity);
        _recording = true;
    }

    public float GetLowestContact(SpriteReflectionContacts contacts, Matrix3x2 worldToView, float fallback)
    {
        var lowest = float.PositiveInfinity;
        foreach (var draw in _recorded)
        {
            if (draw.SubRegion != null || !contacts.TryGetBounds(draw.Texture, out var bounds))
                continue;

            var quad = draw.Quad;
            var opaque = new Box2(quad.BottomLeft + bounds.BottomLeft * quad.Size,
                quad.BottomLeft + bounds.TopRight * quad.Size);
            lowest = Math.Min(lowest, (draw.Transform * worldToView).TransformBox(opaque).Bottom);
        }

        return float.IsPositiveInfinity(lowest) ? fallback : lowest;
    }

    public void DrawReflection(SpriteReflectionContacts contacts, Matrix3x2 worldToView, Matrix3x2 viewToTarget,
        float compression, float contact, bool useStrips)
    {
        var flip = Matrix3x2.CreateScale(1f, -compression);
        var viewToReflection = flip * Matrix3x2.CreateTranslation(0f, contact * (1f + compression)) * viewToTarget;
        foreach (var draw in _recorded)
        {
            var view = draw.Transform * worldToView;
            // Directional railing art normally draws upright. Tilted sprites retain the regular projection.
            if (useStrips && draw.SubRegion == null && MathF.Abs(view.M12) < 0.001f && view.M22 > 0f &&
                contacts.TryGetStrips(draw.Texture, out var strips) && strips != null)
            {
                foreach (var strip in strips)
                {
                    var pixels = draw.Texture.Size;
                    var quad = draw.Quad;
                    var left = quad.Left + quad.Width * strip.Left / pixels.X;
                    var right = quad.Left + quad.Width * strip.Right / pixels.X;
                    var floor = quad.Top - quad.Height * strip.Bottom / pixels.Y;
                    var stripContact = view.M22 * floor + view.M32;
                    var mirror = flip * Matrix3x2.CreateTranslation(0f, stripContact * (1f + compression));
                    _target.SetTransform(view * mirror * viewToTarget);
                    _target.DrawTextureRectRegion(draw.Texture, new Box2(left, quad.Bottom, right, quad.Top),
                        draw.Color, new UIBox2(strip.Left, 0, strip.Right, pixels.Y));
                }

                continue;
            }

            _target.SetTransform(view * viewToReflection);
            _target.DrawTextureRectRegion(draw.Texture, draw.Quad, draw.Color, draw.SubRegion);
        }
    }

    public void ClearReflection() => _recorded.Clear();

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

    public bool CanDrawWithShader(ShaderInstance? shader) => shader == null || shader == defaultShader;

    public override void DrawTextureRectRegion(Texture texture, Box2 quad, Color? modulate = null,
        UIBox2? subRegion = null)
    {
        if (!CanDrawWithShader(_shader))
            return;

        var color = modulate ?? Color.White;
        if (_emissiveOnly && color.A >= 0f)
            return;

        // The sprite renderer encodes unshaded layers with negative modulation.
        // Recover their color for reflection and emission captures. Surface masks skip them.
        if (color.A < 0f && (_tint == null || _emissiveOnly))
            color = new Color(new Vector4(-1f) - color.RGBA);

        if (color.A <= 0f)
            return;

        if (_tint is { } tint)
            color = _emissiveOnly ? color * tint : tint.WithAlpha(tint.A * color.A);

        if (_recording)
        {
            _recorded.Add(new LayerDraw(texture, quad, color, subRegion, _transform));
            return;
        }

        _target.SetTransform(_transform * _worldToTarget);
        _target.DrawTextureRectRegion(texture, quad, color, subRegion);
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
