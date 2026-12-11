#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// DEPLOY-ABILITY-01 Phase 1: DeployBotMode.TimedAbility (ra1_soviets_mobileironcurtain). The timing and trigger rules are
	// pure; the source pins hold the timed path to its contract: an in-place order, no Move, no lease claim, and a scan that
	// does not check leases.
	[TestFixture]
	public sealed class DeployBotTimedRuleTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void FullyChargedTraitIsReadyAtOnce()
		{
			Assert.That(DeployBotTimedRule.InitialReadyTick(100, true, 750), Is.EqualTo(100));
		}

		[Test]
		public void ChargingTraitWaitsOneCooldown()
		{
			Assert.That(DeployBotTimedRule.InitialReadyTick(100, false, 750), Is.EqualTo(850));
		}

		[Test]
		public void NegativeValuesDoNotMoveReadinessBackwards()
		{
			Assert.That(DeployBotTimedRule.InitialReadyTick(100, false, -5), Is.EqualTo(100));
			Assert.That(DeployBotTimedRule.ReadyAfterOrder(100, 250, -5), Is.EqualTo(350));
			Assert.That(DeployBotTimedRule.ReadyAfterOrder(100, -1, 750), Is.EqualTo(850));
		}

		[Test]
		public void ReadyAgainAfterTheDeployedWindowAndTheCooldown()
		{
			// The iron curtain's values: DeployedTicks 250, CooldownTicks 750.
			Assert.That(DeployBotTimedRule.ReadyAfterOrder(1000, 250, 750), Is.EqualTo(2000));
		}

		[Test]
		public void TriggerNeedsAnEnemyInReachAndEnoughAllies()
		{
			Assert.That(DeployBotTimedRule.TriggerMet(3, true, 3), Is.True, "exactly the minimum");
			Assert.That(DeployBotTimedRule.TriggerMet(5, true, 3), Is.True);
			Assert.That(DeployBotTimedRule.TriggerMet(2, true, 3), Is.False, "one ally short");
			Assert.That(DeployBotTimedRule.TriggerMet(9, false, 3), Is.False, "no enemy in reach");
		}

		[Test]
		public void TimedPathIssuesNoMoveAndClaimsNoLease()
		{
			var text = Source("mods/Cameo/Traits/BotModules/DeployBotModule.cs");
			var start = text.IndexOf("void TickTimedAbility(", StringComparison.Ordinal);
			var end = text.IndexOf("// --- Deploy/Undeploy via IIssueDeployOrder ---", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0), "TickTimedAbility exists");
			Assert.That(end, Is.GreaterThan(start), "the timed helpers sit before the deploy section");

			var timed = text.Substring(start, end - start);
			Assert.That(timed, Does.Not.Contain("\"Move\""), "no Move in the timed path");
			Assert.That(timed, Does.Not.Contain("QueueLeased"), "no lease claim in the timed path");
			Assert.That(timed, Does.Contain("bot.QueueOrder(order.IssueDeployOrder(unit, false));"));
		}

		[Test]
		public void TimedScanIsNotLeaseChecked()
		{
			var text = Source("mods/Cameo/Traits/BotModules/DeployBotModule.cs");
			var start = text.IndexOf("var timedDeployables = ", StringComparison.Ordinal);
			var end = text.IndexOf("foreach (var group in Info.Groups.Values)", start < 0 ? 0 : start, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0), "the timed scan exists");
			Assert.That(end, Is.GreaterThan(start), "the group loop follows the timed scan");
			Assert.That(text.Substring(start, end - start), Does.Not.Contain("IsClaimedByOther"));
		}
	}
}
