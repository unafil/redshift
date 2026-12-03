using Robust.Client.Graphics;

namespace Content.Client._Redshift.Light;

public sealed class SpriteReflectionSystem : EntitySystem
{
    [Dependency] private readonly IOverlayManager _overlays = default!;

    private SpriteReflectionOverlay _overlay = default!;

    public override void Initialize()
    {
        base.Initialize();
        _overlay = new SpriteReflectionOverlay();
        _overlays.AddOverlay(_overlay);
    }

    public override void Shutdown()
    {
        _overlays.RemoveOverlay(_overlay);
        _overlay.Dispose();
        base.Shutdown();
    }
}
