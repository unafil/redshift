using Content.Shared.Damage.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Wieldable.Components;

namespace Content.Shared._Redshift.MeleeCombat;

public sealed partial class RedshiftMeleeCombatSystem
{
    #region Guard

    /// <summary>The guard key: down raises guard, or feints during a windup; up lowers it.</summary>
    public void GuardKey(EntityUid uid, bool down)
    {
        if (!TryComp<RedshiftMeleeCombatantComponent>(uid, out var combatant))
            return;

        if (!down)
        {
            LowerGuard((uid, combatant));
            return;
        }

        if (combatant.WindupWeapon != null)
        {
            TryFeint((uid, combatant));
            return;
        }

        TryRaiseGuard((uid, combatant));
    }

    /// <summary>
    /// Raises guard, for a little stamina that a parry or deflection gives back. Raised fresh off cooldown with the
    /// stamina for it, it opens a parry window unless <paramref name="parry"/> is false (an NPC's reflex guard).
    /// </summary>
    public bool TryRaiseGuard(Entity<RedshiftMeleeCombatantComponent> ent, bool parry = true)
    {
        var (uid, combatant) = ent;
        if (combatant.Guarding || combatant.WindupWeapon != null || !CanFight(uid) || IsExposed(uid))
            return false;

        var now = _timing.CurTime;
        var weapon = GuardWeapon(uid);
        // A gun's stock blocks, but it's no fencing weapon.
        parry &= !HasComp<GunComponent>(weapon);
        combatant.GuardRaisedAt = now;
        Exert(combatant);
        Wind(uid, Stat(uid, weapon, RedshiftMeleeStat.GuardRaiseCost));
        if (parry && (now < combatant.ParryReadyAt || IsVulnerable(uid) ||
                      !HasStamina(uid, Stat(uid, weapon, RedshiftMeleeStat.ParryMinStamina))))
            NotReady(uid);
        else if (parry)
        {
            var window = Stat(uid, weapon, RedshiftMeleeStat.ParryWindow);
            combatant.ParryWindowEnd = now + TimeSpan.FromSeconds(MathF.Max(window, 0f));
            combatant.ParryReadyAt = now + Seconds(uid, weapon, RedshiftMeleeStat.ParryCooldown);
        }

        SetGuarding(ent, true);
        return true;
    }

    private EntityUid GuardWeapon(EntityUid uid)
    {
        if (_hands.TryGetActiveItem(uid, out var item) && HasComp<GunComponent>(item))
            return item.Value;

        return HeldWeapon(uid);
    }

    public void SetGuarding(Entity<RedshiftMeleeCombatantComponent> ent, bool guarding)
    {
        if (!guarding)
        {
            ent.Comp.ParryWindowEnd = TimeSpan.Zero;
            if (ent.Comp.Guarding)
            {
                ent.Comp.GuardLoweredAt = _timing.CurTime;
                Exert(ent.Comp);
            }
        }

        ent.Comp.Guarding = guarding;
        Dirty(ent);
        _movementSpeed.RefreshMovementSpeedModifiers(ent);
    }

    public void LowerGuard(EntityUid uid)
    {
        if (TryComp<RedshiftMeleeCombatantComponent>(uid, out var combatant))
            LowerGuard((uid, combatant));
    }

    private void LowerGuard(Entity<RedshiftMeleeCombatantComponent> ent)
    {
        if (ent.Comp.Guarding)
            SetGuarding(ent, false);
    }

    private void OnCombatantSpeed(Entity<RedshiftMeleeCombatantComponent> ent, ref RefreshMovementSpeedModifiersEvent args)
    {
        if (ent.Comp.Guarding)
        {
            var speed = Stat(ent, GuardWeapon(ent), RedshiftMeleeStat.GuardSpeed);
            args.ModifySpeed(speed, speed);
        }

        if (ent.Comp.WindupWeapon is { } weapon)
        {
            var speed = Stat(ent, weapon, RedshiftMeleeStat.WindupSpeed);
            args.ModifySpeed(speed, speed);
        }

        var winded = WindedSpeed(ent, ent.Comp);
        if (winded < 1f)
            args.ModifySpeed(winded, winded);
    }

    #endregion

    #region Defense

