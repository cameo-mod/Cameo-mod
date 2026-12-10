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
	// R_OBS_GAP_01 47cb4f3a C3 + C4 (behaviour): when every stale region cools, the soonest-ending one is taken only if the normal pick accepts it. Run on the real
	// frontier pick (ScoutFrontierGain + ScoutFrontierMemory: unroutable memory, sector-cap cover, prefilter) and on the real PickScoutRegion.
	[TestFixture]
	public sealed class ObservationGapFallbackTest
	{
		// Four regions on a line, centres 10 cells apart, all stale; grid-backed so the sector cap applies.
		sealed class LineField : IScoutFrontierField
		{
			readonly List<int>[] neighbors;

			public LineField(int count)
			{
				Count = count;
				neighbors = new List<int>[count];
				for (var i = 0; i < count; i++)
				{
					neighbors[i] = new List<int>();
					if (i > 0)
						neighbors[i].Add(i - 1);
					if (i < count - 1)
						neighbors[i].Add(i + 1);
				}
			}

			public int Count { get; }
			public bool GridBacked => true;
			public long Stale(int i) => 1000;
			public long Value(int i) => 1000L * 1000;
			public long Danger(int i) => 0;
			public IReadOnlyList<int> Neighbors(int i) => neighbors[i];
			public CPos Center(int i) => new(i * 10, 0);
		}

		static readonly ScoutFrontierGain.Tunables Tunables = new(500, 1, 6, 1250, 750, 2, 1, 32);

		// The module's frontier pick: cover = the other scouts' targets (never the cooling regions), exclusion = the set the cool-off passes in.
		static int FrontierPick(ScoutFrontierGain frontier, LineField field, ScoutFrontierMemory memory, IEnumerable<int> cover, HashSet<int> excluded, int tick)
		{
			var t = Tunables;
			frontier.BeginCover(field.Count, t.Prefilter);
			foreach (var other in cover)
				frontier.Cover(field, other, t);

			return frontier.Pick(field, new CPos(0, 0), false, CVec.Zero, excluded, memory, tick, t);
		}

		[Test]
		public void AnUnroutableCoolingRegionIsNotTheFallback()
		{
			var field = new LineField(4);
			var frontier = new ScoutFrontierGain();
			var memory = new ScoutFrontierMemory();
			var cooloff = new ScoutRegionCooloff();
			cooloff.Start(0, 0, 3000); // ends 3000
			cooloff.Start(1, 0, 2000); // ends 2000: the soonest, but unroutable
			cooloff.Start(2, 0, 4000);
			cooloff.Start(3, 0, 5000);

			// The scout went idle 10 ticks after its order to region 1: unroutable until 100 + 100.
			memory.RecordVisit(1, 1000, 1000, 10, 100, 100);
			Assert.That(memory.CoolingDown(1, 150), Is.True);

			var taken = new HashSet<int>();
			var region = ScoutRegionCooloff.Pick(ex => FrontierPick(frontier, field, memory, taken, ex, 150), taken, cooloff, 150, i => true, new HashSet<int>(), 32);
			Assert.That(region, Is.EqualTo(0), "the soonest-ending cooling region the normal pick accepts");

			// The old fallback would have returned the unroutable one.
			Assert.That(cooloff.SoonestCooling(150, taken, i => true), Is.EqualTo(1));
		}

		[Test]
		public void ACoolingRegionInsideAnotherScoutsSectorCapIsNotTheFallback()
		{
			var field = new LineField(4);
			var frontier = new ScoutFrontierGain();
			var memory = new ScoutFrontierMemory();
			var cooloff = new ScoutRegionCooloff();
			cooloff.Start(0, 0, 3000);
			cooloff.Start(1, 0, 4000);
			cooloff.Start(2, 0, 2000); // the soonest; within one hop of region 3, which another scout holds

			var taken = new HashSet<int> { 3 };
			var region = ScoutRegionCooloff.Pick(ex => FrontierPick(frontier, field, memory, taken, ex, 100), taken, cooloff, 100, i => true, new HashSet<int>(), 32);
			Assert.That(region, Is.EqualTo(0), "region 2 is sector-blocked by the scout on 3; region 1 ends after region 0");
		}

		[Test]
		public void TheCoolingRegionsAreNeverTreatedAsCover()
		{
			// Cover comes from the scouts' targets only: a cooling region next to the candidate does not block it.
			var field = new LineField(4);
			var frontier = new ScoutFrontierGain();
			var cooloff = new ScoutRegionCooloff();
			cooloff.Start(1, 0, 2000);
			cooloff.Start(2, 0, 3000);
			cooloff.Start(0, 0, 4000);
			cooloff.Start(3, 0, 5000);

			var taken = new HashSet<int>();
			var region = ScoutRegionCooloff.Pick(ex => FrontierPick(frontier, field, new ScoutFrontierMemory(), taken, ex, 100), taken, cooloff, 100, i => true, new HashSet<int>(), 32);
			Assert.That(region, Is.EqualTo(1));
		}

		[Test]
		public void TheFallbackTriesAtMostThePrefilterCount()
		{
			var field = new LineField(4);
			var frontier = new ScoutFrontierGain();
			var memory = new ScoutFrontierMemory();
			var cooloff = new ScoutRegionCooloff();
			cooloff.Start(1, 0, 2000); // unroutable
			cooloff.Start(0, 0, 3000);
			memory.RecordVisit(1, 1000, 1000, 10, 100, 100);

			var taken = new HashSet<int> { 2, 3 };
			Assert.That(ScoutRegionCooloff.Pick(ex => FrontierPick(frontier, field, memory, taken, ex, 150), taken, cooloff, 150, i => true, new HashSet<int>(), 1),
				Is.EqualTo(-1), "one check only, and the first candidate is unroutable");
			Assert.That(ScoutRegionCooloff.Pick(ex => FrontierPick(frontier, field, memory, taken, ex, 150), taken, cooloff, 150, i => true, new HashSet<int>(), 2),
				Is.EqualTo(0));
		}

		[Test]
		public void TheScoutsOwnJustCooledRegionIsNoFallback()
		{
			// C4 / N4: the only stale region is the scout's own target, which it just cooled. It is in `taken` (the scan's set holds every scout's target): -1,
			// and the scout goes back to the pool, as on master.
			var regions = new RegionMemory(new CPos(0, 0), new CPos(19, 9), 10);
			var cooloff = new ScoutRegionCooloff();
			cooloff.Start(0, 850, 3000);
			var taken = new HashSet<int> { 0 };
			Assert.That(cooloff.SoonestCooling(900, taken, i => i == 0), Is.EqualTo(-1));
			Assert.That(ScoutRegionCooloff.Pick(ex => ScoutBotModule.PickScoutRegion(regions, new CPos(0, 0), ex, i => i == 0 ? 1000 : 0, i => 0, i => 0),
				taken, cooloff, 900, i => i == 0, new HashSet<int>()), Is.EqualTo(-1));
		}

		[Test]
		public void ThePlainPickFallbackStillTakesTheSoonestEndingRegion()
		{
			var regions = new RegionMemory(new CPos(0, 0), new CPos(29, 9), 10);
			var cooloff = new ScoutRegionCooloff();
			cooloff.Start(0, 0, 3000);
			cooloff.Start(1, 0, 2500);
			cooloff.Start(2, 0, 2000);
			var taken = new HashSet<int>();
			Assert.That(ScoutRegionCooloff.Pick(ex => ScoutBotModule.PickScoutRegion(regions, new CPos(0, 0), ex, i => 1000, i => 0, i => 0),
				taken, cooloff, 100, i => true, new HashSet<int>()), Is.EqualTo(2));
		}
	}
}
