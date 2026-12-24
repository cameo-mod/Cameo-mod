#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PROTOSS-STALL-FIX-01: the watchdog handoff sequence for a READY refinery, as pure decisions.
	[TestFixture]
	public class RefineryReadyPolicy01Test
	{
		const int Retries = 3;

		[TestCase(1)]
		[TestCase(2)]
		[TestCase(3)]
		public void HandoffsWithinTheRetriesLeaveTheRefineryReady(int handoffs)
		{
			Assert.That(RefineryReadyPolicy.OnWatchdogHandoff(handoffs, Retries, true),
				Is.EqualTo(RefineryReadyAction.RetryNextSweep));
		}

		[Test]
		public void SpentRetriesStartTheWholeAreaSearch()
		{
			Assert.That(RefineryReadyPolicy.OnWatchdogHandoff(Retries + 1, Retries, true),
				Is.EqualTo(RefineryReadyAction.WholeAreaSearch));
		}

		[Test]
		public void SpentRetriesWithTheWholeAreaSearchOffHoldVisibly()
		{
			// With the whole-area search off there is no proof to cancel on, so the hold stays visible.
			Assert.That(RefineryReadyPolicy.OnWatchdogHandoff(Retries + 1, Retries, false),
				Is.EqualTo(RefineryReadyAction.HoldVisible));
		}

		[Test]
		public void AFoundCellPlacesTheRefineryWhetherOrNotThePassIsComplete()
		{
			Assert.That(RefineryReadyPolicy.OnWholeAreaResult(true, false), Is.EqualTo(RefineryReadyAction.PlaceFound));
			Assert.That(RefineryReadyPolicy.OnWholeAreaResult(true, true), Is.EqualTo(RefineryReadyAction.PlaceFound));
		}

		[Test]
		public void AnIncompletePassKeepsSearching()
		{
			Assert.That(RefineryReadyPolicy.OnWholeAreaResult(false, false), Is.EqualTo(RefineryReadyAction.WholeAreaSearch));
		}

		[Test]
		public void ACompletePassWithNoCellCancelsWithARefund()
		{
			Assert.That(RefineryReadyPolicy.OnWholeAreaResult(false, true), Is.EqualTo(RefineryReadyAction.CancelRefund));
		}

		[Test]
		public void TheCancelProofDoesNotDependOnTheGapRow()
		{
			// The decision takes no PlaceGap input: a complete pass with no cell cancels whether or not the gap row is armed.
			Assert.That(RefineryReadyPolicy.OnWholeAreaResult(false, true), Is.EqualTo(RefineryReadyAction.CancelRefund));
		}

		[Test]
		public void AReadyAssimilatorWithNoLegalCellLetsTheQueueMoveOn()
		{
			// Fixture: queue [Assimilator READY, Power], no legal refinery cell anywhere.
			var queue = new List<string> { "assimilator", "power" };
			var actions = new List<RefineryReadyAction>();
			var handoffs = 0;

			// Three retries leave it READY, then the whole-area search starts.
			for (var i = 0; i < Retries; i++)
			{
				handoffs++;
				actions.Add(RefineryReadyPolicy.OnWatchdogHandoff(handoffs, Retries, true));
			}

			handoffs++;
			actions.Add(RefineryReadyPolicy.OnWatchdogHandoff(handoffs, Retries, true));

			// Two incomplete whole-area passes, then the complete one.
			actions.Add(RefineryReadyPolicy.OnWholeAreaResult(false, false));
			actions.Add(RefineryReadyPolicy.OnWholeAreaResult(false, false));
			var last = RefineryReadyPolicy.OnWholeAreaResult(false, true);
			actions.Add(last);

			Assert.That(actions, Is.EqualTo(new List<RefineryReadyAction>
			{
				RefineryReadyAction.RetryNextSweep,
				RefineryReadyAction.RetryNextSweep,
				RefineryReadyAction.RetryNextSweep,
				RefineryReadyAction.WholeAreaSearch,
				RefineryReadyAction.WholeAreaSearch,
				RefineryReadyAction.WholeAreaSearch,
				RefineryReadyAction.CancelRefund,
			}));

			// The engine cancels the READY refinery and refunds it, so the power plant is next.
			if (last == RefineryReadyAction.CancelRefund)
				queue.RemoveAt(0);

			Assert.That(queue, Is.EqualTo(new List<string> { "power" }));
		}
	}
}
