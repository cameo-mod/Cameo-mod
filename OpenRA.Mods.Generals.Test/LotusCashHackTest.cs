#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Black Lotus Steal Cash (retail SpecialAbilityBlackLotusStealCashHack): amount, cap, timeline and what aborts it.</summary>
	[TestFixture]
	public sealed class LotusCashHackTest
	{
		[TestCase(1000, 5000, 1000)]
		[TestCase(1000, 1000, 1000)]
		[TestCase(1000, 640, 640)]
		[TestCase(1000, 0, 0)]
		[TestCase(1000, -50, 0)]
		public void ItTakesTheSmallerOfTheAmountAndTheVictimsFunds(int amount, int funds, int expected)
		{
			Assert.That(LotusCashHackRules.Stolen(amount, funds), Is.EqualTo(expected));
		}

		[TestCase(true, true, true, true, true)]
		[TestCase(false, true, true, true, false)]
		[TestCase(true, false, true, true, false)]
		[TestCase(true, true, false, true, false)]
		[TestCase(true, true, true, false, false)]
		public void ATargetIsValidOnlyWhenAliveInTheWorldHostileAndOfTheType(bool alive, bool inWorld, bool rel, bool type, bool expected)
		{
			Assert.That(LotusCashHackRules.Valid(alive, inWorld, rel, type), Is.EqualTo(expected));
		}

		static int Run(LotusHackClock c, int maxTicks, out LotusHackEvent last, bool alive = true, bool detectable = true)
		{
			last = LotusHackEvent.None;
			var n = 0;
			while (n < maxTicks && c.Phase != LotusHackPhase.Done)
			{
				n++;
				var e = c.Tick(alive, detectable);
				if (e != LotusHackEvent.None)
					last = e;
			}

			return n;
		}

		[Test]
		public void TheFullHackRunsUnpackPrepareTriggerPackInOrder()
		{
			var c = new LotusHackClock(202, 180, 174);
			var seen = new System.Collections.Generic.List<LotusHackEvent>();
			for (var i = 0; i < 2000 && c.Phase != LotusHackPhase.Done; i++)
			{
				var e = c.Tick(true, true);
				if (e != LotusHackEvent.None)
					seen.Add(e);
			}

			Assert.That(seen, Is.EqualTo(new[] { LotusHackEvent.Unpacked, LotusHackEvent.Prepared, LotusHackEvent.Triggered, LotusHackEvent.Finished }));
			Assert.That(c.Cancelled, Is.False);
		}

		[Test]
		public void TheCashLandsOnTheTickAfterUnpackAndPrepareHaveRun()
		{
			var c = new LotusHackClock(202, 180, 174);
			var ticks = 0;
			LotusHackEvent e;
			do
			{
				ticks++;
				e = c.Tick(true, true);
			}
			while (e != LotusHackEvent.Triggered && ticks < 2000);

			Assert.That(ticks, Is.EqualTo(202 + 180 + 1));
		}

		[Test]
		public void TheWholeHackTakesUnpackPlusPreparePlusTriggerPlusPackTicks()
		{
			var c = new LotusHackClock(202, 180, 174);
			Assert.That(Run(c, 5000, out var last), Is.EqualTo(202 + 180 + 1 + 174));
			Assert.That(last, Is.EqualTo(LotusHackEvent.Finished));
		}

		[Test]
		public void ATargetThatDiesWhileUnpackingSendsTheLotusToPackWithNothingTaken()
		{
			var c = new LotusHackClock(10, 10, 7);
			for (var i = 0; i < 4; i++)
				c.Tick(true, true);

			Assert.That(c.Tick(false, true), Is.EqualTo(LotusHackEvent.Aborted));
			Assert.That(c.Cancelled, Is.True);
			Assert.That(c.Phase, Is.EqualTo(LotusHackPhase.Pack));
			var packed = 0;
			LotusHackEvent e;
			do
			{
				packed++;
				e = c.Tick(true, true);
			}
			while (e != LotusHackEvent.Finished && packed < 100);

			Assert.That(packed, Is.EqualTo(7));
		}

		[Test]
		public void AStealthedTargetAbortsTheHackBeforePreparationIsComplete()
		{
			var c = new LotusHackClock(3, 3, 3);
			c.Tick(true, true);
			c.Tick(true, true);
			c.Tick(true, true);
			Assert.That(c.Phase, Is.EqualTo(LotusHackPhase.Prepare));
			Assert.That(c.Tick(true, false), Is.EqualTo(LotusHackEvent.Aborted));
		}

		[Test]
		public void AStealthedTargetDoesNotStopTheHackOnceItHasPrepared()
		{
			var c = new LotusHackClock(2, 2, 2);
			for (var i = 0; i < 4; i++)
				c.Tick(true, true);

			Assert.That(c.Phase, Is.EqualTo(LotusHackPhase.Trigger));
			Assert.That(c.Tick(true, false), Is.EqualTo(LotusHackEvent.Triggered));
			Assert.That(c.Cancelled, Is.False);
		}

		[Test]
		public void ATargetThatDiesAtTheTriggerTickTakesNothing()
		{
			var c = new LotusHackClock(2, 2, 2);
			for (var i = 0; i < 4; i++)
				c.Tick(true, true);

			Assert.That(c.Tick(false, false), Is.EqualTo(LotusHackEvent.Aborted));
			Assert.That(c.Cancelled, Is.True);
		}

		[Test]
		public void ThePlayerCanInterruptOnlyBeforePreparationIsDone()
		{
			var c = new LotusHackClock(2, 2, 2);
			Assert.That(c.CanInterrupt, Is.True);
			for (var i = 0; i < 4; i++)
				c.Tick(true, true);

			Assert.That(c.CanInterrupt, Is.False);
		}

		[Test]
		public void ZeroLengthPhasesStillTakeOneTickEach()
		{
			var c = new LotusHackClock(0, 0, 0);
			Assert.That(Run(c, 100, out _), Is.EqualTo(4));
		}

		[Test]
		public void TheRetailNumbersAreTheDefaults()
		{
			var i = new LotusCashHackPowerInfo();
			Assert.That(i.Amount, Is.EqualTo(1000));
			Assert.That(i.Range.Length, Is.EqualTo(6144));
			Assert.That(i.UnpackTicks, Is.EqualTo(202));
			Assert.That(i.PrepareTicks, Is.EqualTo(180));
			Assert.That(i.PackTicks, Is.EqualTo(174));
			Assert.That(i.Experience, Is.EqualTo(40));
		}
	}
}
