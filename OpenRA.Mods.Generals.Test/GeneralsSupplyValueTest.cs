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
	/// <summary>
	/// Retail income: a Generals supply truck, Chinook and worker trip pays its retail value (EA GameData ValuePerSupplyBox 75; ChinaVehicleSupplyTruck MaxBoxes 4 = 300;
	/// AmericaVehicleChinook MaxBoxes 8 = 600; GLAInfantryWorker MaxBoxes 1 = 75) whatever resource the map carries, and the Supply Lines (+60 on a full Chinook load, AmericaAir.ini UpgradedSupplyBoost)
	/// and Worker Shoes (+8 on a worker load, GLAInfantry.ini) upgrades pay at their retail sizes.
	/// The trips are run the way Harvester.cs delivers: one call per bale (BaleUnloadAmount units), each through the dock's value arithmetic with the carried fraction.
	/// </summary>
	[TestFixture]
	public sealed class GeneralsSupplyValueTest
	{
		// every resource value of rules/player.yaml ResourceValues
		static readonly int[] ResourceValues = { 30, 35, 40, 45, 25, 50, 20, 15, 75 };

		static int Trip(int capacity, int baleUnits, int dockHundredths, int resourceValue, params int[] percents)
		{
			decimal carry = 0;
			var total = 0;
			for (var left = capacity; left > 0; left -= baleUnits)
			{
				var n = left < baleUnits ? left : baleUnits;
				total += GeneralsSupplyValue.Pay(n, GeneralsSupplyValue.UnitHundredths(dockHundredths, resourceValue), percents, carry, out carry);
			}

			return total;
		}

		[TestCaseSource(nameof(ResourceValues))]
		public void ChinaSupplyTruckPaysThreeHundredOnAnyResource(int resourceValue)
		{
			Assert.That(Trip(6, 1, 5000, resourceValue), Is.EqualTo(300));
		}

		[TestCaseSource(nameof(ResourceValues))]
		public void UsaChinookWithCapacityTwelvePaysSixHundredOnAnyResource(int resourceValue)
		{
			Assert.That(Trip(12, 1, 5000, resourceValue), Is.EqualTo(600));
		}

		[TestCaseSource(nameof(ResourceValues))]
		public void GlaWorkerPaysSeventyFiveOnAnyResource(int resourceValue)
		{
			Assert.That(Trip(2, 2, 3750, resourceValue), Is.EqualTo(75));
		}

		[TestCaseSource(nameof(ResourceValues))]
		public void GlaWorkerDeliveringOneUnitAtATimeStillAddsUpToSeventyFive(int resourceValue)
		{
			Assert.That(Trip(2, 1, 3750, resourceValue), Is.EqualTo(75));
		}

		[TestCaseSource(nameof(ResourceValues))]
		public void SupplyLinesAddsSixtyToAFullChinookLoad(int resourceValue)
		{
			Assert.That(Trip(12, 1, 5000, resourceValue, 110), Is.EqualTo(660));
		}

		[TestCaseSource(nameof(ResourceValues))]
		public void WorkerShoesAddsEightToAWorkerLoad(int resourceValue)
		{
			Assert.That(Trip(2, 2, 3750, resourceValue, 111), Is.EqualTo(83));
		}

		[Test]
		public void TheSupplyTruckHasNoUpgradeBonus()
		{
			Assert.That(Trip(6, 1, 5000, 30), Is.EqualTo(Trip(6, 1, 5000, 30, 100)));
		}

		[TestCase(30, 180)]
		[TestCase(25, 150)]
		[TestCase(75, 450)]
		public void WithoutADockValueTheMapResourceIsPaidAsTheStockRefineryDoes(int resourceValue, int expected)
		{
			Assert.That(Trip(6, 1, 0, resourceValue), Is.EqualTo(expected));
		}

		[Test]
		public void TwoModifiersMultiplyAsTheEngineDoes()
		{
			Assert.That(Trip(12, 1, 5000, 30, 110, 150), Is.EqualTo(990));
		}

		[Test]
		public void TheCarriedFractionIsNeverLostOrInvented()
		{
			decimal carry = 0;
			var total = 0;
			for (var i = 0; i < 40; i++)
				total += GeneralsSupplyValue.Pay(1, 3333, null, carry, out carry);

			Assert.That(total, Is.EqualTo(1333));
			Assert.That(carry, Is.GreaterThanOrEqualTo(0m).And.LessThan(1m));
		}

		[Test]
		public void StorageRuleReducesTheCountUntilThePaymentFits()
		{
			Assert.That(GeneralsSupplyValue.FitCount(6, 5000, null, 0m, 120), Is.EqualTo(2));
			Assert.That(GeneralsSupplyValue.FitCount(6, 5000, null, 0m, 1000), Is.EqualTo(6));
			Assert.That(GeneralsSupplyValue.FitCount(6, 5000, null, 0m, 0), Is.EqualTo(0));
		}
	}
}
