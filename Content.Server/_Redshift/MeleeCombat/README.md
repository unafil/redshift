# Redshift melee combat

The shared combat system handles guard, parry, dodge, stamina, heavy windups and attack modes. Humanoid species opt in through `RedshiftMeleeCombatant`. The server's NPC guard system reacts to visible windups and repeated light hits.

The default bindings are Space for guard, Alt+C while moving for dodge, and Insert for attack mode. Use the secondary attack button to wind up a heavy with a melee weapon. The existing unarmed disarm and gun alt-fire paths still use their own inputs.

Tuning lives in `Resources/Prototypes/_Redshift/MeleeCombat`. A weapon can define explicit modes with `RedshiftMeleeModes` or adjust combat stats with `RedshiftMeleeStatModifiers`. Both the weapon and user can handle `RedshiftMeleeStatEvent`. Armor penetration reduces the damage absorbed by worn armor, including when the game resolves limb damage.

The client handles heavy input and displays the telegraphs, attack mode and status icons. Shared melee validation checks the completed windup, facing and attack geometry before applying damage.

Ported from [Wolfgate PR 961](https://github.com/VanguardControl/Wolfgate/pull/961), which credits Azure Peak's combat design as inspiration. The ranged energy-shield system and Wolfmed wound rules belong to the Wolfgate codebase.
