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
			// RoleMixUnnamedTotalPct = 10 + r (ai.yaml DIFFICULTY SCALE); line = 1100 + 20 (r + 1). S11: F1d reads the shared EngageQuote with no fallback rank.
			Assert.That(EngageQuote.TierLinePermille(10), Is.EqualTo(1120), "r 0");
			Assert.That(EngageQuote.TierLinePermille(15), Is.EqualTo(1220), "hard (r 5), the registry prior");
			Assert.That(EngageQuote.TierLinePermille(20), Is.EqualTo(1320), "r 10");
			Assert.That(EngageQuote.TierLinePermille(99), Is.EqualTo(1320), "the rank is clamped at 10");
			Assert.That(EngageQuote.TierLinePermille(-1), Is.EqualTo(0), "no tier line written: inert");
			Assert.That(EngageQuote.TierLinePermille(9), Is.EqualTo(0), "below the base: inert");
		}

		[Test]
		public void ThePushWaitsOnlyBelowTheLineOverAnObservedEnemy()
		{
			// Hard line 1220: the blob needs 12200 against an observed 10000. The push waits while EngageQuote.Engage is false.
			Assert.That(EngageQuote.Engage(12199, 10000, 1220), Is.False, "just below the line: hold");
			Assert.That(EngageQuote.Engage(12200, 10000, 1220), Is.True, "at the line it engages");
			Assert.That(EngageQuote.Engage(30000, 10000, 1220), Is.True);
			Assert.That(EngageQuote.Engage(5000, 0, 1220), Is.True, "nothing observed never holds (fog-honest: the unseen is not invented)");
			Assert.That(EngageQuote.Engage(5000, 10000, 0), Is.True, "line 0 (tierless) never holds");
			Assert.That(EngageQuote.Engage(-5, 10000, 1220), Is.False, "a negative blob value counts as 0");
			Assert.That(EngageQuote.Needed(10000, 1220), Is.EqualTo(12200));
			Assert.That(EngageQuote.Needed(1, 1220), Is.EqualTo(2), "rounded up");
			Assert.That(EngageQuote.Needed(0, 1220), Is.EqualTo(0));
		}

		[Test]
		public void TheHoldRidesInsideThePushBarAndAnAllInNeverWaits()
		{
			var wiring = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var held = wiring[wiring.IndexOf("bool TeamLeadPushHeld(", StringComparison.Ordinal)..wiring.IndexOf("bool TeamLeadBarTimeoutPush(", StringComparison.Ordinal)];
			Assert.That(held, Does.Contain("if (TeamLeadCA.PushBarPassed(units, value, Info.TeamLeadJoinMinUnits, needUnits, minValue) && !TeamLeadEngageHeld(order, value, now))\n\t\t\t\treturn false;"),
				"past the bars the engage line decides; a hold takes the existing hold path (record, HoldPush, the bar timeout and below_bar dissolve)");
			Assert.That(held, Does.Contain("order.HoldPush(now);"));
			// TRICKLE-FIX-01 R16-02 (tl_timeout_engage, 4d81dd78e) added the second caller: the bar timeout re-evaluates the engage line only with its own row on, and a hold there returns false so the
			// cancel below dissolves the blob (the wait stays bounded). Before the row the timeout push was not gated at all.
			Assert.That(Regex.Matches(wiring, Regex.Escape("TeamLeadEngageHeld(")).Count, Is.EqualTo(2), "two callers: the push gate and the row-gated bar timeout re-evaluation");
			Assert.That(wiring, Does.Contain("if (TeamTimeoutEngageOn && !order.AllIn && TeamLeadEngageHeld(order, value, now))"), "the timeout re-evaluation is behind its own row and never holds an all-in");

			var blob = Source(Bots + "SquadManagerBotModuleCA.ArmyBlob.cs");
			Assert.That(blob, Does.Contain("if (!TeamLeadEngageLineOn || order.AllIn)\n\t\t\t\treturn false;"), "off or all-in: the push is not held");
			Assert.That(blob, Does.Contain("if (EngageQuote.Engage(blobValue, enemy, line))\n\t\t\t\treturn false;"));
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
			Assert.That(observed, Does.Contain("return EngageQuote.Enemy(seen, remembered);"), "the two readings see the same enemy: max, never a sum (S11 EngageQuote.Enemy)");
		}

		[Test]
		public void TheLineIsALearnedValueWithTheTierLineAsItsPrior()
		{
			var blob = Source(Bots + "SquadManagerBotModuleCA.ArmyBlob.cs");
			Assert.That(blob, Does.Contain("EngageQuote.TierLinePermille(botLimits != null ? botLimits.Info.RoleMixUnnamedTotalPct : -1)"));
			Assert.That(blob, Does.Contain("return teamLeadEngageLine = TeamLeadRaiderKnob(EngageQuote.LineKnob, tier, EngageQuote.MinLine, EngageQuote.MaxLine);"),
				"read through IBotLearnedKnobs / RefineryLearn.Resolve within the registry bounds");
			Assert.That(EngageQuote.LineKnob, Is.EqualTo("army.engage_line_permille"), "S11: the one engage-line knob");

			// The registry rows themselves (army.engage_line_permille rank 101; tl.engage_line_permille rank 99 superseded) are pinned in EngageQuote01Test.
			var registry = Source("packaging/learnables.yaml");
			Assert.That(Regex.Matches(registry, @"\n        rank: 99\n").Count, Is.EqualTo(1), "rank 99 is used once (the superseded F1d row keeps it; never reused)");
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
