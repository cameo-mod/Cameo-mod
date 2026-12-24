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
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class NoBaitChase01Test
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		static string Source(string name)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null);
			return File.ReadAllText(Path.Combine(dir.FullName, Bots + name)).Replace("\r\n", "\n");
		}

		[Test]
		public void OnlyAnUnseenMovingObjectiveIsExemptFromTracking()
		{
			var code = Source("SquadManagerBotModuleCA.NoBaitChase.cs");
			Assert.That(code, Does.Contain("!target.Actor.CanBeViewedByPlayer(Player) && (target.Actor.Info.HasTraitInfo<MobileInfo>()"));
			Assert.That(code, Does.Contain("new BaitChase02(leader.Location, goal, target, contact.ActorID)"));
			Assert.That(code, Does.Contain("recorded.Objective.Equals(target)"));
		}

		[Test]
		public void OnlyTheArmedFightCanUseItsChaseRecord()
		{
			var code = Source("SquadManagerBotModuleCA.NoBaitChase.cs");
			Assert.That(code, Does.Contain("recorded.Armed = true;"));
			Assert.That(code, Does.Contain("contact.ActorID) { Armed = true };"));
			Assert.That(code, Does.Contain("chase?.Armed != true"));
			var states = Source("Squads/States/GroundStatesCA.cs");
			var attack = states.IndexOf("class GroundUnitsAttackState", StringComparison.Ordinal);
			var siege = states.IndexOf("// SIEGE-FIX-01 S6: the retreat the siege advisor asks", attack, StringComparison.Ordinal);
			Assert.That(states[attack..siege], Does.Contain("chase.Armed = false;"));
		}

		[Test]
		public void TheOriginalTargetSurvivesAStopOrRetargetsWhenInvalid()
		{
			var code = Source("SquadManagerBotModuleCA.NoBaitChase.cs");
			Assert.That(code, Does.Contain("if (chase.Objective.IsValidFor(leader))"));
			Assert.That(code, Does.Contain("squad.Target = chase.Objective;"));
			Assert.That(code, Does.Contain("squad.Target = Target.Invalid;"));
			Assert.That(code, Does.Contain("new Order(\"AttackMove\", null, goal"));
		}

		[Test]
		public void OnlyTheBaitIsRemovedBeforeOrdinaryTargetPreference()
		{
			var states = Source("Squads/States/GroundStatesCA.cs");
			Assert.That(states, Does.Contain("contact != null && contact != rejectedBait"));
			Assert.That(states, Does.Contain("FindClosestEnemy(leader.Actor, attackScanRadius, owner, rejectedBait)"));
			var manager = Source("SquadManagerBotModuleCA.cs");
			Assert.That(manager, Does.Contain("candidates.Remove(excluded);\n\n\t\t\tcandidates = PreferSquadTargets"));
			var code = Source("SquadManagerBotModuleCA.NoBaitChase.cs");
			Assert.That(code, Does.Contain("if (BaitInRange(rejected, squad))\n\t\t\t\treturn null;"));
			Assert.That(code, Does.Contain("BaitSpeed(rejected) <= BaitSlowest(squad) && !chase.OutsideLeash"));
		}
	}
}
