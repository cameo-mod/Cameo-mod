#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class DepotOne01Test
	{
		[TestCase("shipyard", false)]
		[TestCase("starport", true)]
		public void ProducersAndDepotsHaveIndependentLimits(string producer, bool marked)
		{
			var factory = BuildingStartLedger.Pool(producer, BuildingStartLedger.IsDepot(marked, true, true, true, false));
			var depot = BuildingStartLedger.Pool("pad", BuildingStartLedger.IsDepot(true, true, false, false, false));
			var second = BuildingStartLedger.Pool("garage", BuildingStartLedger.IsDepot(false, true, true, false, false));
			var ledger = new BuildingStartLedger();
			ledger.Begin();
			ledger.Count(factory);
			Assert.That(BuildingStartLedger.BelowLimit(ledger.Total(depot), 1), Is.True);
			ledger.Begin();
			ledger.Count(depot);
			Assert.That(BuildingStartLedger.BelowLimit(ledger.Total(factory), 1), Is.True);
			Assert.That(BuildingStartLedger.BelowLimit(ledger.Total(second), 1), Is.False);
			Assert.That(BuildingStartLedger.IsDepot(true, true, true, true, false), Is.False);
			Assert.That(BuildingStartLedger.IsDepot(false, true, true, false, true), Is.False);
			Assert.That(BuildingStartLedger.IsDepot(false, true, false, false, false), Is.False);
		}

		[Test]
		public void TwoSweepsThenQueueBirthAndLoss()
		{
			var l = new BuildingStartLedger();
			var order = new object();
			var yard = new object();
			var head = new object();
			var pool = BuildingStartLedger.Pool("yard-a-pad", true);
			Assert.That(BuildingStartLedger.Pool("yard-b-pad", true), Is.EqualTo(pool));
			Assert.That(BuildingStartLedger.Pool("air-factory", false), Is.Not.EqualTo(pool));
			l.Begin();
			l.Reserve(order, yard, pool, 5498);
			Assert.That(l.Total(pool), Is.EqualTo(1));
			l.Begin();
			l.Finish(5526, 75, _ => true);
			Assert.That(l.Total(pool), Is.EqualTo(1));
			l.Resolve(order, true, 5529);
			l.Begin();
			l.Visible(yard, head, pool);
			l.Visible(yard, head, pool);
			Assert.That(l.Total(pool), Is.EqualTo(1));
			l.Begin();
			l.Count(pool);
			Assert.That(l.Total(pool), Is.EqualTo(1));
			l.Begin();
			Assert.That(l.Total(pool), Is.Zero);
		}

		[Test]
		public void OldQueueEntryAndOtherProducerCannotConsumeTheNewReceipt()
		{
			var l = new BuildingStartLedger();
			var a = new object();
			var b = new object();
			var old = new object();
			var order = new object();
			l.Begin();
			l.Visible(a, old, "limited");
			l.Reserve(order, a, "limited", 10);
			l.Resolve(order, true, 11);
			l.Begin();
			l.Visible(a, old, "limited");
			l.Visible(b, new object(), "limited");
			Assert.That(l.Total("limited"), Is.EqualTo(3));
			l.Visible(a, new object(), "limited");
			Assert.That(l.Total("limited"), Is.EqualTo(3));
			l.Begin();
			Assert.That(l.Total("limited"), Is.Zero, "cancelled queues");
		}

		[Test]
		public void RefusalProducerLossAndLostReceiptAreBounded()
		{
			var l = new BuildingStartLedger();
			var a = new object();
			var b = new object();
			var first = new object();
			var second = new object();
			l.Begin();
			l.Reserve(first, a, "pad", 1);
			l.Reserve(second, b, "pad", 1);
			l.Resolve(first, false, 2);
			l.Resolve(first, false, 3);
			Assert.That(l.Total("pad"), Is.EqualTo(1));
			l.Finish(4, 75, q => q != b);
			Assert.That(l.Total("pad"), Is.Zero);
			l.Reserve(new object(), a, "pad", 5);
			l.Finish(80, 75, _ => true);
			Assert.That(l.Total("pad"), Is.EqualTo(1));
			l.Finish(81, 75, _ => true);
			Assert.That(l.Total("pad"), Is.Zero);
		}
	}
}
