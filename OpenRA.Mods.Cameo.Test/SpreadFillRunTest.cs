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
	// TACMAP-SPIKE-01 S1, Luna FIX (a): the passability prefill must not publish a snapshot that mixes states from before and after
	// a bridge changed mid-fill. The bridge state is the watched signature; a change restarts the run.
	[TestFixture]
	public sealed class SpreadFillRunTest
	{
		const int Count = 10;
		const int Watched = 3;

		static CPos[] Cells() => Enumerable.Range(0, Count).Select(i => new CPos(i, 0)).ToArray();

		[Test]
		public void AFillWithNoChangeRunsToDoneInUnitSteps()
		{
			var live = Enumerable.Repeat(true, Count).ToArray();
			var run = new SpreadFillRun(new TopologyPassabilityCursor(Cells(), c => live[c.X]), () => live[Watched] ? 1 : 0);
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
		}

		[Test]
		public void ABridgeChangingMidFillRestartsTheRun()
		{
			var live = Enumerable.Repeat(true, Count).ToArray();
			var run = new SpreadFillRun(new TopologyPassabilityCursor(Cells(), c => live[c.X]), () => live[Watched] ? 1 : 0);
			var written = new bool[Count];

			Assert.That(run.Advance(3, (c, p) => written[c.X] = p), Is.EqualTo(SpreadFillRun.StepResult.Advanced));
			live[Watched] = false; // the bridge at the watched cell goes down after the first slice
			Assert.That(run.Advance(3, (c, p) => written[c.X] = p), Is.EqualTo(SpreadFillRun.StepResult.Restart),
				"the partial snapshot is not valid: the run restarts instead of finishing");
		}

		[Test]
		public void ARestartStepVisitsNoMoreCells()
		{
			var live = Enumerable.Repeat(true, Count).ToArray();
			var visits = 0;
			var run = new SpreadFillRun(new TopologyPassabilityCursor(Cells(), c => live[c.X]), () => live[Watched] ? 1 : 0);
			run.Advance(3, (c, p) => visits++);
			var before = visits;
			live[Watched] = false;

			Assert.That(run.Advance(3, (c, p) => visits++), Is.EqualTo(SpreadFillRun.StepResult.Restart));
			Assert.That(visits, Is.EqualTo(before), "a restart step reads no cells");
		}

		[Test]
		public void AChangeOutsideTheWatchedBridgesDoesNotRestart()
		{
			var live = Enumerable.Repeat(true, Count).ToArray();
			var run = new SpreadFillRun(new TopologyPassabilityCursor(Cells(), c => live[c.X]), () => live[Watched] ? 1 : 0);
			var written = new bool[Count];

			Assert.That(run.Advance(3, (c, p) => written[c.X] = p), Is.EqualTo(SpreadFillRun.StepResult.Advanced));
			live[7] = false; // not a watched bridge: the signature is unchanged, the fill continues as before
			SpreadFillRun.StepResult result;
			do
			{
				result = run.Advance(3, (c, p) => written[c.X] = p);
			}
			while (result == SpreadFillRun.StepResult.Advanced);

			Assert.That(result, Is.EqualTo(SpreadFillRun.StepResult.Done));
		}

		[Test]
		public void AFreshRunAfterARestartPublishesTheLiveState()
		{
			var live = Enumerable.Repeat(true, Count).ToArray();
			var first = new SpreadFillRun(new TopologyPassabilityCursor(Cells(), c => live[c.X]), () => live[Watched] ? 1 : 0);
			first.Advance(3, (c, p) => { });
			live[Watched] = false;
			Assert.That(first.Advance(3, (c, p) => { }), Is.EqualTo(SpreadFillRun.StepResult.Restart));

			// the caller drops the partial run and starts again: the new run captures the current bridge state
			var written = new bool[Count];
			var second = new SpreadFillRun(new TopologyPassabilityCursor(Cells(), c => live[c.X]), () => live[Watched] ? 1 : 0);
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
