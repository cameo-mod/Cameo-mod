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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>ARMY-BLOB-01 F1d (row tl_engage_line): a due team push waits while the blob is below the engage line over the enemy observed at the target.</summary>
	[TestFixture]
	public sealed class ArmyBlob01dTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		const string Bots = "mods/CA/Traits/BotModules/";

		[Test]
		public void F1dIsOffInCodeAndArmedInTheSixGenericBlocks()
		{
			Assert.That(AblationIds.TeamLeadEngageLine, Is.EqualTo("tl_engage_line"));
			Assert.That(Source(Bots + "SquadManagerBotModuleCAInfo.ArmyBlob.cs"), Does.Contain("public readonly bool TeamLeadEngageLine = false;"));
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tTeamLeadEngageLine: true\n").Count, Is.EqualTo(6), "armed in the six generic blocks, not in classic");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.ArmyBlob.cs"),
				Does.Contain("internal bool TeamLeadEngageLineOn => TeamLeadOn && Info.TeamLeadEngageLine && TeamLeadArrivedBarOn && !ablateTlEngageLine.Off(Player, AblationIds.TeamLeadEngageLine);"),
				"the line needs the arrived bar: only its timeout pushes a held blob (Fable F1)");
		}

		[Test]
		public void TheLineIsOffWithoutTheArrivedBarBecauseOnlyItsTimeoutPushesAHeldBlob()
		{
			var wiring = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var timeout = wiring[wiring.IndexOf("bool TeamLeadBarTimeoutPush(", StringComparison.Ordinal)..];
			Assert.That(timeout, Does.StartWith("bool TeamLeadBarTimeoutPush(TeamLeadOrder order, int now)\n\t\t{\n\t\t\tif (!TeamLeadArrivedBarOn)\n\t\t\t\treturn false;"),
				"the bounded wait rests on this gate; if it changes, TeamLeadEngageLineOn must follow");
			Assert.That(wiring, Does.Contain("bool TeamLeadArrivedBarOn => TeamLeadBarArrivedOnlyOn && WaveMinActive;"));
			Assert.That(Fixture("increment_switches.yaml"), Does.Contain("tl_push_bar and tl_bar_arrived_only with WAVE-MIN"), "the group comment names the need");
		}

		[Test]
		public void TheTierLineIsTheF6dFormulaAndATierlessBotIsInert()
		{
			// RoleMixUnnamedTotalPct = 10 + r (ai.yaml DIFFICULTY SCALE); line = 1100 + 20 (r + 1).
			Assert.That(TeamLeadEngage.TierLinePermille(10), Is.EqualTo(1120), "r 0");
			Assert.That(TeamLeadEngage.TierLinePermille(15), Is.EqualTo(1220), "hard (r 5), the registry prior");
			Assert.That(TeamLeadEngage.TierLinePermille(20), Is.EqualTo(1320), "r 10");
			Assert.That(TeamLeadEngage.TierLinePermille(99), Is.EqualTo(1320), "the rank is clamped at 10");
			Assert.That(TeamLeadEngage.TierLinePermille(-1), Is.EqualTo(0), "no tier line written: inert");
			Assert.That(TeamLeadEngage.TierLinePermille(9), Is.EqualTo(0), "below the base: inert");
		}

		[Test]
		public void ThePushWaitsOnlyBelowTheLineOverAnObservedEnemy()
		{
			// Hard line 1220: the blob needs 12200 against an observed 10000.
			Assert.That(TeamLeadEngage.Holds(12199, 10000, 1220), Is.True, "just below the line");
			Assert.That(TeamLeadEngage.Holds(12200, 10000, 1220), Is.False, "at the line it engages");
			Assert.That(TeamLeadEngage.Holds(30000, 10000, 1220), Is.False);
			Assert.That(TeamLeadEngage.Holds(5000, 0, 1220), Is.False, "nothing observed never holds (fog-honest: the unseen is not invented)");
			Assert.That(TeamLeadEngage.Holds(5000, 10000, 0), Is.False, "line 0 (tierless) never holds");
			Assert.That(TeamLeadEngage.Holds(-5, 10000, 1220), Is.True, "a negative blob value counts as 0");
			Assert.That(TeamLeadEngage.Needed(10000, 1220), Is.EqualTo(12200));
			Assert.That(TeamLeadEngage.Needed(1, 1220), Is.EqualTo(2), "rounded up");
			Assert.That(TeamLeadEngage.Needed(0, 1220), Is.EqualTo(0));
		}

		[Test]
		public void TheHoldRidesInsideThePushBarAndAnAllInNeverWaits()
		{
			var wiring = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var held = wiring[wiring.IndexOf("bool TeamLeadPushHeld(", StringComparison.Ordinal)..wiring.IndexOf("bool TeamLeadBarTimeoutPush(", StringComparison.Ordinal)];
			Assert.That(held, Does.Contain("if (TeamLeadCA.PushBarPassed(units, value, Info.TeamLeadJoinMinUnits, needUnits, minValue) && !TeamLeadEngageHeld(order, value, now))\n\t\t\t\treturn false;"),
				"past the bars the engage line decides; a hold takes the existing hold path (record, HoldPush, the bar timeout and below_bar dissolve)");
			Assert.That(held, Does.Contain("order.HoldPush(now);"));
			Assert.That(Regex.Matches(wiring, Regex.Escape("TeamLeadEngageHeld(")).Count, Is.EqualTo(1), "one caller: the bar timeout push is not gated, so the wait is bounded");

			var blob = Source(Bots + "SquadManagerBotModuleCA.ArmyBlob.cs");
			Assert.That(blob, Does.Contain("if (!TeamLeadEngageLineOn || order.AllIn)\n\t\t\t\treturn false;"), "off or all-in: the push is not held");
			Assert.That(blob, Does.Contain("if (!TeamLeadEngage.Holds(blobValue, enemy, line))\n\t\t\t\treturn false;"));
		}

		[Test]
		public void TheObservedEnemyIsFogHonest()
		{
			var blob = Source(Bots + "SquadManagerBotModuleCA.ArmyBlob.cs");
			var observed = blob[blob.IndexOf("long TeamLeadObservedEnemyAt(", StringComparison.Ordinal)..blob.IndexOf("bool TeamLeadEngageHeld(", StringComparison.Ordinal)];
			Assert.That(observed, Does.Contain("!a.CanBeViewedByPlayer(Player)"), "only actors the seat sees now");
			Assert.That(observed, Does.Contain("Player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy"));
			Assert.That(observed, Does.Contain("!a.Info.HasTraitInfo<AttackBaseInfo>()"), "armed actors only");
			Assert.That(observed, Does.Contain("threatProviders.MergedThreatAt(World.Map.CellContaining(target))"), "the remembered threat through the declared merge");
			Assert.That(observed, Does.Contain("return System.Math.Max(seen, remembered);"), "the two readings see the same enemy: max, never a sum");
		}

		[Test]
		public void TheLineIsALearnedValueWithTheTierLineAsItsPrior()
		{
			var blob = Source(Bots + "SquadManagerBotModuleCA.ArmyBlob.cs");
			Assert.That(blob, Does.Contain("TeamLeadEngage.TierLinePermille(botLimits != null ? botLimits.Info.RoleMixUnnamedTotalPct : -1)"));
			Assert.That(blob, Does.Contain("return teamLeadEngageLine = TeamLeadRaiderKnob(TeamLeadEngage.LineKnob, tier, TeamLeadEngage.MinLine, TeamLeadEngage.MaxLine);"),
				"read through IBotLearnedKnobs / RefineryLearn.Resolve within the registry bounds");
			Assert.That(TeamLeadEngage.LineKnob, Is.EqualTo("tl.engage_line_permille"));

			var registry = Source("packaging/learnables.yaml");
			var at = registry.IndexOf("\n    tl.engage_line_permille:\n", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThanOrEqualTo(0), "the registry row exists");
			var row = registry.Substring(at);
			var following = Regex.Match(row.Substring(1), @"\n    [A-Za-z0-9_.]+:\n");
			if (following.Success)
				row = row.Substring(0, following.Index + 1);

			Assert.That(row, Does.Contain("\n        rank: 99\n"));
			Assert.That(row, Does.Contain("knob: TeamLeadEngageLine"));
			Assert.That(row, Does.Contain("bounds: min=" + TeamLeadEngage.MinLine + ",max=" + TeamLeadEngage.MaxLine + ",safety_floor=1000,unit=permille"));
			Assert.That(row, Does.Contain("\n        prior: " + TeamLeadEngage.TierLinePermille(15) + "\n"), "the tier formula at hard (r 5)");
			Assert.That(row, Does.Contain("method: learn_all_v1_four_value_geometric_mean"));
			Assert.That(Regex.Matches(registry, @"\n        rank: 99\n").Count, Is.EqualTo(1), "rank 99 is used once");
		}

		[Test]
		public void TheSwitchIsRegisteredWithItsEffectClassAndGroup()
		{
			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  tl_engage_line: restraint "));
			Assert.That(switches, Does.Contain("\n  tl_engage_line:                    # ARMY-BLOB-01 F1d."));
			Assert.That(switches, Does.Contain("\n    SquadManagerBotModuleCA:\n      TeamLeadEngageLine: true\n"));
		}
	}
}
