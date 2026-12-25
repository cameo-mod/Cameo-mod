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
	/// <summary>Retail's Strategy Center battle plans: unpack, in force, pack, then the next one.</summary>
	[TestFixture]
	public sealed class BattlePlanTest
	{
		// ticks until the next event, or -1 when none comes within the limit
		static int Until(BattlePlanMachine machine, BattlePlanEvent wanted, int limit = 1000)
		{
			for (var i = 1; i <= limit; i++)
				if (machine.Tick() == wanted)
					return i;

			return -1;
		}

		[Test]
		public void NothingHappensWithoutAPick()
		{
			var m = new BattlePlanMachine(175, 175);
			Assert.That(Until(m, BattlePlanEvent.Started), Is.EqualTo(-1));
			Assert.That(m.Phase, Is.EqualTo(BattlePlanPhase.Idle));
		}

		[Test]
		public void APlanIsInForceAfterItsUnpackTime()
		{
			var m = new BattlePlanMachine(175, 175);
			m.Choose("bombard");
			Assert.That(Until(m, BattlePlanEvent.Started), Is.EqualTo(176));
			Assert.That(m.Current, Is.EqualTo("bombard"));
		}

		[Test]
		public void ChangingDropsTheOldPlanAtOnceAndStartsTheNewOneAfterPackingAndUnpacking()
		{
			var m = new BattlePlanMachine(175, 175);
			m.Choose("bombard");
			Until(m, BattlePlanEvent.Started);
			m.Choose("holdline");
			Assert.That(Until(m, BattlePlanEvent.Ended), Is.EqualTo(1));
			Assert.That(Until(m, BattlePlanEvent.Started), Is.EqualTo(175 + 1 + 175));
			Assert.That(m.Current, Is.EqualTo("holdline"));
		}

		[Test]
		public void AskingForThePlanInForceDoesNothing()
		{
			var m = new BattlePlanMachine(175, 175);
			m.Choose("search");
			Until(m, BattlePlanEvent.Started);
			m.Choose("search");
			Assert.That(Until(m, BattlePlanEvent.Ended), Is.EqualTo(-1));
		}

		[Test]
		public void APickMadeWhileUnpackingFollowsTheFirstPlan()
		{
			var m = new BattlePlanMachine(175, 175);
			m.Choose("bombard");
			m.Tick();
			m.Choose("search");
			Assert.That(Until(m, BattlePlanEvent.Started), Is.GreaterThan(0));
			Assert.That(m.Current, Is.EqualTo("bombard"));
			Assert.That(Until(m, BattlePlanEvent.Ended), Is.EqualTo(1));
			Assert.That(Until(m, BattlePlanEvent.Started), Is.GreaterThan(0));
			Assert.That(m.Current, Is.EqualTo("search"));
		}
	}
}
