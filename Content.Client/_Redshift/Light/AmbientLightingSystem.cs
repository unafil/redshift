using Content.Shared._Redshift.CCVars;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;

namespace Content.Client._Redshift.Light;

public sealed class AmbientLightingSystem : EntitySystem
{
    [Dependency] private readonly IOverlayManager _overlays = default!;
    [Dependency] private readonly IConfigurationManager _config = default!;

    private AmbientLightingOverlay _overlay = default!;

    public override void Initialize()
    {
        base.Initialize();
        _overlay = new AmbientLightingOverlay();
        Subs.CVar(_config, RedshiftCCVars.AmbientDust, enabled => _overlay.DustEnabled = enabled, true);
        Subs.CVar(_config, RedshiftCCVars.LightBloom, enabled => _overlay.BloomEnabled = enabled, true);
        Subs.CVar(_config, RedshiftCCVars.DebugRoomBoundaries, enabled => _overlay.DebugRoomBoundaries = enabled, true);
        _overlays.AddOverlay(_overlay);
    }

    public override void Shutdown()
    {
        _overlays.RemoveOverlay(_overlay);
        _overlay.Dispose();
        base.Shutdown();
    }
}