    /// <summary>
    /// Called by the melee system for each body a blow is about to land on. Returns true when the blow is stopped by an
    /// evasion, a guard, a parry, a deflection or a clash; false when it lands, after breaking whatever it broke on the
    /// way.
    /// </summary>
    public bool TryDefend(EntityUid attacker, EntityUid target, EntityUid weapon, MeleeWeaponComponent melee, bool heavy)
    {
        var damage = _melee.GetDamage(weapon, attacker, melee).GetTotal().Float();
        var mode = CurrentMode(attacker, weapon);

        if (!TryComp<RedshiftMeleeCombatantComponent>(target, out var defender))
        {
            Land(attacker, target, weapon, null, mode, damage, heavy);
            return false;
        }

        var now = _timing.CurTime;
        var defense = GuardWeapon(target);

        if (now < defender.EvadeUntil)
        {
            if (defender.EvadeRefund)
            {
                defender.EvadeRefund = false;
                Dirty(target, defender);
                _stamina.TakeStaminaDamage(target, -Stat(target, defense, RedshiftMeleeStat.DodgeEvadeRefund), visual: false);
            }

            // An evasion shows as the dodge's afterimage, so it strikes no sparks.
            _popup.PopupPredicted(Loc.GetString("redshift-melee-evaded", ("target", target)), target, attacker,
                PopupType.Small);
            return true;
        }

        // Brief all-around auto-defend after a parry or deflection against other attackers in 1vX fights.
        if (now < defender.AutoDefendUntil && attacker != defender.AutoDefendSource)
        {
            _audio.PlayPredicted(GuardSound, target, attacker);
            Effect(RedshiftMeleeEffect.Guarded, target, attacker, weapon, attacker);
            return true;
        }

        var arc = Stat(target, defense, RedshiftMeleeStat.GuardArc);

        // A heavy blow meeting a heavy under way crosses it.
        if (heavy && defender.WindupWeapon is { } windup && Faces(target, attacker, Stat(target, windup, RedshiftMeleeStat.GuardArc)) &&
            ClashReady(target, defender, windup))
        {
            Clash(attacker, weapon, (target, defender), windup);
            return true;
        }

        if (!defender.Guarding || IsExposed(target) || !Faces(target, attacker, arc))
        {
            Land(attacker, target, weapon, defender, mode, damage, heavy);
            return false;
        }

        var vulnerable = IsVulnerable(target);
        var riposte = TryComp<RedshiftMeleeCombatantComponent>(attacker, out var striker) && Riposting(striker);
        var deflect = false;
        if (!vulnerable && !riposte && now < defender.ParryWindowEnd)
        {
            if (!heavy)
            {
                Parry(attacker, weapon, (target, defender), defense);
                return true;
            }

            // A heavy blow is too much to throw back; a fresh guard turns it aside instead, unless it's a guard breaker.
            deflect = mode.Deflectable;
        }

        var cost = damage * Stat(target, defense, RedshiftMeleeStat.GuardStaminaRatio) * mode.GuardDrainMultiplier;
        if (defense == target || HasComp<GunComponent>(defense))
            cost *= Stat(target, defense, RedshiftMeleeStat.UnarmedGuardMultiplier);
        if (vulnerable)
            cost *= 2f;
        if (deflect)
            cost *= Stat(target, defense, RedshiftMeleeStat.DeflectGuardCost);
        else if (heavy)
            cost *= Stat(target, defense, RedshiftMeleeStat.HeavyGuardDrain);

        // A timed deflection always holds; its cost only winds the defender.
        if (deflect)
        {
            Wind(target, cost, attacker, weapon);
            Deflect(attacker, weapon, (target, defender), defense);
            return true;
        }

        if (!TryComp<StaminaComponent>(target, out var stamina) ||
            _stamina.TryTakeStamina(target, cost, stamina, attacker, weapon))
        {
            _audio.PlayPredicted(GuardSound, target, attacker);
            Effect(RedshiftMeleeEffect.Guarded, target, attacker, weapon, attacker);
            return true;
        }

        // The guard gives way: the blow lands and leaves the body open.
        Effect(RedshiftMeleeEffect.GuardBroken, target, attacker, weapon, attacker, Facing(target));
        SetGuarding((target, defender), false);
        Expose(target, defense, Seconds(target, defense, RedshiftMeleeStat.GuardBreakTime));
        _popup.PopupPredicted(Loc.GetString("redshift-melee-guard-broken-self"),
            Loc.GetString("redshift-melee-guard-broken", ("target", target)), target, attacker, PopupType.MediumCaution);
        Land(attacker, target, weapon, defender, mode, damage, heavy);
        return false;
    }

