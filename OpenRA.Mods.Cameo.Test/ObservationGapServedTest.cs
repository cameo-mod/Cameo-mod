#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * It is made available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// R_OBS_GAP_01 47cb4f3a C2 + C4 (behaviour): "served" needs the scout near the building and is judged only at the retarget; a served region cools for
	// RetargetTicks, an unserved one for the learned cool-off; the N2 signals judge only the learned window. Driven through ScoutRegionCooloff's helpers
	// (ScanServed, EndLook, RetargetDue, Pick) on a grid RegionMemory and fog records, the same calls the module makes.
	[TestFixture]
	public sealed class ObservationGapServedTest
	{
		const int RetargetTicks = 750;
		const int Learned = 3000;
		const int Vision = 6;

		// Three grid regions in a row: 0 (x 0..19), 1 (x 20..39), 2 (x 40..59).
		static RegionMemory Regions() => new(new CPos(0, 0), new CPos(59, 19), 20);

		static ObservedActor Building(int x, int y, int firstSeen, int lastSeen) =>
			new() { Building = true, Location = new CPos(x, y), FirstSeenTick = firstSeen, LastSeenTick = lastSeen };

		static bool Served(RegionMemory regions, IEnumerable<ObservedActor> records, int region, int assignedTick, CPos scout,
			ScoutRegionCooloff cooloff, out int downFirstSeen)
		{
			var served = false;
			downFirstSeen = -1;
			var hasWindow = cooloff.TryGet(region, out var window);
			ScoutRegionCooloff.ScanServed(records, regions.IndexOf, region, assignedTick, scout, Vision, hasWindow, window, ref served, ref downFirstSeen);
			return served;
		}

		[Test]
		public void ABuildingInStandingViewDoesNotServeAFarScout()
		{
			// An allied unit keeps the building at (30, 10) in view: its LastSeenTick is refreshed every rebuild. The scout is still at (2, 2).
			var regions = Regions();
			var cooloff = new ScoutRegionCooloff();
			for (var tick = 150; tick <= 700; tick += 50)
			{
				var records = new[] { Building(30, 10, 0, tick) };
				Assert.That(Served(regions, records, 1, 100, new CPos(2, 2), cooloff, out _), Is.False, $"tick {tick}");
			}

			// The scout arrived near it: served.
			Assert.That(Served(regions, new[] { Building(30, 10, 0, 800) }, 1, 100, new CPos(27, 10), cooloff, out _), Is.True);
		}

		[Test]
		public void ServedNeedsASightingAfterTheAssignmentInTheTargetRegion()
		{
			var regions = Regions();
			var cooloff = new ScoutRegionCooloff();
			var scout = new CPos(30, 10);
			Assert.That(Served(regions, new[] { Building(30, 10, 50, 50) }, 1, 100, scout, cooloff, out _), Is.False, "old memory, not refreshed");
			Assert.That(Served(regions, new[] { Building(30, 10, 50, 120) }, 1, 100, scout, cooloff, out _), Is.True, "re-seen after the assignment");
			Assert.That(Served(regions, new[] { Building(30, 10, 120, 120) }, 1, 100, scout, cooloff, out _), Is.True, "first seen after the assignment");
			Assert.That(Served(regions, new[] { Building(30, 10, 120, 120) }, 0, 100, scout, cooloff, out _), Is.False, "another region");
			var unit = Building(30, 10, 120, 120);
			unit.Building = false;
			Assert.That(Served(regions, new[] { unit }, 1, 100, scout, cooloff, out _), Is.False, "only a building serves");
		}

		[Test]
		public void ServedNeverShortensTheRetargetWait()
		{
			// The gate has no "served" input: a moving scout keeps its target until RetargetTicks, an idle one is retargeted at once (master rule).
			Assert.That(ScoutRegionCooloff.RetargetDue(false, 100, RetargetTicks, 150), Is.False);
			Assert.That(ScoutRegionCooloff.RetargetDue(false, 100, RetargetTicks, 849), Is.False);
			Assert.That(ScoutRegionCooloff.RetargetDue(false, 100, RetargetTicks, 850), Is.True);
			Assert.That(ScoutRegionCooloff.RetargetDue(true, 100, RetargetTicks, 150), Is.True);
		}

		[Test]
		public void AServedTargetReplacesItsWindowWithAShortCooloffAndAnUnservedOneStartsTheLearnedOne()
		{
			var cooloff = new ScoutRegionCooloff();

			// Unserved at 850: the learned window starts.
			Assert.That(cooloff.EndLook(1, 100, false, -1, 850, Learned, RetargetTicks, out _), Is.EqualTo(ScoutRegionCooloff.Signal.None));
			Assert.That(cooloff.TryGet(1, out var w), Is.True);
			Assert.That((w.Start, w.End, w.Learned), Is.EqualTo((850, 3850, true)));

			// Re-assigned at 4000 (150 after the window ended), served at 4750 by a building first seen at 2000 (inside the learned window): down signal, and the
			// learned window is gone, replaced by the short served cool-off.
			Assert.That(cooloff.EndLook(1, 4000, true, 2000, 4750, Learned, RetargetTicks, out var previous), Is.EqualTo(ScoutRegionCooloff.Signal.Down));
			Assert.That((previous.Start, previous.End), Is.EqualTo((850, 3850)));
			Assert.That(cooloff.TryGet(1, out w), Is.True);
			Assert.That((w.Start, w.End, w.Learned), Is.EqualTo((4750, 5500, false)));
			Assert.That(cooloff.IsCooling(1, 5499), Is.True);
			Assert.That(cooloff.IsCooling(1, 5500), Is.False);
		}

		[Test]
		public void TheSignalsJudgeOnlyTheLearnedWindow()
		{
			var cooloff = new ScoutRegionCooloff();

			// A served cool-off (not learned) ending at 1500; re-assigned at 1600, not served at 2350: no up signal (the knob did not set that window).
			cooloff.EndLook(2, 0, true, -1, 750, Learned, RetargetTicks, out _);
			Assert.That(cooloff.EndLook(2, 1600, false, -1, 2350, Learned, RetargetTicks, out _), Is.EqualTo(ScoutRegionCooloff.Signal.None));

			// That started a learned window 2350..5350; re-assigned at 5400 and again not served at 6150: up signal.
			Assert.That(cooloff.EndLook(2, 5400, false, -1, 6150, Learned, RetargetTicks, out _), Is.EqualTo(ScoutRegionCooloff.Signal.Up));

			// A down candidate only counts against a learned window.
			var served = new ScoutRegionCooloff();
			served.EndLook(0, 0, true, -1, 750, Learned, RetargetTicks, out _);
			var regions = Regions();
			served.TryGet(0, out var w);
			var hit = false;
			var down = -1;
			ScoutRegionCooloff.ScanServed(new[] { Building(5, 5, 900, 2000) }, regions.IndexOf, 0, 1800, new CPos(5, 6), Vision, true, w, ref hit, ref down);
			Assert.That(hit, Is.True);
			Assert.That(down, Is.EqualTo(-1));
		}

		[Test]
		public void ABuildingInStandingViewDoesNotMakeTheScoutBounceBetweenTwoRegions()
		{
			// The review's case, run scan by scan (50 ticks) for 6000 ticks: regions 1 and 2 each hold a building an ally keeps in view; region 0 is the scout's
			// stale alternative; the scout stays near its start. Every target change is at least RetargetTicks after the previous one.
			var regions = Regions();
			var cooloff = new ScoutRegionCooloff();
			var scratch = new HashSet<int>();
			var scout = new CPos(10, 10);
			int target = -1, assigned = -1, lastChange = -RetargetTicks;
			var changes = 0;
			for (var tick = 0; tick <= 6000; tick += 50)
			{
				var records = new[] { Building(30, 10, 0, tick), Building(50, 10, 0, tick) };
				if (target >= 0)
				{
					if (!ScoutRegionCooloff.RetargetDue(false, assigned, RetargetTicks, tick))
						continue;

					var served = Served(regions, records, target, assigned, scout, cooloff, out var down);
					Assert.That(served, Is.False, "the far scout never serves a region another unit keeps in view");
					cooloff.EndLook(target, assigned, served, down, tick, Learned, RetargetTicks, out _);
				}

				var taken = new HashSet<int>();
				var t = tick;
				var next = ScoutRegionCooloff.Pick(ex => ScoutBotModule.PickScoutRegion(regions, scout, ex, i => 1000, i => i == 0 ? 0 : 5000, i => 0),
					taken, cooloff, t, i => true, scratch);
				if (next != target)
				{
					Assert.That(tick - lastChange, Is.GreaterThanOrEqualTo(RetargetTicks), $"change at {tick}");
					lastChange = tick;
					changes++;
				}

				target = next;
				assigned = tick;
			}

			Assert.That(changes, Is.LessThanOrEqualTo(6000 / RetargetTicks + 1));
		}
	}
}
