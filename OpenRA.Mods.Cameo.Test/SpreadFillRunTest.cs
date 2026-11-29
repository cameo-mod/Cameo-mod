#region Copyright & License Information
/*
 * Copyright 2015- OpenRA.Mods.AS Developers (see AUTHORS)
 * This file is a part of a third-party plugin for OpenRA, which is
 * free software. It is made available to you under the terms of the
 * GNU General Public License as published by the Free Software
 * Foundation. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// TACMAP-SPIKE-01 S1, Luna FIX (a) / Orchestrator ruling: a watched cell is recorded as the fill visits it, and every step
	// re-checks the recorded cells before visiting more. A flip of a recorded cell restarts the run; a flip of an unvisited
	// cell is read live later, so it needs no restart.
	[TestFixture]
	public sealed class SpreadFillRunTest
	{
		const int Count = 10;
		const int Watched = 3;

		static IEnumerable<CPos> Cells() => Enumerable.Range(0, Count).Select(i => new CPos(i, 0));

		static SpreadFillRun Run(bool[] live) =>
			new SpreadFillRun(Cells(), c => live[c.X], c => c.X == Watched);

		[Test]
		public void AFillWithNoChangeRunsToDoneInUnitSteps()
		{
			var live = Enumerable.Repeat(true, Count).ToArray();
			var run = Run(live);
			var written = new bool[Count];

			var steps = 0;
			SpreadFillRun.StepResult result;
			do
			{
				result = run.Advance(3, (c, p) => written[c.X] = p);
				steps++;
			}
			while (result == SpreadFillRun.StepResult.Advanced);

			Assert.That(result, Is.EqualTo(SpreadFillRun.StepResult.Done));
			Assert.That(steps, Is.EqualTo(4), "10 cells in units of 3: 3 + 3 + 3 + 1");
			Assert.That(written, Is.EqualTo(live));
			Assert.That(run.WatchedCount, Is.EqualTo(1), "only the watched cell is recorded");
		}

		[Test]
		public void AFlipOfARecordedWatchedCellMidFillRestartsTheRun()
		{
			var live = Enumerable.Repeat(true, Count).ToArray();
			var run = Run(live);
			var visits = 0;

			Assert.That(run.Advance(3, (c, p) => visits++), Is.EqualTo(SpreadFillRun.StepResult.Advanced));
			live[Watched] = false; // the recorded bridge cell goes down after its visit
			var before = visits;
			Assert.That(run.Advance(3, (c, p) => visits++), Is.EqualTo(SpreadFillRun.StepResult.Restart),
				"the partial snapshot mixes states: the run restarts");
			Assert.That(visits, Is.EqualTo(before), "a restart step visits no cells");
		}

		[Test]
		public void AFlipOfAnUnwatchedCellDoesNotRestart()
		{
			var live = Enumerable.Repeat(true, Count).ToArray();
			var run = Run(live);
			var written = new bool[Count];

			Assert.That(run.Advance(3, (c, p) => written[c.X] = p), Is.EqualTo(SpreadFillRun.StepResult.Advanced));
			live[7] = false; // not watched: read live when visited, no restart
			SpreadFillRun.StepResult result;
			do
			{
				result = run.Advance(3, (c, p) => written[c.X] = p);
			}
			while (result == SpreadFillRun.StepResult.Advanced);

			Assert.That(result, Is.EqualTo(SpreadFillRun.StepResult.Done));
			Assert.That(written, Is.EqualTo(live));
		}

		[Test]
		public void AFlipOfAnUnvisitedWatchedCellIsReadLiveWithoutARestart()
		{
			var live = Enumerable.Repeat(true, Count).ToArray();
			var run = Run(live);
			var written = new bool[Count];

			Assert.That(run.Advance(3, (c, p) => written[c.X] = p), Is.EqualTo(SpreadFillRun.StepResult.Advanced));
			live[Watched] = false; // the watched cell is not visited yet: it is recorded only when visited
			var result = SpreadFillRun.StepResult.Advanced;
			while (result == SpreadFillRun.StepResult.Advanced)
				result = run.Advance(3, (c, p) => written[c.X] = p);

			Assert.That(result, Is.EqualTo(SpreadFillRun.StepResult.Done));
			Assert.That(written, Is.EqualTo(live));
		}

		[Test]
		public void AFreshRunAfterARestartPublishesTheLiveState()
		{
			var live = Enumerable.Repeat(true, Count).ToArray();
			var first = Run(live);
			first.Advance(3, (c, p) => { });
			live[Watched] = false;
			Assert.That(first.Advance(3, (c, p) => { }), Is.EqualTo(SpreadFillRun.StepResult.Restart));

			// the caller drops the partial run and starts again: the new run reads the current state
			var written = new bool[Count];
			var second = Run(live);
			SpreadFillRun.StepResult result;
			do
			{
				result = second.Advance(3, (c, p) => written[c.X] = p);
			}
			while (result == SpreadFillRun.StepResult.Advanced);

			Assert.That(result, Is.EqualTo(SpreadFillRun.StepResult.Done));
			Assert.That(written, Is.EqualTo(live), "the published snapshot matches the live state, not the discarded partial one");
		}
	}
}