    /// <summary>A blow that lands breaks an early windup, staggers by its mode and flinches a gunner's aim.</summary>
    private void Land(EntityUid attacker, EntityUid target, EntityUid weapon, RedshiftMeleeCombatantComponent? defender,
        RedshiftMeleeModePrototype mode, float damage, bool heavy)
    {
        // Past the commit point the heavy keeps coming: the blow still hurts, but only an early read stops it.
        if (defender is { WindupWeapon: { } windup } && !Committed(target, defender, windup))
        {
            EndWindup((target, defender));
            Wind(target, Stat(target, windup, RedshiftMeleeStat.InterruptStamina), attacker, weapon);
            _popup.PopupPredicted(Loc.GetString("redshift-melee-interrupted-self"),
                Loc.GetString("redshift-melee-interrupted", ("target", target)), target, attacker, PopupType.SmallCaution);
        }

        if (mode.StaggerStamina > 0f && damage > 0f)
        {
            Wind(target, mode.StaggerStamina * damage, attacker, weapon);
        }

        // Landing a melee blow on someone holding a gun briefly staggers their shooting and kicks their aim.
        var held = GuardWeapon(target);
        if (attacker != target && held != target &&
            TryComp<GunComponent>(held, out var gun))
        {
            var flinch = Stat(attacker, weapon,
                heavy ? RedshiftMeleeStat.GunHeavyFlinchTime : RedshiftMeleeStat.GunLightFlinchTime);
            if (mode.StaggerStamina > 0f)
                flinch *= 1.35f;
            if (!HasComp<WieldableComponent>(held))
                flinch *= 0.5f;

            if (flinch > 0f)
            {
                var status = Status(target);
                var until = _timing.CurTime + TimeSpan.FromSeconds(flinch);
                if (until > status.ShootStaggerUntil)
                {
                    status.ShootStaggerUntil = until;
                    Dirty(target, status);
                }
            }

            _guns.AddMeleeSpread((held, gun), heavy ? 18f : 8f);
        }
    }

    /// <summary>
    /// A light blow met fresh: the attacker is thrown open, the defender catches its breath, and the defender's next
    /// light blow is a riposte.
    /// </summary>
    private void Parry(EntityUid attacker, EntityUid weapon, Entity<RedshiftMeleeCombatantComponent> defender, EntityUid defense)
    {
        Expose(attacker, weapon, Seconds(attacker, weapon, RedshiftMeleeStat.ExposedTime));
        LockAttacks(attacker, Seconds(defender, defense, RedshiftMeleeStat.ParryAttackLock));
        Wind(attacker, Stat(defender, defense, RedshiftMeleeStat.ParryAttackerStamina), defender, defense);
        _stamina.TakeStaminaDamage(defender, -(Stat(defender, defense, RedshiftMeleeStat.ParryStaminaRefund) +
                                               Stat(defender, defense, RedshiftMeleeStat.GuardRaiseCost)), visual: false);
        TurnAside(attacker, weapon, defender, defense, RedshiftMeleeEffect.Parried, "redshift-melee-parried");
    }

    /// <summary>
    /// A heavy blow turned aside by a fresh guard: the attacker staggers, the guard holds cheaply and gets back what
    /// raising it cost, and the defender's next light blow is a riposte.
    /// </summary>
    private void Deflect(EntityUid attacker, EntityUid weapon, Entity<RedshiftMeleeCombatantComponent> defender, EntityUid defense)
    {
        _stamina.TakeStaminaDamage(defender, -Stat(defender, defense, RedshiftMeleeStat.GuardRaiseCost), visual: false);
        LockAttacks(attacker, Seconds(defender, defense, RedshiftMeleeStat.DeflectAttackLock));
        Wind(attacker, Stat(defender, defense, RedshiftMeleeStat.DeflectAttackerStamina), defender, defense);
        TurnAside(attacker, weapon, defender, defense, RedshiftMeleeEffect.Deflected, "redshift-melee-deflected");
    }

    /// <summary>What a parry and a deflection share: the parry is spent, and a riposte and auto-defend open.</summary>
    private void TurnAside(EntityUid attacker, EntityUid weapon, Entity<RedshiftMeleeCombatantComponent> defender,
        EntityUid defense, RedshiftMeleeEffect kind, LocId popup)
    {
        var now = _timing.CurTime;
        defender.Comp.ParryWindowEnd = now;
        defender.Comp.ParryReadyAt = now + Seconds(defender, defense, RedshiftMeleeStat.ParryRecovery);
        defender.Comp.RiposteUntil = now + Seconds(defender, defense, RedshiftMeleeStat.RiposteTime);
        defender.Comp.AutoDefendUntil = now + Seconds(defender, defense, RedshiftMeleeStat.ParryAutoDefendTime);
        defender.Comp.AutoDefendSource = attacker;
        Dirty(defender);

        _audio.PlayPredicted(ParrySound, defender, attacker);
        _popup.PopupPredicted(Loc.GetString(popup, ("target", defender.Owner), ("attacker", attacker)),
            defender, attacker, PopupType.Medium);
        Effect(kind, defender, attacker, weapon, attacker);
    }

