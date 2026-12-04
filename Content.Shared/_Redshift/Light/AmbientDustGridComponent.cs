using Robust.Shared.GameStates;

namespace Content.Shared._Redshift.Light;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class AmbientDustGridComponent : Component
{
    public const float SettledSeconds = 55f;

    [AutoNetworkedField]
    public TimeSpan CreatedAt;

    // Only room anchors are replicated. Null means occupied, and absence uses the grid's creation time.
    [AutoNetworkedField]
    public Dictionary<Vector2i, TimeSpan?> Vacancy = new();
}
