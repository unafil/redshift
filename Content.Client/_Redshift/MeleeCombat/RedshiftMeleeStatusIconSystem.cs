using Content.Shared._Redshift.MeleeCombat;
using Content.Shared.StatusIcon.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Redshift.MeleeCombat;

/// <summary>
/// Shows a fighter's melee openings over its head: exposed after a parry or a broken guard, vulnerable after falling
/// for a feint, and riposte ready.
/// </summary>
public sealed partial class RedshiftMeleeStatusIconSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private static readonly ProtoId<RedshiftMeleeIconPrototype> Exposed = "RedshiftMeleeIconExposed";
    private static readonly ProtoId<RedshiftMeleeIconPrototype> Vulnerable = "RedshiftMeleeIconVulnerable";
    private static readonly ProtoId<RedshiftMeleeIconPrototype> Riposte = "RedshiftMeleeIconRiposte";

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RedshiftMeleeStatusComponent, GetStatusIconsEvent>(OnStatusIcons);
        SubscribeLocalEvent<RedshiftMeleeCombatantComponent, GetStatusIconsEvent>(OnCombatantIcons);
    }

    private void OnStatusIcons(Entity<RedshiftMeleeStatusComponent> ent, ref GetStatusIconsEvent args)
    {
        if (Opening(ent.Comp) is { } icon)
            args.StatusIcons.Add(_prototypes.Index(icon));
    }

    private void OnCombatantIcons(Entity<RedshiftMeleeCombatantComponent> ent, ref GetStatusIconsEvent args)
    {
        if (_timing.CurTime >= ent.Comp.RiposteUntil)
            return;

        args.StatusIcons.Add(_prototypes.Index(Riposte));
    }

    private ProtoId<RedshiftMeleeIconPrototype>? Opening(RedshiftMeleeStatusComponent status)
    {
        var now = _timing.CurTime;
        if (now < status.ExposedUntil)
            return Exposed;

        if (now < status.VulnerableUntil)
            return Vulnerable;

        return null;
    }
}
