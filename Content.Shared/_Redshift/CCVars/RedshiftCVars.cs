using Robust.Shared.Configuration;

namespace Content.Shared._Redshift.CCVars;

[CVarDefs]
public static class RedshiftCVars
{
    /// <summary>
    /// Enables contact shadows from world sprites.
    /// </summary>
    public static readonly CVarDef<bool> SpriteAmbientOcclusion =
        CVarDef.Create("graphics.sprite_ambient_occlusion", true, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<float> SpriteAmbientOcclusionOpacity =
        CVarDef.Create("graphics.sprite_ambient_occlusion_opacity", 2f / 3f, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Spacing between blur samples, in native sprite pixels.
    /// </summary>
    public static readonly CVarDef<float> SpriteAmbientOcclusionBlur =
        CVarDef.Create("graphics.sprite_ambient_occlusion_blur", 1f, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Downward displacement in native sprite pixels.
    /// </summary>
    public static readonly CVarDef<float> SpriteAmbientOcclusionOffset =
        CVarDef.Create("graphics.sprite_ambient_occlusion_offset", 2f, CVar.CLIENTONLY | CVar.ARCHIVE);
}
