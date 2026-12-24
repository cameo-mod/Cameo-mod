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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;

namespace OpenRA.Mods.Cameo.Test
{
	// REF2-FIRST-01, row ref2_stand_clock (Orchestrator ruling 12-23): the stall clock counts sampled ticks where refinery 1 stands and ref2 can really start (due, no war-factory
	// wait, and a queue of a category in Info.BuildingQueues that can build the refinery is empty). Pins: verdict and credit, the strict release, a free queue, a busy queue and the outer bound,
	// the g07 timeline (old clock released at 1101, new clock holds the radar at 2149), the six breaks of REF2_CLOCK_TABLE_HAIKU_02 (sha8 ff5cbcfb), the queue loop and the R2 gate in the source, and the wiring text.
	[TestFixture]
	public sealed class Ref2StandClock01Test
	{
		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// The stall clock samples on the grid 1, 51, 101 ... (the observed sample ticks 301, 1101 and 1351 are all 1 mod 50). free = pairs [start, end) of ticks in which a queue that can
		// build the refinery is empty. Due and startable are taken as true, so the result is an upper bound of the real clock. Fails if the clock releases before stopTick.
		static int RunClock(int refineryTick, int stopTick, int[] free, int stallTicks)
		{
			var counted = 0;
			var lastTick = -1;
			var lastCounting = false;
			for (var now = 1; now < stopTick; now += Ref2First.SampleTicks)
			{
				var isFree = false;
				for (var i = 0; i < free.Length; i += 2)
					if (now >= free[i] && now < free[i + 1])
						isFree = true;

				var verdict = Ref2First.StallCountVerdict(true, now >= refineryTick, true, isFree);
				counted = Ref2First.StallCountCredit(counted, lastTick, lastCounting, now);
				lastTick = now;
				lastCounting = verdict == Ref2First.CountingVerdict;
				Assert.That(Ref2First.CountedStallExpired(counted, stallTicks), Is.False, "released at " + now);
			}

			return counted;
		}

		[Test]
		public void TheVerdictNamesTheFirstReasonThatPausesTheCount()
		{
			Assert.That(Ref2First.CountingVerdict, Is.EqualTo("counting"));
			Assert.That(Ref2First.StallCountVerdict(false, true, true, true), Is.EqualTo("not_due"));
			Assert.That(Ref2First.StallCountVerdict(true, false, true, true), Is.EqualTo("no_refinery_standing"));
			Assert.That(Ref2First.StallCountVerdict(true, true, false, true), Is.EqualTo("war_factory_wait"));
			Assert.That(Ref2First.StallCountVerdict(true, true, true, false), Is.EqualTo("queue_busy"));
			Assert.That(Ref2First.StallCountVerdict(true, true, true, true), Is.EqualTo(Ref2First.CountingVerdict));
		}

		[Test]
		public void TheIntervalAfterACountingSampleIsCreditedAndTheReleaseIsStrict()
		{
			Assert.That(Ref2First.StallCountCredit(0, -1, false, 1001), Is.EqualTo(0), "the first sample credits nothing");
			Assert.That(Ref2First.StallCountCredit(0, 1001, true, 1051), Is.EqualTo(50));
			Assert.That(Ref2First.StallCountCredit(0, 1001, false, 1051), Is.EqualTo(0), "a paused interval adds nothing and the count is kept");
			Assert.That(Ref2First.StallCountCredit(100, 1501, true, 1551), Is.EqualTo(150));
			Assert.That(Ref2First.CountedStallExpired(750, 750), Is.False, "750 counted ticks are not more than 750");
			Assert.That(Ref2First.CountedStallExpired(800, 750), Is.True);
		}

		[Test]
		public void AFreeQueueReleasesAfterMoreThanStallTicksCountedAndNotEarlier()
		{
			var counted = 0;
			var lastTick = -1;
			var lastCounting = false;
			var released = -1;
			for (var now = 1001; now <= 1801; now += Ref2First.SampleTicks)
			{
				var verdict = Ref2First.StallCountVerdict(true, true, true, true);
				counted = Ref2First.StallCountCredit(counted, lastTick, lastCounting, now);
				lastTick = now;
				lastCounting = verdict == Ref2First.CountingVerdict;
				if (released < 0 && Ref2First.CountedStallExpired(counted, 750))
					released = now;
			}

			Assert.That(released, Is.EqualTo(1801), "counted 750 at 1751 is not more than 750; 800 at 1801 is");
		}