    /// <summary>
    /// A heavy blow meets a committed heavy and goes no further. The stronger by a clear margin knocks the other's
    /// weapon away; otherwise both reel.
    /// </summary>
    private void Clash(EntityUid attacker, EntityUid weapon, Entity<RedshiftMeleeCombatantComponent> defending, EntityUid defense)
    {
        var defender = defending.Owner;
        StopSwing(attacker);
        EndWindup(defending);

        var attack = ClashPower(attacker, weapon);
        var guard = ClashPower(defender, defense);
        _audio.PlayPredicted(ClashSound, defender, attacker);
        Effect(RedshiftMeleeEffect.Clashed, defender, attacker, weapon, attacker);

        // Each side has to beat the other by its own margin to disarm it.
        if (attack >= guard * Stat(attacker, weapon, RedshiftMeleeStat.ClashMargin))
        {
            Disarm(defender, defense, attacker);
            return;
        }

        if (guard >= attack * Stat(defender, defense, RedshiftMeleeStat.ClashMargin))
        {
            Disarm(attacker, weapon, defender);
            return;
        }

        foreach (var (body, held) in new[] { (attacker, weapon), (defender, defense) })
        {
            Wind(body, Stat(body, held, RedshiftMeleeStat.ClashDrawStamina));
            LockAttacks(body, Seconds(body, held, RedshiftMeleeStat.ClashAttackLock));
        }

        _popup.PopupPredicted(Loc.GetString("redshift-melee-clash", ("target", defender), ("attacker", attacker)),
            defender, attacker, PopupType.Medium);
    }

    private float ClashPower(EntityUid body, EntityUid weapon)
    {
        if (!TryComp<MeleeWeaponComponent>(weapon, out var melee))
            return 0f;

        var power = HeavyDamage(body, weapon, melee) * CurrentMode(body, weapon).ClashMultiplier;
        if (TryComp<WieldableComponent>(weapon, out var wieldable) && wieldable.Wielded)
            power *= Stat(body, weapon, RedshiftMeleeStat.ClashWieldedBonus);
        if (TryComp<StaminaComponent>(body, out var stamina) && stamina.CritThreshold > 0f)
            power *= 1f - 0.5f * Math.Clamp(stamina.StaminaDamage / stamina.CritThreshold, 0f, 1f);
        return power;
    }

    /// <summary>
    /// A weapon's damage as a heavy blow, whether or not its body is releasing one, so both sides of a clash weigh
    /// alike and the swinging side gets no free edge.
    /// </summary>
    private float HeavyDamage(EntityUid body, EntityUid weapon, MeleeWeaponComponent melee)
    {
        if (!TryComp<RedshiftMeleeCombatantComponent>(body, out var combatant))
            return _melee.GetDamage(weapon, body, melee).GetTotal().Float();

        var releasing = combatant.Releasing;
        combatant.Releasing = true;
        var damage = _melee.GetDamage(weapon, body, melee).GetTotal().Float();
        combatant.Releasing = releasing;
        return damage;
    }

    /// <summary>The loser of a clash: its weapon drops at its feet and it's left open.</summary>
    private void Disarm(EntityUid loser, EntityUid weapon, EntityUid winner)
    {
        Expose(loser, weapon, Seconds(loser, weapon, RedshiftMeleeStat.ExposedTime));
        _popup.PopupPredicted(Loc.GetString("redshift-melee-clash-won", ("winner", winner), ("loser", loser)),
            loser, winner, PopupType.MediumCaution);

        // Moving an item out of someone else's hand doesn't predict cleanly; the server does it.
        if (weapon != loser && _net.IsServer)
            _hands.TryDrop(loser, weapon, checkActionBlocker: false);
    }

    private void StopSwing(EntityUid attacker)
    {
        if (TryComp<RedshiftMeleeCombatantComponent>(attacker, out var striker))
            striker.SwingStopped = true;
    }

    /// <summary>
    /// Whether a clash stopped this fighter's swing since it began. Called by the melee system between the
    /// bodies a heavy blow sweeps, so a stopped blow hits none of the rest.
    /// </summary>
    public bool SwingStopped(EntityUid attacker)
    {
        return TryComp<RedshiftMeleeCombatantComponent>(attacker, out var striker) && striker.SwingStopped;
    }

    #endregion
}
