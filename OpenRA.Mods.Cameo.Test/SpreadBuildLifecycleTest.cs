#region Copyright & License Information
/*
 * Copyright 2015- OpenRA.Mods.AS Developers (see AUTHORS)
 * This file is a part of a third-party plugin for OpenRA, which is
 * free software. It is made available to you under the terms of the
 * GNU General Public License as published by the Free Software
 * Foundation. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// TACMAP-SPIKE-01 S1 (Orchestrator ruling, Luna FIX): the spread build runs from the first build, with no full-map work in any
	// tick. Driven the way Rebuild and BotTick drive it: at fill start the bridge footprint snapshot (setup) is taken, then one
	// slice per world tick; every cell visit counts, setup included. TopologyReady only when the fill is done.
	// The module itself needs a World, which this test project does not provide, so the lifecycle is simulated over the same classes.
	[TestFixture]
	public sealed class SpreadBuildLifecycleTest
	{
		const int Count = 12;
		const int Unit = 3;

		static IEnumerable<CPos> Cells() => Enumerable.Range(0, Count).Select(i => new CPos(i, 0));

		sealed class Outcome
		{
			public int Ticks;
			public int MaxVisitsInATick;
			public int Restarts;
			public bool Ready;
			public bool[] Published;
		}

		// footprint: the bridge actor footprint cells, snapshotted at fill start (setup visits, counted in that tick).
		// terrainBridge: the terrain bridge cells, recorded as the cursor visits them.
		static Outcome Run(bool[] live, int[] footprint, int[] terrainBridge, Action<int> beforeTick)
		{
			var outcome = new Outcome { Published = new bool[Count] };
			SpreadFillRun run = null;
			var snapshot = new bool[Count];
			var setupVisits = 0;

			while (!outcome.Ready && outcome.Ticks < 1000)
			{
				beforeTick(outcome.Ticks);
				outcome.Ticks++;

				var visits = 0;
				if (run == null)
				{
					// fill start: the footprint snapshot is an actor query; each footprint cell is one visit of setup work
					var watch = new HashSet<int>(footprint);
					setupVisits = watch.Count;
					run = new SpreadFillRun(Cells(), c => live[c.X], c => watch.Contains(c.X) || terrainBridge.Contains(c.X));
					visits += setupVisits;
				}

				var result = run.Advance(Unit, (c, p) => { snapshot[c.X] = p; visits++; });
				outcome.MaxVisitsInATick = Math.Max(outcome.MaxVisitsInATick, visits);

				if (result == SpreadFillRun.StepResult.Restart)
				{
					outcome.Restarts++;
					run = null; // the partial snapshot is dropped; TopologyReady stays false
					continue;
				}

				if (result == SpreadFillRun.StepResult.Done)
				{
					outcome.Ready = true;
					Array.Copy(snapshot, outcome.Published, Count);
				}
			}

			return outcome;
		}

		[Test]
		public void TheFillRunsAcrossTicksAndNoTickDoesTheWholeFill()
		{
			var live = Enumerable.Repeat(true, Count).ToArray();
			var footprint = new[] { 4, 9 };
			var outcome = Run(live, footprint, new[] { 2 }, _ => { });

			Assert.That(outcome.Ready, Is.True, "TopologyReady after the fill completes");
			// Tick 1 = setup (footprint snapshot) + the first slice of 3 cells. Ticks 2-4 = the remaining slices of 3 (cells 3..11).
			// Tick 5 = the cursor's closing MoveNext (returns false, visits nothing); Done is set only there, so completion costs one extra tick.
			Assert.That(outcome.Ticks, Is.EqualTo(Count / Unit + 1), "12 cells in slices of 3 = 4 visiting ticks (setup shares tick 1), plus 1 closing tick where the cursor reports Done");
			Assert.That(outcome.MaxVisitsInATick, Is.LessThanOrEqualTo(Unit + footprint.Length), "every visit in a tick is counted, setup included");
			Assert.That(outcome.Restarts, Is.Zero);
			Assert.That(outcome.Published, Is.EqualTo(live));
		}

		[Test]
		public void ARecordedBridgeFlipMidFillRestartsAndPublishesTheLiveState()
		{
			var live = Enumerable.Repeat(true, Count).ToArray();
			var outcome = Run(live, new[] { 4, 9 }, new[] { 2 }, tick =>
			{
				if (tick == 1)
					live[2] = false; // the terrain bridge at cell 2, already recorded in the first slice, goes down
			});

			Assert.That(outcome.Restarts, Is.EqualTo(1), "the flip of a recorded bridge restarts the fill once");
			Assert.That(outcome.Ready, Is.True);
			Assert.That(outcome.Published, Is.EqualTo(live), "the published snapshot is the post-flip state, not the mixed partial one");
		}

		[Test]
		public void AFlipOfAFootprintCellNotYetVisitedIsReadLiveWithoutARestart()
		{
			var live = Enumerable.Repeat(true, Count).ToArray();
			var outcome = Run(live, new[] { 4, 9 }, new[] { 2 }, tick =>
			{
				if (tick == 1)
					live[9] = false; // cell 9 is visited later (tick 3): its value is read then, so nothing was mixed
			});

			Assert.That(outcome.Restarts, Is.Zero);
			Assert.That(outcome.Ready, Is.True);
			Assert.That(outcome.Published, Is.EqualTo(live));
		}
	}
}
