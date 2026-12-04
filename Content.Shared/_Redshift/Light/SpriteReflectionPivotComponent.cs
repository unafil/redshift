namespace Content.Shared._Redshift.Light;

/// <summary>
/// Overrides the view-relative distance from the entity origin to the sprite's floor contact.
/// </summary>
[RegisterComponent]
public sealed partial class SpriteReflectionPivotComponent : Component
{
    [DataField(required: true)]
    public float FootOffset;
}
