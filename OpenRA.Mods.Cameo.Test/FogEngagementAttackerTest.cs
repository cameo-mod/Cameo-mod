#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// BWM step 5 slice 6 (row fog_engagement_attacker, Orchestrator GO 2026-12-19, USER binding: a bot never reads what it cannot see). A hit on an own actor names its attacker in the engagement
	// log only while the attacker is visible AT EVENT TIME; an unseen attacker is recorded as unknown and the damage still counts (RunningTotalMilli feeds InMatchAdapt). Wiring pinned on source.
	[TestFixture]
	public sealed class FogEngagementAttackerTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");
		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		const string Module = "mods/Cameo/Traits/BotModules/EngagementLogBotModule.cs";

		[Test]
		public void TheVisibilityTestRunsInCaptureBeforeTheAttackerIsReadAndDamageIsUntouched()
		{
			var src = Source(Module);
			var capture = src.Substring(src.IndexOf("EngagementHitEvent Capture(", StringComparison.Ordinal));
			capture = capture.Substring(0, capture.IndexOf("void Apply(", StringComparison.Ordinal));

			var guard = capture.IndexOf("if (hurt && FogAttackerOn && !DefenceCentreCA.AttackerSeen(attacker, player))", StringComparison.Ordinal);
			Assert.That(guard, Is.GreaterThan(0), "the test is the one shared AttackerSeen helper, hurt side only");
			Assert.That(capture.IndexOf("attacker = null;", guard, StringComparison.Ordinal), Is.GreaterThan(guard));
			Assert.That(guard, Is.LessThan(capture.IndexOf("ev.AttackerId = attacker?.ActorID ?? 0;", StringComparison.Ordinal)), "before any attacker field is read");
			Assert.That(capture.IndexOf("ev.Damage = e.Damage.Value;", StringComparison.Ordinal), Is.LessThan(guard).And.GreaterThan(0), "the damage is taken before, from the AttackInfo, whatever the attacker's visibility");

			var apply = src.Substring(src.IndexOf("void Apply(", StringComparison.Ordinal));
			Assert.That(apply.Substring(0, apply.IndexOf("void NoteEnemyDefence", StringComparison.Ordinal)), Does.Not.Contain("CanBeViewedByPlayer").And.Not.Contain("AttackerSeen"),
				"visibility is decided at event time, never at the (possibly deferred) apply");
		}

		[Test]
		public void TheRowIsOffInCodeLatchedAtCreationAndArmedForTheLogModule()
		{
			var src = Source(Module);
			Assert.That(src, Does.Contain("public readonly bool FogEngagementAttacker = false;"));
			Assert.That(src, Does.Contain("_ = ablateFogAttacker.Off(player, AblationIds.FogEngagementAttacker); // LATCH-LOAD-01"));
			Assert.That(src, Does.Contain("bool FogAttackerOn => Info.FogEngagementAttacker && !ablateFogAttacker.Off(player, AblationIds.FogEngagementAttacker);"));
			Assert.That(Source("mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.FogEngagementAttacker.cs"), Does.Contain("FogEngagementAttacker = \"fog_engagement_attacker\""));

			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml.Split("FogEngagementAttacker: true").Length - 1, Is.EqualTo(1), "the log module has one block, with no RequiresCondition");
			var block = yaml.Substring(yaml.IndexOf("\tEngagementLogBotModule:\n", StringComparison.Ordinal));
			Assert.That(block.Substring(0, block.IndexOf("BotOwnAssetIndex:", StringComparison.Ordinal)), Does.Contain("FogEngagementAttacker: true").And.Not.Contain("RequiresCondition"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  fog_engagement_attacker: capability"));
			Assert.That(switches, Does.Contain("\n  fog_engagement_attacker:           #"));
		}
	}
}
