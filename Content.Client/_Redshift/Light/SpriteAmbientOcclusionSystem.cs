using Content.Shared._Redshift.CCVars;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;

namespace Content.Client._Redshift.Light;

public sealed class SpriteAmbientOcclusionSystem : EntitySystem
{
    [Dependency] private readonly IConfigurationManager _config = default!;
    [Dependency] private readonly IOverlayManager _overlays = default!;

    private SpriteAmbientOcclusionOverlay? _overlay;

    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_config, RedshiftCCVars.SpriteAmbientOcclusion, SetEnabled, true);
    }

    public override void Shutdown()
    {
        SetEnabled(false);
        base.Shutdown();
    }

    private void SetEnabled(bool enabled)
    {
        if (enabled == (_overlay != null))
            return;

        if (enabled)
        {
            _overlay = new SpriteAmbientOcclusionOverlay();
            _overlays.AddOverlay(_overlay);
        }
        else if (_overlay != null)
        {
            _overlays.RemoveOverlay(_overlay);
            _overlay.Dispose();
            _overlay = null;
        }
    }
}