		[Test]
		public void ABusyQueueNeverCountsAndTheOuterBoundStillReleases()
		{
			var counted = 0;
			var lastTick = -1;
			var lastCounting = false;
			for (var now = 1001; now <= 6001; now += Ref2First.SampleTicks)
			{
				var verdict = Ref2First.StallCountVerdict(true, true, true, false);
				counted = Ref2First.StallCountCredit(counted, lastTick, lastCounting, now);
				lastTick = now;
				lastCounting = verdict == Ref2First.CountingVerdict;
			}

			Assert.That(counted, Is.EqualTo(0));
			Assert.That(Ref2First.CountedStallExpired(counted, 750), Is.False);

			// the outer bound counts from the restarted DueSince (refinery 1 standing at 1001): released after 3000 ticks, not before
			Assert.That(Ref2First.BoundExpired(1001, 4001, 3000), Is.False);
			Assert.That(Ref2First.BoundExpired(1001, 4002, 3000), Is.True);
		}

		[Test]
		public void TheG07TimelineOldClockReleasesAt1101AndTheNewClockHoldsTheRadarAt2149()
		{
			// old clock: startable from sample 301 (due since 285); the log has stall_released at 1101 with startable_since_301
			var since = -1;
			var oldReleased = -1;
			for (var now = 301; now <= 1101; now += Ref2First.SampleTicks)
			{
				since = Ref2First.StartableSince(since, true, now);
				if (oldReleased < 0 && Ref2First.StallExpired(since, now, 750))
					oldReleased = now;
			}

			Assert.That(oldReleased, Is.EqualTo(1101));

			// new clock: refinery 1 placed at 1337; the queue that carries refinery 1 and the radar (RABuilding, see the six-break note) is empty only in [1337,1345), [1869,1885) and [2133,2149)
			Assert.That(RunClock(1337, 2149, new[] { 1337, 1345, 1869, 1885, 2133, 2149 }, 750), Is.EqualTo(0), "no release before the radar at 2149");
		}

		[Test]
		public void TheSixBreaksOfTheTableNeverReachTheCountedClock()
		{
			// REF2_CLOCK_TABLE_HAIKU_02 (sha8 ff5cbcfb), rows g06 g07 g09 g10 g12 g13: refinery 1 placed, the break tick, and the empty stretches [start, end) of the queue that carries the
			// refinery and the break item. The decision log labels those rows "Building", but the Building queue is disabled in these games: the players snapshots (250-tick steps) show Building as
			// queue_disabled, while RABuilding is busy with the same items at the same ticks (g06 g07 g09 g10 g12). So the stretches are RABuilding's. The count assumes the refinery is buildable
			// in that queue inside each window; that is not logged at event level (open). g13 has no players log, so its row rests on the decision log alone.
			// The largest counted total is 100 (g12), against the 750 release.
			var refinery = new[] { 1757, 1337, 1293, 1269, 1293, 1465 };
			var breaks = new[] { 2485, 2149, 2053, 2101, 2053, 2209 };
			var free = new[]
			{
				new[] { 1757, 1765, 2293, 2313, 2461, 2485 },
				new[] { 1337, 1345, 1869, 1885, 2133, 2149 },
				new[] { 1293, 1305, 1481, 1501, 2029, 2053 },
				new[] { 1269, 1285, 1465, 1473, 2089, 2101 },
				new[] { 1293, 1309, 1489, 1513, 2025, 2053 },
				new[] { 1465, 1473, 2009, 2037, 2201, 2209 },
			};
			var expected = new[] { 50, 0, 50, 0, 100, 0 };
			for (var g = 0; g < expected.Length; g++)
			{
				var counted = RunClock(refinery[g], breaks[g], free[g], 750);
				Assert.That(counted, Is.EqualTo(expected[g]), "row " + (g + 1));
				Assert.That(counted, Is.LessThan(750), "row " + (g + 1));
			}
		}

