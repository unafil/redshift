using Content.Client._Redshift.MeleeCombat;
using Content.IntegrationTests.Pair;
using Content.Shared._Redshift.MeleeCombat;
using Content.Shared.CombatMode;
using Content.Shared.Hands.EntitySystems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Redshift.MeleeCombat;

/// <summary>The attack mode panel shows the held weapon's mode in combat mode, and a click on it cycles the mode.</summary>
[TestFixture]
[TestOf(typeof(RedshiftMeleeModeHudSystem))]
public sealed class RedshiftMeleeModeHudTest
{
    [Test]
    public async Task PanelShowsAndCyclesTheHeldWeaponsMode()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var client = pair.Client;
        var map = await pair.CreateTestMap();
        EntityUid body = default, knife = default;

        await server.WaitPost(() =>
        {
            body = server.EntMan.SpawnEntity("MobHuman", map.GridCoords);
            server.PlayerMan.SetAttachedEntity(pair.Player!, body);
            knife = server.EntMan.SpawnEntity("CombatKnife", map.GridCoords);
            Assert.That(server.System<SharedHandsSystem>().TryPickup(body, knife, checkActionBlocker: false, animate: false));
        });
        await pair.RunTicksSync(pair.SecondsToTicks(1f));

        var hud = client.System<RedshiftMeleeModeHudSystem>();
        await client.WaitAssertion(() => Assert.That(hud.HudVisible, Is.False, "The panel waits for combat mode."));

        await server.WaitPost(() => server.System<SharedCombatModeSystem>().SetInCombatMode(body, true));
        await pair.RunTicksSync(pair.SecondsToTicks(1f));
        await client.WaitAssertion(() =>
        {
            Assert.That(hud.HudVisible, "The panel shows in combat mode.");
            Assert.That(hud.HudMode, Is.EqualTo("Slash"), "A blade starts on Slash.");
        });

        // What a click on the panel sends.
        await client.WaitPost(() => client.EntMan.RaisePredictiveEvent(new RedshiftCycleMeleeModeEvent()));
        await pair.RunTicksSync(pair.SecondsToTicks(1f));
        await server.WaitAssertion(() => Assert.That(server.System<RedshiftMeleeCombatSystem>().CurrentMode(body, knife).ID,
            Is.EqualTo("RedshiftMeleeModeStab"), "The click cycles the mode on the server."));
        await client.WaitAssertion(() => Assert.That(hud.HudMode, Is.EqualTo("Stab"), "The panel follows the mode."));

        await server.WaitPost(() => server.System<SharedCombatModeSystem>().SetInCombatMode(body, false));
        await pair.RunTicksSync(pair.SecondsToTicks(1f));
        await client.WaitAssertion(() => Assert.That(hud.HudVisible, Is.False, "The panel hides out of combat mode."));

        await pair.CleanReturnAsync();
    }
}
