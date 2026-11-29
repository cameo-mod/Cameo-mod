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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// TACMAP-SPIKE-01 S1 (Orchestrator ruling, Luna FIX): the spread build runs from the first build. The module's fill state
	// machine (SpreadFillRun, with the bridge watch taken when the fill starts) is driven here the way Rebuild and BotTick drive it:
	// one slice per world tick, TopologyReady only when the fill is done, and a restart when a watched bridge flips mid-fill.
	// The module itself needs a World, which this test project does not provide, so the lifecycle is simulated over the same classes.
	[TestFixture]
	public sealed class SpreadBuildLifecycleTest
	{
		const int Count = 12;
		const int Unit = 3;

		static CPos[] Cells() => Enumerable.Range(0, Count).Select(i => new CPos(i, 0)).ToArray();

		// The bridge watch: the cells a fill guards (BridgeCandidateCells), folded like FoldBridgeSignature.
		static int Fold(int[] watch, bool[] live)
		{
			var s = 17;
			foreach (var cell in watch)
				s = s * 31 + (live[cell] ? 1 : 0);
			return s;
		}

		sealed class Outcome
		{
			public int Ticks;
			public int MaxVisitsInATick;
			public int Restarts;
			public bool Ready;
			public bool[] Published;
		}

		// One Rebuild call per world tick until the fill publishes. beforeTick runs at the start of each tick (world mutations).
		static Outcome Run(bool[] live, int[] watch, Action<int> beforeTick)
		{
			var outcome = new Outcome { Published = new bool[Count] };
			SpreadFillRun run = null;
			var snapshot = new bool[Count];

			while (!outcome.Ready && outcome.Ticks < 1000)
			{
				beforeTick(outcome.Ticks);
				outcome.Ticks++;

				if (run == null)
					run = new SpreadFillRun(new TopologyPassabilityCursor(Cells(), c => live[c.X]), () => Fold(watch, live));

				var visits = 0;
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
		public void TheFillRunsAcrossTicksWithNoSingleStepDoingTheWholeFill()
		{
			var live = Enumerable.Repeat(true, Count).ToArray();
			var outcome = Run(live, new[] { 4, 9 }, _ => { });

			Assert.That(outcome.Ready, Is.True, "TopologyReady after the fill completes");
			Assert.That(outcome.Ticks, Is.EqualTo(Count / Unit), "12 cells in slices of 3: four ticks");
			Assert.That(outcome.MaxVisitsInATick, Is.LessThanOrEqualTo(Unit), "no tick reads more than one slice");
			Assert.That(outcome.Restarts, Is.Zero, "nothing flipped, so the fill is not restarted");
			Assert.That(outcome.Published, Is.EqualTo(live));
		}

		[Test]
		public void ABridgeFlipMidFillRestartsAndPublishesTheLiveState()
		{
			var live = Enumerable.Repeat(true, Count).ToArray();
			var outcome = Run(live, new[] { 4, 9 }, tick =>
			{
				if (tick == 1)
					live[4] = false; // the watched bridge at cell 4 goes down after the first slice
			});

			Assert.That(outcome.Restarts, Is.EqualTo(1), "the flip restarts the fill once");
			Assert.That(outcome.Ready, Is.True);
			Assert.That(outcome.Published, Is.EqualTo(live), "the published snapshot is the post-flip state, not the mixed partial one");
		}
	}
}
