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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class TargetPrioCyclingTest
	{
		static void Sample(CyclingVisit visit, int tick, bool visible, int x, int hp = 340)
		{
			visit.Start();
			if (visible)
				visit.Observe(1, new WPos(x, 0, 0), default, tick, hp);

			visit.Observe(2, new WPos(80, 0, 0), default, tick, 1000);
			visit.FinishObservations(tick, 350);
		}

		static TargetPrioAllocator Plan(CyclingVisit visit, int count, bool alternative)
		{
			var a = new TargetPrioAllocator();
			a.Reset(count, 2);
			a.Interval = 10;
			a.Horizon = 40;
			a.MarginPermille = 1000;
			a.TargetId[0] = 1;
			a.TargetId[1] = 2;
			a.Need[0] = a.Need[1] = 100;
			a.Strength[0] = a.Strength[1] = 1000;
			visit.BeginGroup(count);
			for (var i = 0; i < count; i++)
			{
				a.ShooterId[i] = (uint)(100 + i);
				a.PreviousTargetId[i] = 1;
				// Reset marks every impact unreachable. Both pairs must qualify before the pursuit mask.
				a.Impact[TargetPrioAllocator.Pair(i, 0)] = 20;
				a.Volley[TargetPrioAllocator.Pair(i, 0)] = 100;
				visit.Pair(i, 0, false, true);
				if (alternative)
				{
					a.Impact[TargetPrioAllocator.Pair(i, 1)] = 1;
					a.Volley[TargetPrioAllocator.Pair(i, 1)] = 100;
					visit.Pair(i, 1, true, false);
				}

				visit.Filter(i, 0, a);
			}

			a.Plan();
			return a;
		}

		[TestCase(0, 20, 40, 0)]
		[TestCase(101, 20, 0, 6)]
		[TestCase(101, 20, 10, 11)]
		[TestCase(101, 20, 20, int.MaxValue)]
		[TestCase(101, 20, 21, int.MaxValue)]
		public void ClosingTimeUsesRelativeSpeed(int gap, int speed, int withdrawal, int ticks)
		{
			Assert.That(CyclingVisit.ClosingTicks(gap, speed, withdrawal), Is.EqualTo(ticks));
		}

		[TestCase(true)]
		[TestCase(false)]
		public void OnlyOneOwnerOnTheWithdrawalVisit(bool stillVisible)
		{
			var visit = new CyclingVisit();
			Sample(visit, 10, true, 100);
			Sample(visit, 20, stillVisible, 209);
			// Inject the old pair even on the loss visit. No stale evidence may mask it.
			Plan(visit, 1, true);
			var masked = visit.MaskedTarget(100, out _);
			// SQUAD-TARGET-VIEW-02 section 5 owns only the loss transition.
			var lostTargetViewOwns = !stillVisible;
			Assert.That(masked ^ lostTargetViewOwns, Is.True);
			Assert.That(visit.Speed(1), Is.EqualTo(stillVisible ? 10 : 0));
			Sample(visit, 30, true, 309);
			Assert.That(visit.Speed(1), Is.EqualTo(stillVisible ? 10 : 0));
		}

		[Test]
		public void FullStationaryAlternativeReleasesTheOtherShooter()
		{
			var visit = new CyclingVisit();
			Sample(visit, 10, true, 100);
			Sample(visit, 20, true, 200);
			var a = Plan(visit, 2, true);
			Assert.That(new[] { a.Assigned[0], a.Assigned[1] }, Is.EquivalentTo(new[] { 1, -1 }));
			var free = a.Assigned[0] < 0 ? 0 : 1;
			Assert.That(visit.Release(a.ShooterId[free], out var refused), Is.True);
			Assert.That(refused, Is.EqualTo(1u));
			Assert.That(visit.Allows(a.ShooterId[free], 1), Is.False);
			Assert.That(visit.Allows(a.ShooterId[free], 2), Is.True);
			Assert.That(visit.Allows(a.ShooterId[free], 3), Is.True);
		}

		[Test]
		public void MaskOnlyRemovesPreviousPursuitPair()
		{
			var visit = new CyclingVisit();
			Sample(visit, 10, true, 100);
			Sample(visit, 20, true, 200);
			var a = new TargetPrioAllocator();
			a.Reset(1, 3);
			a.ShooterId[0] = 100;
			a.TargetId[0] = 1;
			a.Volley[0] = a.Volley[1] = a.Volley[2] = 100;
			visit.BeginGroup(1);
			visit.Pair(0, 0, false, true);
			visit.Pair(0, 1, true, false);
			visit.Pair(0, 2, false, false);
			visit.Filter(0, 0, a);
			Assert.That(a.Volley[0], Is.Zero);
			Assert.That(a.Volley[1], Is.EqualTo(100));
			Assert.That(a.Volley[2], Is.EqualTo(100));
		}

		[Test]
		public void LoneTargetAndSkippedVisitDoNotMask()
		{
			var visit = new CyclingVisit();
			Sample(visit, 10, true, 100);
			Sample(visit, 20, true, 200);
			Plan(visit, 1, false);
			Assert.That(visit.Masked, Is.Zero);
			visit.Start();
			Sample(visit, 40, true, 400);
			Assert.That(visit.Speed(1), Is.Zero);
		}

		[TestCase(true, 0)]
		[TestCase(false, 100)]
		public void SecondaryHorizonRespectsTheSameTier(bool sameTier, int expected)
		{
			var visit = new CyclingVisit();
			Sample(visit, 10, true, 100);
			Sample(visit, 20, true, 200);
			var sec = new TargetPrioSecondary();
			sec.Reset(1, 2);
			sec.ShooterId[0] = 100;
			sec.TargetId[0] = 1;
			sec.TargetId[1] = 2;
			sec.TargetGroup[1] = sameTier ? 0 : 1;
			sec.Volley[0] = sec.Volley[1] = 100;
			visit.BeginGroup(1);
			visit.Pair(0, 0, false, true);
			visit.Pair(0, 1, true, false);
			visit.FilterSecondary(0, sec, 2);
			Assert.That(sec.Volley[0], Is.EqualTo(expected));
			Assert.That(sec.Volley[1], Is.EqualTo(100));
		}

		[TestCase(300, 0)]
		[TestCase(301, -1)]
		[TestCase(350, -1)]
		[TestCase(351, 1)]
		[TestCase(400, 1)]
		[TestCase(401, 0)]
		public void SamplingBandTracksTheThreshold(int hp, int expected)
		{
			Assert.That(CyclingVisit.Band(hp, 350), Is.EqualTo(expected));
			Assert.That(CyclingVisit.Band(hp + 100, 450), Is.EqualTo(expected));
		}
	}
}
