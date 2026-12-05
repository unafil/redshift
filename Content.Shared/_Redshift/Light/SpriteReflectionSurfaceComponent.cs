namespace Content.Shared._Redshift.Light;

/// <summary>
/// Uses this entity's sprite alpha as the shape of a reflective surface.
/// </summary>
[RegisterComponent]
public sealed partial class SpriteReflectionSurfaceComponent : Component
{
    /// <summary>
    /// Drives the distortion from the first sprite layer's eight-frame water animation.
    /// </summary>
    [DataField]
    public bool AnimatedWater;

    [DataField]
    public bool Glass;
}
