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

using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Retail remote charges: eight of one's own, one per target, set off together, gone with the planter.</summary>
	[TestFixture]
	public sealed class RemoteChargeTest
	{
		// a target is any object; Gone stands for dead or sold, Cell for where a vehicle is now
		sealed class Thing
		{
			public bool Gone;
			public int Cell;
		}

		static RemoteChargeList<Thing> Loaded(int count, out Thing[] things)
		{
			var list = new RemoteChargeList<Thing>();
			things = Enumerable.Range(0, count).Select(_ => new Thing()).ToArray();
			foreach (var t in things)
				list.Add(t, 8);

			return list;
		}

		[Test]
		public void TheNinthChargeIsRefused()
		{
			var list = Loaded(8, out _);
			Assert.That(list.Add(new Thing(), 8), Is.False);
			Assert.That(list.Count, Is.EqualTo(8));
		}

		[Test]
		public void TheSameTargetTakesOneCharge()
		{
			var list = Loaded(1, out var things);
			Assert.That(list.Add(things[0], 8), Is.False);
			Assert.That(list.Count, Is.EqualTo(1));
		}

		[Test]
		public void APlanterThatDiesTakesItsChargesWithIt()
		{
			var list = Loaded(3, out _);
			list.Clear();
			Assert.That(list.TakeAll(), Is.Empty);
		}

		[Test]
		public void ADeadOrSoldTargetFreesItsCharge()
		{
			var list = Loaded(8, out var things);
			things[2].Gone = true;
			list.Prune(t => t.Gone);
			Assert.That(list.Count, Is.EqualTo(7));
			Assert.That(list.Add(new Thing(), 8), Is.True);
		}

		[Test]
		public void AChargeStaysOnAVehicleThatMoves()
		{
			var list = Loaded(1, out var things);
			things[0].Cell = 40;
			list.Prune(t => t.Gone);
			Assert.That(list.TakeAll().Single().Cell, Is.EqualTo(40));
		}

		[Test]
		public void DetonatingOnePlantersChargesLeavesTheOthersCharges()
		{
			var selected = Loaded(2, out var things);
			var other = new RemoteChargeList<Thing>();
			Assert.That(other.Add(things[0], 8), Is.True, "two planters may each charge one target");
			Assert.That(selected.TakeAll(), Has.Count.EqualTo(2));
			Assert.That(selected.Count, Is.Zero);
			Assert.That(other.Count, Is.EqualTo(1));
		}
	}
}
