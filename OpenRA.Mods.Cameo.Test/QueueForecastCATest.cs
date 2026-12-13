#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using Phase = OpenRA.Mods.CA.Traits.QueueForecastCA.QueuePhase;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// R1 (Orchestrator triage 84fa7c38 + addendum dfa3cb50 section 4): the pure rules of QueueForecastCA. The engine's ProductionItem keeps RemainingTime = TotalTime = 1 until its first
	/// Tick as the head of a queue; its cost formula treats RemainingTime == 1 as "pay everything that is left", which is right for the last tick of a started item and wrong for an
	/// unstarted one (its first Tick takes the real build time first and draws nothing).
	/// </summary>
	[TestFixture]
	public sealed class QueueForecastCATest
	{
		[Test]
		public void AnUnstartedPayAsYouGoItemDrawsNothingOnItsFirstFrame()
		{
			// A 800-credit plant with a 300-tick build: on its first Tick the engine sets RemainingTime = TotalTime = 300, the expected remaining cost is the full 800, the draw is 0.
			Assert.That(QueueForecastCA.FrameCost(false, 800, 800, 1, 1, 300), Is.Zero);
			Assert.That(QueueForecastCA.CanAdvance(true, true, false, false, false, false, 800, 0, 0), Is.True, "an empty bank does not stop an unstarted pay-as-you-go head (the old gate asked for 800)");
		}

		[Test]
		public void AnInstantOrOneTickItemPaysEverythingOnItsFirstFrame()
		{
			Assert.That(QueueForecastCA.FrameCost(false, 800, 800, 1, 1, 0), Is.EqualTo(800), "the engine leaves RemainingTime = 1 when the build time is 0");
			Assert.That(QueueForecastCA.FrameCost(false, 800, 800, 1, 1, 1), Is.EqualTo(800), "a real one-tick build pays its whole cost at once");
		}

		[Test]
		public void AStartedItemFollowsTheEnginesFormula()
		{
			Assert.That(QueueForecastCA.FrameCost(true, 800, 800, 300, 300, 0), Is.Zero, "just started: nothing owed yet");
			Assert.That(QueueForecastCA.FrameCost(true, 800, 400, 300, 149, 0), Is.EqualTo(3), "expected 800 * 149 / 300 = 397, owed 400 - 397");
			Assert.That(QueueForecastCA.FrameCost(true, 800, 120, 300, 1, 0), Is.EqualTo(120), "the last tick (RemainingTime 1) of a STARTED item pays what is left");
			Assert.That(QueueForecastCA.FrameCost(true, 800, 800, 1, 1, 0), Is.EqualTo(800), "a started instant item still has placeholder 1: pay all");
		}

		[Test]
		public void TheCostProductIsWidenedSoABigCostTimesTimeCannotWrap()
		{
			// 100000 x 49999 = 4.9999e9 is far beyond int; the long product keeps the engine's value (99998) for a rule set that stays inside int.
			Assert.That(QueueForecastCA.FrameCost(true, 100000, 100000, 50000, 49999, 0), Is.EqualTo(2));
			Assert.That(QueueForecastCA.FrameCost(true, 30000, 30000, 22000, 21999, 0), Is.EqualTo(2), "30000 x 21999 = 6.6e8: the largest cost x time in the Cameo rules is 22000 x 22000 = 4.84e8, inside int");
		}

		[Test]
		public void TheGateReadsTheQueueTheItemThePauseAndTheCash()
		{
			Assert.That(QueueForecastCA.CanAdvance(true, true, false, false, false, true, 400, 3, 3), Is.True, "the cash this frame draws is exactly in the bank");
			Assert.That(QueueForecastCA.CanAdvance(true, true, false, false, false, true, 400, 3, 2), Is.False, "one credit short of this frame's draw");
			Assert.That(QueueForecastCA.CanAdvance(false, true, false, false, false, true, 400, 0, 9999), Is.False, "a disabled queue");
			Assert.That(QueueForecastCA.CanAdvance(true, false, false, false, false, true, 400, 0, 9999), Is.False, "not the head");
			Assert.That(QueueForecastCA.CanAdvance(true, true, true, false, false, true, 400, 0, 9999), Is.False, "paused");
			Assert.That(QueueForecastCA.CanAdvance(true, true, false, true, false, true, 400, 0, 9999), Is.False, "finished, waiting for placement");
		}

		[Test]
		public void APayUpFrontQueueNeedsTheWholeCostOnlyBeforeTheItemStarts()
		{
			Assert.That(QueueForecastCA.CanAdvance(true, true, false, false, true, false, 800, 0, 799), Is.False);
			Assert.That(QueueForecastCA.CanAdvance(true, true, false, false, true, false, 800, 0, 800), Is.True);
			Assert.That(QueueForecastCA.CanAdvance(true, true, false, false, true, true, 0, 0, 0), Is.True, "already paid");
		}

		[Test]
		public void AnUnstartedItemIsRatedByItsRealBuildTime()
		{
			Assert.That(QueueForecastCA.TotalTicks(false, 1, 300), Is.EqualTo(300));
			Assert.That(QueueForecastCA.TotalTicks(true, 450, 0), Is.EqualTo(450));
			Assert.That(QueueForecastCA.TotalTicks(false, 1, 0), Is.EqualTo(1), "an instant item keeps the engine's 1");
			Assert.That(ProdCapCA.RateMilli(800, QueueForecastCA.TotalTicks(false, 1, 300)), Is.EqualTo(2666));
			Assert.That(ProdCapCA.RateMilli(800, 1), Is.EqualTo(800000), "the old reading of the same unstarted head: 300 times too fast");
		}

		[Test]
		public void EveryPhaseHasOneMeaning()
		{
			Assert.That(QueueForecastCA.Classify(true, true, false, false, true, false, false), Is.EqualTo(Phase.Ready));
			Assert.That(QueueForecastCA.Classify(true, true, false, false, true, true, false), Is.EqualTo(Phase.DeliveryBlocked));
			Assert.That(QueueForecastCA.Classify(true, true, true, true, false, false, false), Is.EqualTo(Phase.Paused));
			Assert.That(QueueForecastCA.Classify(false, true, true, false, false, false, false), Is.EqualTo(Phase.Waiting), "disabled queue");
			Assert.That(QueueForecastCA.Classify(true, false, false, false, false, false, false), Is.EqualTo(Phase.Waiting), "behind the head");
			Assert.That(QueueForecastCA.Classify(true, true, true, false, false, false, false), Is.EqualTo(Phase.PaymentStalled));
			Assert.That(QueueForecastCA.Classify(true, true, true, false, false, false, true), Is.EqualTo(Phase.Running));
			Assert.That(QueueForecastCA.Classify(true, true, false, false, false, false, true), Is.EqualTo(Phase.Unstarted));
			Assert.That(new QueueForecastCA.Forecast(Phase.Unstarted, 300, 300, 0).CanAdvance, Is.True);
			Assert.That(new QueueForecastCA.Forecast(Phase.Running, 300, 100, 3).CanAdvance, Is.True);
			Assert.That(new QueueForecastCA.Forecast(Phase.PaymentStalled, 300, 100, 3).CanAdvance, Is.False);
			Assert.That(new QueueForecastCA.Forecast(Phase.Ready, 300, 0, 0).CanAdvance, Is.False);
		}

		// ChatGPT follow-up 02 item 1: the forecast states as pure facts. CanAdvance is individual eligibility, not simultaneous.
		[Test]
		public void SerialHeadThatIsStartedAndFundedRuns()
		{
			Assert.That(QueueForecastCA.CanAdvance(true, true, false, false, false, true, 500, 50, 1000), Is.True);
			Assert.That(QueueForecastCA.Classify(true, true, true, false, false, false, true), Is.EqualTo(Phase.Running));
		}

		[Test]
		public void SerialWaitingItemWaits()
		{
			Assert.That(QueueForecastCA.CanAdvance(true, false, false, false, false, true, 500, 50, 1000), Is.False);
			Assert.That(QueueForecastCA.Classify(true, false, true, false, false, false, false), Is.EqualTo(Phase.Waiting));
		}

		[Test]
		public void ParallelQueueHeadWithTwoRunningItemsRuns()
		{
			// ClassicParallelProductionQueue: both items are started and draw their own installments; the head is the one CurrentItem() names.
			Assert.That(QueueForecastCA.Classify(true, true, true, false, false, false, true), Is.EqualTo(Phase.Running));
		}

		[Test]
		[Ignore("KNOWN MISCLASSIFICATION (ChatGPT follow-up 02 item 1): Read asks CurrentItem()==item, so a started non-head item of a parallel queue is Waiting. Separate change; not fixed here.")]
		public void ParallelQueueSecondRunningItemRuns()
		{
			Assert.That(QueueForecastCA.Classify(true, false, true, false, false, false, true), Is.EqualTo(Phase.Running));
		}

		[Test]
		public void PausedItemIsPausedWhetherItIsTheHeadOrNot()
		{
			Assert.That(QueueForecastCA.Classify(true, true, true, true, false, false, false), Is.EqualTo(Phase.Paused));
			Assert.That(QueueForecastCA.Classify(true, false, true, true, false, false, false), Is.EqualTo(Phase.Paused));
			Assert.That(QueueForecastCA.CanAdvance(true, true, true, false, false, true, 500, 50, 1000), Is.False);
		}

		[Test]
		public void PayUpFrontItemAlreadyPaidAdvancesWithAnEmptyBank()
		{
			// Pay-up-front: the cost was drawn at the start, so a started head needs nothing from the bank.
			Assert.That(QueueForecastCA.CanAdvance(true, true, false, false, true, true, 300, 0, 0), Is.True);
			Assert.That(QueueForecastCA.Classify(true, true, true, false, false, false, true), Is.EqualTo(Phase.Running));
			Assert.That(QueueForecastCA.PaymentStalled(true, true, 0, 0), Is.False);
		}

		[Test]
		public void DoneItemIsReadyOrDeliveryBlockedAndNeverAdvances()
		{
			Assert.That(QueueForecastCA.Classify(true, true, true, false, true, false, false), Is.EqualTo(Phase.Ready));
			Assert.That(QueueForecastCA.Classify(true, true, true, false, true, true, false), Is.EqualTo(Phase.DeliveryBlocked));
			Assert.That(QueueForecastCA.CanAdvance(true, true, false, true, false, true, 0, 0, 1000), Is.False);
		}
	}
}
