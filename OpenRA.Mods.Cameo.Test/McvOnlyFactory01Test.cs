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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// MCV-ONLY-FACTORY-01: the start of an expansion MCV waits while it would take the only factory of a bot whose army is weaker than the enemy army it saw.
	[TestFixture]
	public class McvOnlyFactory01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const int NoStart = int.MinValue / 2;

		// The peak the bot reads at `now` after these samples.
		static long PeakAt(int now, params (int Tick, long Seen)[] samples)
		{
			var seen = new McvSeenArmyCA();
			foreach (var (tick, value) in samples)
				seen.Add(value, tick);

			return seen.Peak(now, 1500);
		}

		// Own and seen values of the build 4 games (mcv_gate rows and the enemy_seen_unit_value series), at the ticks where the old gate let the MCV start.
		[Test]
		public void TheStartsOfTheBuild4GamesAreJudgedByTheRecentPeak()
		{
			// Game 4, t7107: 4,610 seen at t6300, then nothing for two samples. The last sample alone would read "no enemy".
			var peak = PeakAt(7107, (6300, 4610), (6600, 0), (6900, 0));
			Assert.That(peak, Is.EqualTo(4610));
			Assert.That(McvOnlyFactoryCA.ArmyBehind(3090, peak, 1), Is.True, "held");

			// Game 1, t6477, and t9291 with 156 credits in the bank.
			Assert.That(McvOnlyFactoryCA.ArmyBehind(4800, PeakAt(6477, (6300, 5450)), 1), Is.True, "held");
			Assert.That(McvOnlyFactoryCA.ArmyBehind(6200, PeakAt(9291, (8700, 9270), (9000, 5330)), 1), Is.True, "held");

			// Game 4, t11141: 11,280 seen at t10200 against 7,553.
			Assert.That(McvOnlyFactoryCA.ArmyBehind(7553, PeakAt(11141, (10200, 11280)), 1), Is.True, "held");

			// The army is the stronger one: the MCV starts.
			Assert.That(McvOnlyFactoryCA.ArmyBehind(7513, PeakAt(9174, (9000, 5470)), 1), Is.False);
		}

		[Test]
		public void ThePeakAgesOutAndANewerSampleTakesOver()
		{
			Assert.That(PeakAt(2500, (1000, 5000), (2500, 100)), Is.EqualTo(5000), "1500 ticks old: still counts");
			Assert.That(PeakAt(2501, (1000, 5000), (2500, 100)), Is.EqualTo(100), "older: not even until the next sample");
			Assert.That(PeakAt(2600, (1000, 5000), (1250, 5000)), Is.EqualTo(5000), "seen again: the age starts again");
			Assert.That(PeakAt(7000), Is.EqualTo(0), "no sample yet");
			Assert.That(McvOnlyFactoryCA.ArmyBehind(0, 0, 1), Is.False, "no enemy seen is no reason to wait");

			// The highest sample is too old at 2750, the second one is 500 ticks old and still counts.
			var seen = new McvSeenArmyCA();
			for (var tick = 1000; tick <= 2750; tick += 250)
				seen.Add(tick == 1000 ? 9000 : tick == 2250 ? 7000 : 0, tick);

			Assert.That(seen.Peak(2750, 1500), Is.EqualTo(7000));
			Assert.That(McvOnlyFactoryCA.ArmyBehind(5000, seen.Peak(2750, 1500), 1), Is.True, "held");

			// Seven samples 250 ticks apart: the oldest one is exactly 1500 ticks old and is still in the ring.
			var ring = new McvSeenArmyCA();
			for (var tick = 1000; tick <= 2500; tick += 250)
				ring.Add(tick == 1000 ? 9000 : 0, tick);

			Assert.That(McvSeenArmyCA.Size, Is.EqualTo(7));
			Assert.That(ring.Peak(2500, 1500), Is.EqualTo(9000));
			Assert.That(ring.Peak(2501, 1500), Is.EqualTo(0));
		}

		[Test]
		public void InATeamGameEachSeatAnswersItsShare()
		{
			Assert.That(McvOnlyFactoryCA.ArmyBehind(4000, 9000, 3), Is.False);
			Assert.That(McvOnlyFactoryCA.ArmyBehind(2999, 9000, 3), Is.True);
			Assert.That(McvOnlyFactoryCA.ArmyBehind(100, 90, 0), Is.False, "no division by zero");
			Assert.That(McvOnlyFactoryCA.ArmyBehind(100, 201, 2), Is.True, "a remainder still counts");
			Assert.That(McvOnlyFactoryCA.ArmyBehind(100, 200, 2), Is.False, "equal is not weaker");
		}

		[Test]
		public void OnlyOneFactoryAndOnlyWithAReason()
		{
			Assert.That(McvOnlyFactoryCA.Wanted(1, true, false), Is.True);
			Assert.That(McvOnlyFactoryCA.Wanted(1, false, true), Is.True, "empty bank and the base under attack");
			Assert.That(McvOnlyFactoryCA.Wanted(1, false, false), Is.False);
			Assert.That(McvOnlyFactoryCA.Wanted(2, true, true), Is.False, "a second factory builds the army");
			Assert.That(McvOnlyFactoryCA.Wanted(0, true, true), Is.False);
		}

		[Test]
		public void AnEpisodeHoldsAtMost1500TicksAndTheMcvMayStartAfterIt()
		{
			var since = -1;
			Assert.That(McvOnlyFactoryCA.Holds(ref since, NoStart, 7000, true, 1500), Is.True);
			Assert.That(McvOnlyFactoryCA.Holds(ref since, NoStart, 7600, false, 1500), Is.False, "the army caught up: open at once");
			Assert.That(McvOnlyFactoryCA.Holds(ref since, NoStart, 7900, true, 1500), Is.True);
			Assert.That(since, Is.EqualTo(7000), "a gap does not start a new episode");
			Assert.That(McvOnlyFactoryCA.Holds(ref since, NoStart, 8499, true, 1500), Is.True);
			Assert.That(McvOnlyFactoryCA.Holds(ref since, NoStart, 8500, true, 1500), Is.False, "1500 ticks: exit");
			Assert.That(McvOnlyFactoryCA.Holds(ref since, NoStart, 9900, true, 1500), Is.False, "it stays open until an MCV started");

			// The MCV started at t9950: the next one is a new episode.
			Assert.That(McvOnlyFactoryCA.Holds(ref since, 9950, 10400, true, 1500), Is.True);
			Assert.That(since, Is.EqualTo(10400));
		}

		[Test]
		public void SilenceNeverStartsANewEpisode()
		{
			// One consult every 1500 ticks and no MCV start: held once, then open for good.
			var since = -1;
			Assert.That(McvOnlyFactoryCA.Holds(ref since, NoStart, 7000, true, 1500), Is.True);
			for (var now = 8500; now <= 16000; now += 1500)
				Assert.That(McvOnlyFactoryCA.Holds(ref since, NoStart, now, true, 1500), Is.False, now.ToString());

			// Expired, then no consult at all for a long time: still open.
			Assert.That(McvOnlyFactoryCA.Holds(ref since, NoStart, 40000, true, 1500), Is.False);
			Assert.That(since, Is.EqualTo(7000));

			// An MCV that started before the episode does not end it.
			Assert.That(McvOnlyFactoryCA.Holds(ref since, 6999, 40250, true, 1500), Is.False);
			Assert.That(McvOnlyFactoryCA.Holds(ref since, 40300, 40700, true, 1500), Is.True, "a start does");
		}

		[Test]
		public void TheHarvesterVetoEndsWithTheHold()
		{
			// Held at 8499 in an episode that began at 7000. Between consults it counts for 75 ticks, but not past 8500.
			Assert.That(McvOnlyFactoryCA.StillHeld(8400, 7000, NoStart, 8475, 1500, 75), Is.True);
			Assert.That(McvOnlyFactoryCA.StillHeld(8400, 7000, NoStart, 8476, 1500, 75), Is.False, "no consult for more than 75 ticks");
			Assert.That(McvOnlyFactoryCA.StillHeld(8499, 7000, NoStart, 8499, 1500, 75), Is.True);
			Assert.That(McvOnlyFactoryCA.StillHeld(8499, 7000, NoStart, 8500, 1500, 75), Is.False, "expired, before the next consult");
			Assert.That(McvOnlyFactoryCA.StillHeld(7500, 7000, 7510, 7511, 1500, 75), Is.False, "an MCV started");
			Assert.That(McvOnlyFactoryCA.StillHeld(int.MinValue, 7000, NoStart, 7501, 1500, 75), Is.False, "the last consult opened the gate");
			Assert.That(McvOnlyFactoryCA.StillHeld(int.MinValue, -1, NoStart, 0, 1500, 75), Is.False, "never consulted");

			// Norm 4000: at the norm a harvester waits only while the hold runs, below it never.
			foreach (var now in new[] { 8499, 8500 })
			{
				var holding = McvOnlyFactoryCA.StillHeld(8499, 7000, NoStart, now, 1500, 75);
				Assert.That(McvOnlyFactoryCA.HarvesterWaits(holding, 3000, 1000, 4000), Is.EqualTo(now == 8499), "at the norm");
				Assert.That(McvOnlyFactoryCA.HarvesterWaits(holding, 2999, 1000, 4000), Is.False, "below the norm");
			}

			// A second factory opens the gate at 7530. The glue clears the held tick, so the next visit is free on both sides of the norm.
			var since = -1;
			Assert.That(McvOnlyFactoryCA.Holds(ref since, NoStart, 7500, McvOnlyFactoryCA.Wanted(1, true, false), 1500), Is.True);
			var held = McvOnlyFactoryCA.Holds(ref since, NoStart, 7530, McvOnlyFactoryCA.Wanted(2, true, false), 1500);
			Assert.That(held, Is.False);
			var open = McvOnlyFactoryCA.StillHeld(held ? 7530 : int.MinValue, since, NoStart, 7531, 1500, 75);
			Assert.That(McvOnlyFactoryCA.HarvesterWaits(open, 3000, 1000, 4000), Is.False, "at the norm");
			Assert.That(McvOnlyFactoryCA.HarvesterWaits(open, 2999, 1000, 4000), Is.False, "below the norm");
		}

		[Test]
		public void TheGlueHoldsOnlyTheStartOfAnExpansionMcv()
		{
			var paygo = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.NwPaygo.cs");
			var hold = paygo.IndexOf("if (admits && hasYard && McvOnlyFactoryOn && McvOnlyFactoryHolds(name))", StringComparison.Ordinal);
			Assert.That(hold, Is.GreaterThan(0), "a rebuild (no yard) is never asked");
			Assert.That(paygo, Does.Contain("if (McvPromoGateOn)\n\t\t\t\t\tMcvGateAdmits(name);\n\n\t\t\t\treturn false;"), "the older hold clock keeps running");
			Assert.That(hold, Is.LessThan(paygo.IndexOf("return admits && (!hasYard || !McvPromoGateOn || McvGateAdmits(name));", StringComparison.Ordinal)));
			Assert.That(Regex.Matches(paygo, "McvOnlyFactoryHolds\\(").Count, Is.EqualTo(1));

			var module = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(module, Does.Contain("McvOnlyFactoryObserve();\n\t\t\tTryServePaygoRequests(bot);"), "the memory is sampled whether or not an MCV is asked for");
			Assert.That(module, Does.Contain("public readonly bool McvOnlyFactory = false;"), "off in code");
			Assert.That(module, Does.Contain("public readonly int McvOnlyFactoryMaxHoldTicks = 1500;"));

			var harvesters = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvesterTarget.cs");
			Assert.That(harvesters, Does.Contain("over |= McvOnlyFactoryCA.HarvesterWaits(McvOnlyFactoryHolding, harvesterValue.Live, harvesterQueuedValue, harvesterValue.Norm);"),
				"no harvester above the norm while the MCV waits; below the norm nothing changes");

			var glue = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.McvOnlyFactory01.cs");
			Assert.That(glue, Does.Not.Contain("IBotEnemyStrengthEstimate"), "the seen memory, not the estimate");
			Assert.That(glue, Does.Contain("mcvOnlyHeldTick = held ? now : int.MinValue;"), "an open gate ends the harvester veto at once");
			Assert.That(glue, Does.Not.Contain("ActorsHavingTrait").And.Not.Contain("ActorsWithTrait"), "no world scan of its own");
			Assert.That(Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.Outmatch01.cs"), Does.Contain("outmatchOwn = own;\n\t\t\toutmatchSeats = seats;"));
			Assert.That(AblationIds.McvOnlyFactory01, Is.EqualTo("mcv_only_factory_01"));
		}
	}
}
