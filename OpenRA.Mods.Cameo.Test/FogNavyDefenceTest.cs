#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class FogNavyDefenceTest
	{
		static string Source(string path) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules", path));

		[Test]
		public void FullyVisiblePopulationMatchesLegacyPanic()
		{
			for (var squad = 1; squad <= 6; squad++)
				for (var combatants = 0; combatants <= 6; combatants++)
					for (var total = combatants; total <= combatants + squad + 6; total++)
						for (var damage = 0; damage <= squad * (int)DamageState.Critical; damage++)
						{
							var legacy = combatants != 0 && (combatants + squad - total) * (int)DamageState.Critical
								+ damage > squad * (int)DamageState.Medium;
							Assert.That(NavyPanicCA.ShouldFlee(combatants, squad, total, damage), Is.EqualTo(legacy));
						}
		}

		[Test]
		public void HiddenCandidatesDoNotChangeTheObservableCounts()
		{
			var visible = new[] { (Seen: true, Combatant: true), (Seen: true, Combatant: false) };
			var withHidden = visible.Concat(new[] { (Seen: false, Combatant: true), (Seen: false, Combatant: false) });
			var observed = withHidden.Where(a => a.Seen).ToArray();
			var damage = (int)DamageState.Critical;

			Assert.That(NavyPanicCA.ShouldFlee(observed.Count(a => a.Combatant), 1, observed.Length, damage),
				Is.EqualTo(NavyPanicCA.ShouldFlee(1, 1, 2, damage)));
			Assert.That(Source("Squads/States/StateBaseCA.cs"),
				Does.Contain("unit.Owner != squad.Bot.Player && !unit.CanBeViewedByPlayer(squad.Bot.Player)"));
		}

		[Test]
		public void NoObservedCombatantMeansNoPanicRetreat()
		{
			Assert.That(NavyPanicCA.ShouldFlee(0, 3, 0, int.MaxValue), Is.False);
		}

		[Test]
		public void SwitchAndHandoffPreserveTheLegacyBranch()
		{
			Assert.That(new SquadManagerBotModuleCAInfo().FogNavyDefence, Is.False);
			var squad = Source("Squads/States/NavyStatesCA.cs").Replace("\r\n", "\n");
			Assert.That(squad, Does.Contain("if (!fogHonest)\n\t\t\t\towner.SquadManager.SetAirStrikeTarget(previousTarget);"));
			Assert.That(squad, Does.Contain("IsNotHiddenUnit(previousTarget)) ? previousTarget : closestEnemy;"));

			var manager = Source("SquadManagerBotModuleCA.FogNavyDefence.cs");
			Assert.That(manager, Does.Contain("obs == null ? World.ActorsHavingTrait<Building>() : TeamViewedEnemies(obs)"));
			Assert.That(manager, Does.Contain("IsNotHiddenUnit(candidate)"));
			var yaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools/tests/fixtures/mcv_deploy_ai.yaml"));
			Assert.That(yaml.Split("FogNavyDefence: true").Length - 1, Is.EqualTo(6));
		}
	}
}
