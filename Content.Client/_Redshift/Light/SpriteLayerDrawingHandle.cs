using System.Numerics;
using System.Runtime.InteropServices;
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
    private readonly List<DrawVertexUV2DColor> _reflectionVertices = new();
    private Texture? _reflectionTexture;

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
        _reflectionVertices.Clear();
        _reflectionTexture = null;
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

    public void DrawReflection(Matrix3x2 worldToView, Matrix3x2 viewToTarget,
        float compression, float contact, Matrix3x2? worldToVisibilityUv)
    {
        var flip = Matrix3x2.CreateScale(1f, -compression);
        var viewToReflection = flip * Matrix3x2.CreateTranslation(0f, contact * (1f + compression)) * viewToTarget;
        foreach (var draw in _recorded)
        {
            var localToTarget = draw.Transform * worldToView * viewToReflection;
            if (worldToVisibilityUv is { } visibility)
                AddMaskedReflection(draw, localToTarget, draw.Transform * visibility);
            else
            {
                _target.SetTransform(localToTarget);
                _target.DrawTextureRectRegion(draw.Texture, draw.Quad, draw.Color, draw.SubRegion);
            }
        }
    }

    private void AddMaskedReflection(in LayerDraw draw, Matrix3x2 localToTarget, Matrix3x2 localToVisibilityUv)
    {
        var texture = draw.Texture;
        var region = draw.SubRegion ?? UIBox2.FromDimensions(Vector2.Zero, texture.Size);
        if (texture is AtlasTexture atlas)
        {
            texture = atlas.SourceTexture;
            region = new UIBox2(region.TopLeft + atlas.SubRegion.TopLeft, region.BottomRight + atlas.SubRegion.TopLeft);
        }

        // Primitives bypass Clyde's sprite batching. Keep neighboring quads with the same atlas together.
        if (_reflectionTexture != texture || _reflectionVertices.Count >= 1536)
            FlushReflections();
        _reflectionTexture = texture;

        // UV2 always points to the original, unmirrored fragment's position in the visibility mask.
        var uvLeft = region.Left / texture.Width;
        var uvRight = region.Right / texture.Width;
        var uvTop = 1f - region.Top / texture.Height;
        var uvBottom = 1f - region.Bottom / texture.Height;
        var quad = draw.Quad;
        // Clyde's vertex shader converts modulation to linear for both sprite draws and primitives.
        var color = draw.Color;
        var bottomLeft = Vertex(quad.BottomLeft, new Vector2(uvLeft, uvBottom));
        var bottomRight = Vertex(quad.BottomRight, new Vector2(uvRight, uvBottom));
        var topLeft = Vertex(quad.TopLeft, new Vector2(uvLeft, uvTop));
        var topRight = Vertex(quad.TopRight, new Vector2(uvRight, uvTop));
        _reflectionVertices.Add(bottomLeft);
        _reflectionVertices.Add(bottomRight);
        _reflectionVertices.Add(topLeft);
        _reflectionVertices.Add(topLeft);
        _reflectionVertices.Add(bottomRight);
        _reflectionVertices.Add(topRight);

        DrawVertexUV2DColor Vertex(Vector2 position, Vector2 uv) =>
            new(Vector2.Transform(position, localToTarget), uv, color)
            {
                UV2 = Vector2.Transform(position, localToVisibilityUv),
            };
    }

    private void FlushReflections()
    {
        if (_reflectionTexture == null)
            return;

        _target.SetTransform(Matrix3x2.Identity);
        _target.DrawPrimitives(DrawPrimitiveTopology.TriangleList, _reflectionTexture, CollectionsMarshal.AsSpan(_reflectionVertices));
        _reflectionVertices.Clear();
        _reflectionTexture = null;
    }

    public void EndReflection()
    {
        FlushReflections();
        _recorded.Clear();
        _recording = false;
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
