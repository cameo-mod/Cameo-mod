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
	public sealed class HitAndRun02Test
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
		public void ArmedGuerrillaLaunchRetainsItsLaneGateAndLegacyRiskStillHasAnOffPath()
		{
			var states = Source("Squads/States/GroundStatesCA.cs");
			Assert.That(states, Does.Contain("|| owner.SquadManager.RaidLaunchGateHolds(owner, leader)"));
			Assert.That(states, Does.Contain("if (hitAndRun)\n\t\t\t\treturn;\n\n\t\t\t// BOTPASSIVE"));
			Assert.That(states, Does.Contain("if (!hitAndRun && cannotRetaliate)"));
		}

		[Test]
		public void RepeatedLeaveSelectsAnotherCheckedAnchorAndKeepsTheOriginalDeadline()
		{
			var adapter = Source("SquadManagerBotModuleCA.HitAndRun02.cs");
			Assert.That(adapter, Does.Contain("memory.Withdrawing ? memory.Anchor : leader.Location"));
			Assert.That(adapter, Does.Contain("QuietRaidAnchor(leader, avoid, skip, bar"));
			Assert.That(adapter, Does.Contain("if (!memory.Withdrawing)\n\t\t\t\tmemory.EndAt ="));
			Assert.That(adapter, Does.Contain("memory.LegUntil = Math.Min(memory.EndAt"));
			Assert.That(adapter, Does.Contain("action == HitAndRun.Action.Leave && !manager.HitStartWithdrawal"));
			Assert.That(adapter, Does.Contain("memory.Returned();"));
		}

		[Test]
		public void RecallPrecedesTacticalWorkAndOnlySafeArrivalsRelease()
		{
			var run = Source("SquadManagerBotModuleCA.RaidHarvRun.cs");
			var recall = run.IndexOf("var ev = RaidReleaseEvent(run, now);", StringComparison.Ordinal);
			var tactical = run.IndexOf("RaidHitAndRun02(squad, run, movers, actor, loss, now)", StringComparison.Ordinal);
			Assert.That(recall, Is.GreaterThanOrEqualTo(0));
			Assert.That(tactical, Is.GreaterThan(recall));
			Assert.That(run, Does.Contain("if (arrived && memory.CanRelease)"));
			Assert.That(run, Does.Contain("run.WindowStartValue - handedOver"));
			var adapter = Source("SquadManagerBotModuleCA.HitAndRun02.cs");
			Assert.That(adapter, Does.Contain("manager.TeamLeadRaiderRecallOn || manager.TeamLeadAllInOrderOpen"));
			Assert.That(adapter, Does.Contain("if (recall || (arrived && memory.CanRelease))"));
		}

		[Test]
		public void GrowthAppendsAfterTheLegacyAdmissionAndUsesTheCommonArmyTotal()
		{
			var run = Source("SquadManagerBotModuleCA.RaidHarvRun.cs");
			var admission = run.IndexOf("RaidHarvPackage.TrySelect(offers, req, Info.HarassMinUnits", StringComparison.Ordinal);
			var growth = run.IndexOf("HitRaidGrowPackage(plans, members, req, now);", StringComparison.Ordinal);
			Assert.That(admission, Is.GreaterThanOrEqualTo(0));
			Assert.That(growth, Is.GreaterThan(admission));
			var adapter = Source("SquadManagerBotModuleCA.HitAndRun02.cs");
			Assert.That(adapter, Does.Contain("WholeRaidArmy(null, out raiding)"));
			Assert.That(adapter, Does.Not.Contain("size.Minimum"));
		}
	}
}
