using Robust.Shared.GameStates;

namespace Content.Shared._Redshift.Light;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class AmbientDustTopologyComponent : Component
{
    // Room boundaries must remain available when the client loses the corresponding entities to PVS.
    [AutoNetworkedField]
    public HashSet<Vector2i> Barriers = new();
}
