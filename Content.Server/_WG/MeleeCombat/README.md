# Wolfgate melee combat

The shared combat system handles guard, parry, dodge, stamina, heavy windups and attack modes. Humanoid species opt in through `WGMeleeCombatant`. The server's NPC guard system reacts to visible windups and repeated light hits.

The Redshift port binds Space for guard, Alt+C while moving for dodge, and Insert for attack mode. Use the secondary attack button to wind up a heavy with a melee weapon. The existing unarmed disarm and gun alt-fire paths still use their own inputs.

Tuning lives in `Resources/Prototypes/_WG/MeleeCombat`. A weapon can define explicit modes with `WGMeleeModes` or adjust combat stats with `WGMeleeStatModifiers`. Both the weapon and user can handle `WGMeleeStatEvent`. Redshift passes armor penetration through its body and limb damage APIs.

Light swings spend stamina according to body damage, excluding Structural damage. Repeated swings add a surcharge until the chain resets. A held guard pays a fraction of the base swing cost. Blunt hits can exhaust an active fighter and can knock down an exposed fighter or an idle target.

The client handles heavy input and displays the telegraphs, attack mode and status icons. Shared melee validation checks the completed windup, facing and attack geometry before applying damage.

Ported from [Wolfgate PR 961](https://github.com/VanguardControl/Wolfgate/pull/961), which credits Azure Peak's combat design as inspiration. The source PR also includes an energy-shield overhaul and uses Wolfmed wound rules. The Redshift port covers the melee module and uses Redshift's medical system.
