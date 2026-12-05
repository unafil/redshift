using Robust.Shared.Configuration;

namespace Content.Shared._Redshift.CCVars;

[CVarDefs]
public static class RedshiftCCVars
{
    public static readonly CVarDef<bool> AmbientDust =
        CVarDef.Create("display.ambient_dust", true, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<bool> LightBloom =
        CVarDef.Create("display.light_bloom", true, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<bool> DebugRoomBoundaries =
        CVarDef.Create("display.debug_room_boundaries", false, CVar.CLIENTONLY);

    /// <summary>
    /// Enables contact shadows from world sprites.
    /// </summary>
    public static readonly CVarDef<bool> SpriteAmbientOcclusion =
        CVarDef.Create("display.sprite_ambient_occlusion", true, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<float> SpriteAmbientOcclusionOpacity =
        CVarDef.Create("display.sprite_ambient_occlusion_opacity", 1f, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Spacing between blur samples, in native sprite pixels.
    /// </summary>
    public static readonly CVarDef<float> SpriteAmbientOcclusionBlur =
        CVarDef.Create("display.sprite_ambient_occlusion_blur", 1f, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Downward displacement in native sprite pixels.
    /// </summary>
    public static readonly CVarDef<float> SpriteAmbientOcclusionOffset =
        CVarDef.Create("display.sprite_ambient_occlusion_offset", 2f, CVar.CLIENTONLY | CVar.ARCHIVE);
}
