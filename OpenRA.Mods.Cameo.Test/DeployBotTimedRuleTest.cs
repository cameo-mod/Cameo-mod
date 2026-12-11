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
	// DEPLOY-ABILITY-01: DeployBotMode.TimedAbility (ra1_soviets_mobileironcurtain). The rules are pure; the source pins hold the
	// timed path to its contract: an in-place order, no Move, no lease claim, the trait's own Ready as the charge model, a
	// vehicle-only ally count, and the Armed flag that keeps the mode off in code.
	[TestFixture]
	public sealed class DeployBotTimedRuleTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string TimedPath(string text)
		{
			var start = text.IndexOf("void TickTimedAbility(", StringComparison.Ordinal);
			var end = text.IndexOf("// --- Deploy/Undeploy via IIssueDeployOrder ---", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0), "TickTimedAbility exists");
			Assert.That(end, Is.GreaterThan(start), "the timed helpers sit before the deploy section");
			return text.Substring(start, end - start);
		}

		[Test]
		public void ReorderGapIsFiftyTicks()
		{
			Assert.That(DeployBotTimedRule.ReorderGapTicks, Is.EqualTo(50));
			Assert.That(DeployBotTimedRule.ReorderDue(1049, 1000), Is.False, "49 ticks: still in the gap");
			Assert.That(DeployBotTimedRule.ReorderDue(1050, 1000), Is.True, "50 ticks: ordered again");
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
			var timed = TimedPath(Source("mods/Cameo/Traits/BotModules/DeployBotModule.cs"));
			Assert.That(timed, Does.Not.Contain("\"Move\""), "no Move in the timed path");
			Assert.That(timed, Does.Not.Contain("QueueLeased"), "no lease claim in the timed path");
			Assert.That(timed, Does.Contain("bot.QueueOrder(order.IssueDeployOrder(unit, false));"));
			Assert.That(timed, Does.Contain("queued: false"), "the comment states the cancel-activity consequence (review S3)");
		}

		[Test]
		public void TimedPathOrdersOnlyAChargedUnitAndRetriesAfterTheGap()
		{
			var timed = TimedPath(Source("mods/Cameo/Traits/BotModules/DeployBotModule.cs"));
			Assert.That(timed, Does.Contain("if (timed == null || !timed.Ready)"), "the trait's own Ready is the charge model");
			Assert.That(timed, Does.Contain("DeployBotTimedRule.ReorderDue(now, lastOrderAt)"), "a refused or dropped order is retried after the gap");
			Assert.That(timed, Does.Contain("FindNearestEnemy(unit, group.TimedEnemyRange)"), "the enemy check is the module's visible-enemy predicate");
		}

		[Test]
		public void TheAllyCountIsVehiclesOnly()
		{
			var text = Source("mods/Cameo/Traits/BotModules/DeployBotModule.cs");
			var start = text.IndexOf("int CountTimedAllies(", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0), "CountTimedAllies exists");
			var close = text.IndexOf("\n\t\t}", start, StringComparison.Ordinal);
			Assert.That(close, Is.GreaterThan(start));
			var body = text.Substring(start, close - start);
			Assert.That(body, Does.Contain("Locomotor is { } locomotor && locomotor != \"foot\""), "infantry (foot) are not counted");
			Assert.That(body, Does.Contain("HasTraitInfo<AircraftInfo>()"), "aircraft are not counted");
			Assert.That(body, Does.Not.Contain("IMoveInfo"), "the any-mobile count is gone");
		}

		[Test]
		public void TheTimedModeIsOffInCodeAndArmedOnlyByItsGroup()
		{
			var text = Source("mods/Cameo/Traits/BotModules/DeployBotModule.cs");
			Assert.That(text, Does.Contain("public readonly bool TimedAbilityArmed = false;"), "off in code");
			Assert.That(text, Does.Contain("Info.TimedAbilityArmed && Info.Groups.Values.Any(g => g.Mode == DeployBotMode.TimedAbility)"), "the timed scan runs only when the module is armed");
			Assert.That(text, Does.Contain("NoTimedDeployables"), "an unarmed module scans nothing (shared empty list)");
		}

		[Test]
		public void TheGatePassIsTheTimedOrderOfTheModuleAndNothingElse()
		{
			var gate = Source("mods/Cameo/Traits/BotModules/BotSelfAbility.cs");
			Assert.That(gate, Does.Contain("public const string TimedIssuer = \"DeployBotModule\";"));
			Assert.That(gate, Does.Contain("public const string TimedOrder = \"GrantTimedConditionOnDeploy\";"));
			Assert.That(gate, Does.Contain("var fromOwnTrigger = type == Issuer || (type == TimedIssuer && order == TimedOrder);"));
		}
	}
}