		[Test]
		public void TheFreeQueueCheckLoopsOverEveryBuildingCategory()
		{
			var r2 = Source(Dir + "BaseBuilderQueueManagerCA.Ref2First.cs");
			var start = r2.IndexOf("bool Ref2FreeQueueFor(string name)", StringComparison.Ordinal);
			var end = r2.IndexOf("string Ref2Personality()", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			Assert.That(end, Is.GreaterThan(start));
			var body = r2.Substring(start, end - start);
			Assert.That(body, Does.Contain("foreach (var category in baseBuilder.Info.BuildingQueues)"));
			Assert.That(body, Does.Contain("foreach (var queue in AIUtils.FindQueues(player, category))"));
			Assert.That(body, Does.Not.Contain("FindQueues(player, \"Building\")"), "the Building category alone is not enough");
			Assert.That(body, Does.Contain("queue.BuildableItems()"), "a queue that cannot build the refinery does not count");
			Assert.That(body, Does.Contain("queue.AllQueued()"), "the contents, not the catalogue");
			Assert.That(body, Does.Not.Contain("AllItems()"));
			Assert.That(body, Does.Contain("if (canBuild && empty)"));
		}

		[Test]
		public void TheBypassFollowsTheHoldOnlyWhileTheStandClockIsOnAndTheOriginalGuardStaysAfterIt()
		{
			var r2 = Source(Dir + "BaseBuilderQueueManagerCA.Ref2First.cs");
			var bypass = r2.IndexOf("if (baseBuilder.Ref2StandClockArmed && !baseBuilder.Ref2FloorArmed && (baseBuilder.Ref2RadarArmed || baseBuilder.Ref2Prod2Armed))", StringComparison.Ordinal);
			var guard = r2.IndexOf("if (!baseBuilder.Ref2FloorArmed)\n", StringComparison.Ordinal);
			Assert.That(bypass, Is.GreaterThan(0));
			Assert.That(guard, Is.GreaterThan(bypass), "the switch block sits before the original guard");
			Assert.That(r2.Split("if (!baseBuilder.Ref2FloorArmed)\n").Length - 1, Is.EqualTo(1), "the original guard is unchanged and appears once");
			Assert.That(r2, Does.Contain("return Ref2First.OutranksIntervalWait(Ref2Due(holdNames.Contains), refineryCount);"));
		}

		[Test]
		public void TheGenericTierNamesBuildingAndRABuildingAsBuildingCategories()
		{
			var ai = Source("packaging/ai.yaml");
			Assert.That(ai.Split("\n\t\tBuildingQueues: Building, RABuilding\n").Length - 1, Is.EqualTo(1), "one generic line; the classic line also names BuildingAddons and does not match");
		}

		[Test]
		public void TheWiringIsInTheSourceWhereTheRowNeedsIt()
		{
			var bb = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			var r2 = Source(Dir + "BaseBuilderQueueManagerCA.Ref2First.cs");
			var ai = Source("packaging/ai.yaml");

			Assert.That(bb, Does.Contain("public readonly bool Ref2StandClock = false;"), "off in code");
			Assert.That(bb, Does.Contain("public bool Ref2StandClockArmed => Info.Ref2StandClock && Ref2StallArmed && !ablateRef2StandClock.Off(player, AblationIds.Ref2StandClock);"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("ref2_stand_clock"));

			// the restart sits before the outer bound, so the bound counts from the restarted DueSince
			var restart = r2.IndexOf("baseBuilder.Ref2StandClockArmed && !baseBuilder.Ref2StandSeen", StringComparison.Ordinal);
			var bound = r2.IndexOf("if (Ref2First.BoundExpired(baseBuilder.Ref2DueSince, now, b.Ref2FirstBoundTicks))", StringComparison.Ordinal);
			Assert.That(restart, Is.GreaterThan(0));
			Assert.That(bound, Is.GreaterThan(restart));
			Assert.That(r2, Does.Contain("Ref2First.StallCountVerdict(due, standing > 0, startable, queueFree)"));
			Assert.That(r2, Does.Contain("if (!baseBuilder.Ref2StandClockArmed && Ref2First.StallExpired(baseBuilder.Ref2StartableSince, now, b.Ref2StallTicks))"), "the old clock runs only while the new one is off");
			Assert.That(r2.Split("baseBuilder.Ref2StartableSince = ").Length - 1, Is.EqualTo(1), "still one write site");
			Assert.That(r2, Does.Not.Contain("Cancel"), "nothing is cancelled");
			Assert.That(ai.Split("\t\tRef2StandClock: true\n").Length - 1, Is.EqualTo(1), "armed once, in the generic tier");
		}
	}
}
