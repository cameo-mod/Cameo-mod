#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// SPEC_2026-10-05_econ_logistics Part B: the pure rules behind BU_harvester_logistics.
	[TestFixture]
	public class HarvesterLogisticsTest
	{
		[Test]
		public void ReservationScalesWithFieldCellsAndHonoursCap()
		{
			Assert.That(HarvesterLogistics.Reservation(0, 4, 4), Is.EqualTo(0));
			Assert.That(HarvesterLogistics.Reservation(3, 4, 4), Is.EqualTo(1));
			Assert.That(HarvesterLogistics.Reservation(16, 4, 4), Is.EqualTo(4));
			Assert.That(HarvesterLogistics.Reservation(17, 4, 4), Is.EqualTo(4));
			Assert.That(HarvesterLogistics.Reservation(17, 4, 0), Is.EqualTo(5));
			Assert.That(HarvesterLogistics.Reservation(17, 4, -1), Is.EqualTo(5));
		}

		[Test]
		public void ReservationNeverDividesByZero()
		{
			Assert.That(HarvesterLogistics.Reservation(50, 0, 4), Is.EqualTo(0));
			Assert.That(HarvesterLogistics.Reservation(50, -3, 4), Is.EqualTo(0));
		}

		// Native fixture for the proposed field-capacity helper. Resource quantities
		// and delivery throughput share one planning horizon; no world reads here.
		[TestCase(0, 0, true, 30, 8, 0, 1)]
		[TestCase(0, 120, true, 30, 8, 0, 1)]
		[TestCase(0, 0, false, 30, 8, 0, 0)]
		[TestCase(0, 120, true, 30, 0, 0, 0)]
		[TestCase(600, 120, true, 150, 8, 0, 5)]
		[TestCase(600, 120, true, 150, 3, 0, 3)]
		[TestCase(600, 120, true, 150, 8, 2, 2)]
		[TestCase(600, 0, false, 150, 8, -1, 4)]
		[TestCase(31, 0, false, 30, 8, 0, 2)]
		[TestCase(int.MaxValue, int.MaxValue, true, 1, int.MaxValue, 0, int.MaxValue)]
		public void SustainableCapacityRespectsStockRegrowthAndService(int stock, int growth,
			bool renewable, int throughput, int service, int cap, int expected)
		{
			Assert.That(HarvesterLogistics.TryFieldCapacity(true, stock, true, growth,
				renewable, throughput, service, cap, out var desired), Is.True);
			Assert.That(desired, Is.EqualTo(expected));
		}

		[TestCase(false, 0, true, 0, true, 30, 8)]
		[TestCase(true, 0, false, 0, true, 30, 8)]
		[TestCase(true, -1, true, 0, true, 30, 8)]
		[TestCase(true, 100, true, -1, true, 30, 8)]
		[TestCase(true, 100, true, 1, false, 30, 8)]
		[TestCase(true, 100, true, 0, false, 0, 8)]
		[TestCase(true, 100, true, 0, false, 30, -1)]
		public void UnknownOrInvalidCapacityCannotAuthorizeRedistribution(bool stockKnown, int stock,
			bool growthKnown, int growth, bool renewable, int throughput, int service)
		{
			Assert.That(HarvesterLogistics.TryFieldCapacity(stockKnown, stock, growthKnown, growth,
				renewable, throughput, service, 0, out var desired), Is.False);
			Assert.That(desired, Is.Zero, "Sentinel only: caller must honor false.");
		}

		[TestCase(5, 2, 1, 2)]
		[TestCase(5, 2, 3, 0)]
		[TestCase(5, 6, 2, 0)]
		[TestCase(1, 0, 1, 0)]
		[TestCase(int.MaxValue, int.MaxValue, int.MaxValue, 0)]
		public void IncomingAssignmentsConsumeVacancies(int desired, int assigned, int incoming, int expected)
		{
			Assert.That(HarvesterLogistics.UnfilledCapacity(desired, assigned, incoming), Is.EqualTo(expected));
		}

		[Test]
		public void MarginBlocksBelowTheBandAndPassesAtIt()
		{
			Assert.That(HarvesterLogistics.MarginPasses(100, 124, 25), Is.False);
			Assert.That(HarvesterLogistics.MarginPasses(100, 125, 25), Is.True);
			Assert.That(HarvesterLogistics.MarginPasses(100, 90, 25), Is.False);
			Assert.That(HarvesterLogistics.MarginPasses(200, 260, 25), Is.True);
		}

		[Test]
		public void MarginAcceptsAnyNonEmptyFieldFromADepletedOne()
		{
			Assert.That(HarvesterLogistics.MarginPasses(0, 0, 25), Is.False);
			Assert.That(HarvesterLogistics.MarginPasses(0, 5, 25), Is.True);
			Assert.That(HarvesterLogistics.MarginPasses(-1, 5, 25), Is.True);
		}
	}
}
