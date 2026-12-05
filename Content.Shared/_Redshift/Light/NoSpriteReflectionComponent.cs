namespace Content.Shared._Redshift.Light;

/// <summary>
/// Excludes sprites whose geometry has no suitable flat reflection projection.
/// </summary>
[RegisterComponent]
public sealed partial class NoSpriteReflectionComponent : Component;
