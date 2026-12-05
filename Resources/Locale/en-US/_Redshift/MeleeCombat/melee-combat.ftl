redshift-melee-too-tired = Your stamina is too low.
redshift-melee-evaded = { CAPITALIZE(THE($target)) } dodges the attack!
redshift-melee-guard-broken-self = Your guard breaks!
redshift-melee-guard-broken = { CAPITALIZE(THE($target)) }'s guard breaks!
redshift-melee-interrupted-self = A hit stops your heavy attack!
redshift-melee-interrupted = A hit stops { THE($target) }'s heavy attack!
redshift-melee-parried = { CAPITALIZE(THE($target)) } parries { THE($attacker) }!
redshift-melee-deflected = { CAPITALIZE(THE($target)) } deflects { THE($attacker) }'s heavy attack!
redshift-melee-clash = { CAPITALIZE(THE($attacker)) } and { THE($target) } clash!
redshift-melee-clash-won = { CAPITALIZE(THE($winner)) } wins the clash against { THE($loser) }!
redshift-melee-feint-cooldown = You cannot feint again yet.
redshift-melee-feint-committed = Your attack is committed. You cannot feint now.
redshift-melee-feinted = { CAPITALIZE(THE($target)) } reacts to a feint from { THE($user) }!
redshift-melee-mode-single = This weapon has only one attack mode.
redshift-melee-mode-mid-windup = You cannot change the attack mode during a heavy attack.
redshift-melee-mode = { $mode }: { $description }
redshift-melee-mode-hud-caption = { $count ->
    [1] Attack mode
   *[other] Attack mode { $index }/{ $count }
}
redshift-melee-mode-hud-tooltip = { $mode }: { $description }
    Modes: { $modes }.
    { $count ->
        [1] This weapon has only one attack mode.
       *[other] Press { $key } or click here to change it.
    }
redshift-melee-mode-hud-unbound = (no key)
redshift-melee-mode-examine = Attack mode: [color=yellow]{ $mode }[/color]. { $description }{ $count ->
    [0] {""}
   *[other] {" "}Other modes: { $others }.
}

redshift-melee-mode-slash = Slash
redshift-melee-mode-slash-desc = Hits in a wider arc and deals more damage.
redshift-melee-mode-stab = Stab
redshift-melee-mode-stab-desc = Hits farther in a narrow line. Goes through some armor and winds up faster.
redshift-melee-mode-blunt = Strike
redshift-melee-mode-blunt-desc = Each hit also causes stamina damage.
redshift-melee-mode-sunder = Sunder
redshift-melee-mode-sunder-desc = Heavy attacks go through armor and drain guards fast. A guard cannot deflect them. Light attacks do not change.

ui-options-header-redshift-melee = Melee combat
ui-options-function-redshift-melee-guard = Guard (hold to guard, tap to parry, tap during a windup to feint)
ui-options-function-redshift-melee-dodge = Dodge (while you move)
ui-options-function-redshift-melee-cycle-mode = Change attack mode

guide-entry-redshift-melee-combat = Melee Combat
