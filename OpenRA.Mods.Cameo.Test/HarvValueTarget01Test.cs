#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using Demand = OpenRA.Mods.CA.Traits.HarvesterValueDemandCA;

namespace OpenRA.Mods.Cameo.Test
{
	// HARV-VALUE-TARGET-01 (USER 12-23, game 30e404c2: one refinery stopped at 4 probes of 500 credits, half of the 4000 it should have). The rule is tested
	// as pure numbers, the four sites that use it as text pins.
	[TestFixture]
	public sealed class HarvValueTarget01Test
	{
		const int Prior = 4000;
		const string Dir = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// Starts one harvester after the other until none is wanted.
		static int Built(int cost, long wanted, long live = 0)
		{
			var n = 0;
			while (n < 100 && Demand.Due(live, (long)n * cost, wanted))
				n++;

			return n;
		}

		[TestCase(500, 8)]
		[TestCase(1000, 4)]
		[TestCase(1500, 3)]
		[TestCase(1670, 3)]
		public void OneRefineryGetsItsValueInHarvesters(int cost, int count)
		{
			Assert.That(Built(cost, Demand.Norm(Prior, 1)), Is.EqualTo(count));
		}

		[Test]
		public void TheNormGrowsWithTheRefineriesAndIsNotCutByAFixedLimit()
		{
			Assert.That(Built(500, Demand.Norm(Prior, 3)), Is.EqualTo(24));
			Assert.That(Built(500, Demand.Norm(Prior, 5)), Is.EqualTo(40), "past MaxHarvesters 24 and past HarvesterValueLimit 12000");
			Assert.That(Demand.Norm(Prior, 0), Is.EqualTo(0));
			Assert.That(Demand.Norm(int.MaxValue, 4), Is.EqualTo(4L * int.MaxValue), "the learned knob has no upper bound: no overflow");
		}

		[Test]
		public void AMixedFleetCountsByValue()
		{
			Assert.That(Built(500, Prior, 1000 + 1500), Is.EqualTo(3), "2500 stand, 1500 are missing");
			Assert.That(Built(1000, Prior, 6 * 500), Is.EqualTo(1));
			Assert.That(Demand.Due(2 * 500, 2 * 500, Prior), Is.True, "the count rule stopped here: 4 harvesters");
			Assert.That(Demand.Due(5 * 500, 0, Prior), Is.True, "and its cap here: 5 harvesters");
		}

		[Test]
		public void TheDemandStaysOpenUntilItIsMetAndOpensAgainAfterALoss()
		{
			Assert.That(Demand.Due(3999, 0, Prior), Is.True);
			Assert.That(Demand.Due(4000, 0, Prior), Is.False);
			Assert.That(Demand.Due(3500, 500, Prior), Is.False, "the queued one counts");
			Assert.That(Demand.Due(3500, 0, Prior), Is.True, "lost before it was built, or a truck died");
			Assert.That(Demand.Due(0, 0, Prior), Is.True, "the first harvester");
		}

		[Test]
		public void TheEdgeGoesAboveTheNormByValueWithoutACountCap()
		{
			Assert.That(Demand.Demand(4000, 0, 1200), Is.EqualTo(4000), "nothing seen: the norm, so 8 workers or 4 trucks");
			Assert.That(Demand.Demand(4000, 3000, 1200), Is.EqualTo(4000), "a poorer enemy");
			Assert.That(Demand.Demand(4000, 5000, 1200), Is.EqualTo(6000));
			Assert.That(Built(500, Demand.Demand(4000, 5000, 1200)), Is.EqualTo(12), "the old cap was 5 per refinery");
			Assert.That(Demand.Demand(4000, 40000, 1200), Is.EqualTo(4000 * Demand.EdgeMaxNorms), "the safety bound: one refinery never answers ten");
			Assert.That(Demand.Demand(0, 40000, 1200), Is.EqualTo(0), "no plain refinery");
		}

		[Test]
		public void TheRebuyHoldKeepsTheLiveValue()
		{
			Assert.That(Demand.Held(4000, 2500, true), Is.EqualTo(2500));
			Assert.That(Demand.Due(2500, 0, Demand.Held(4000, 2500, true)), Is.False, "no replacement during the hold");
			Assert.That(Demand.Held(4000, 5000, true), Is.EqualTo(4000), "it never raises the demand");
			Assert.That(Demand.Held(4000, 2500, false), Is.EqualTo(4000));
		}

		[Test]
		public void AHarvesterWithoutAPriceIsNotWantedWithoutEnd()
		{
			Assert.That(Demand.ValueOf(0), Is.EqualTo(Demand.UnpricedValue));
			Assert.That(Demand.ValueOf(500), Is.EqualTo(500));
		}

		[Test]
		public void BelowTheNormNoCashFloorStopsTheFirstStartWithPaygoOff()
		{
			// Sol F1 on e8ce5717: value on, harv_paygo off, one live worker of 500, nothing queued, bank 299 under the old floor of 300, target 4 of the count rule.
			var countDue = HarvesterPlan.TargetDue(1, 0, 4, 299, 300, recoverLastHarvester: true);
			Assert.That(countDue, Is.False, "the count rule keeps its floor");
			Assert.That(Demand.FirstStart(true, countDue, 500, 0, 4000), Is.True, "by value the bank is not read");
			Assert.That(Demand.FirstStart(false, countDue, 500, 0, 4000), Is.False, "row off: the count rule, as before");
			Assert.That(Demand.FirstStart(true, true, 4000, 0, 4000), Is.False, "the norm is met, whatever the count says");
			Assert.That(Demand.FirstStart(true, true, 2500, 0, Demand.Held(4000, 2500, true)), Is.False, "the rebuy hold still stops it");

			var part = Source(Dir + "UnitBuilderBotModuleCA.HarvesterTarget.cs");
			var due = part.IndexOf("due = HarvesterValueDemandCA.FirstStart(harvesterByValue, due, harvesterValue.Live, harvesterQueuedValue, harvesterValue.Norm);", StringComparison.Ordinal);
			Assert.That(due, Is.GreaterThan(0));
			Assert.That(part.IndexOf("if (harvestersLive > 0 && YardCashHold())", StringComparison.Ordinal), Is.GreaterThan(due), "the dead yard hold stays behind it");
			Assert.That(Source(Dir + "UnitBuilderBotModuleCA.HarvValueTarget01.cs"), Does.Not.Contain("HarvesterTargetMinCash").And.Not.Contain("CashLedger"));
		}

		[Test]
		public void TheModuleOwnsTheDemandAndSpawnerRefineriesAddNothing()
		{
			var glue = Source(Dir + "HarvesterBotModuleCA.HarvValueTarget01.cs");
			Assert.That(glue, Does.Contain("Info.HarvesterValueTarget && HarvRefineryCapOn && HarvCountByTraitOn && !ablateValueTarget.Off(player, AblationIds.HarvValueTarget01);"));
			Assert.That(glue, Does.Contain("var plain = -OwnSpawnerRefineries();"));
			Assert.That(glue, Does.Contain("if (plain <= 0)\n\t\t\t\treturn false;"), "a spawner economy keeps the old path");
			Assert.That(glue, Does.Contain("HarvesterProducersCA.CountsAsHarvester(a.Info)"), "by trait, no slaves");
			Assert.That(glue, Does.Contain("HarvesterValueDemandCA.Norm(HarvesterValuePerRefineryNow(), plain)"), "the existing learned value");

			var module = Source(Dir + "HarvesterBotModuleCA.cs");
			Assert.That(module, Does.Contain("if (!ValueDemandAdmits(valueDemand, numHarvesters, limit))\n\t\t\t\t\t\treturn;"));
			Assert.That(module, Does.Contain("harvCountTooLow |= byValue;"), "HarvestersPerRefinery and AdditionalHarvesters no longer stop the request");
			Assert.That(Regex.Matches(module, @"HarvesterRefineryCap\.Knob").Count, Is.EqualTo(1), "one read of the learned value");
		}

		[Test]
		public void TheUnitBuilderAsksTheSameDemandAtEverySite()
		{
			var part = Source(Dir + "UnitBuilderBotModuleCA.HarvesterTarget.cs");
			var hold = part.IndexOf("harvesterModule.NoteLiveHarvesters(harvestersLive);", StringComparison.Ordinal);
			var read = part.IndexOf("harvesterByValue = harvesterModule.TryValueDemand(out harvesterValue);", StringComparison.Ordinal);
			Assert.That(hold, Is.GreaterThan(0));
			Assert.That(read, Is.GreaterThan(hold), "the rebuy hold reads the live count first");
			Assert.That(part, Does.Contain("if (harvesterByValue)\n\t\t\t\tharvesterPlainQuota = int.MaxValue;"), "below the norm no plain quota makes it wait");
			Assert.That(part, Does.Contain("if (harvesterByValue)\n\t\t\t\tover = HarvesterValueMet();"), "the refusal at the cap");
			Assert.That(part, Does.Contain("harvesterQueuedValue += harvesterModule.HarvesterValueOf(name);"), "a start counts at once");

			var glue = Source(Dir + "UnitBuilderBotModuleCA.HarvValueTarget01.cs");
			Assert.That(glue, Does.Contain("!HarvesterValueDemandCA.Due(harvesterValue.Live, harvesterQueuedValue, harvesterValue.Demand)"), "refused only at the demand");
			Assert.That(glue, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid HarvValueRow("));
		}

		[Test]
		public void OffInCodeArmedOnceForTheGenericBotAndNeverForClassic()
		{
			Assert.That(new HarvesterBotModuleCAInfo().HarvesterValueTarget, Is.False);
			Assert.That(AblationIds.HarvValueTarget01, Is.EqualTo("harv_value_target_01"));

			var yaml = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(yaml, "\n\t\tHarvesterValueTarget: true\n").Count, Is.EqualTo(1));
			var generic = yaml.IndexOf("\tHarvesterBotModuleCA@generic:\n", StringComparison.Ordinal);
			var classic = yaml.IndexOf("\tHarvesterBotModuleCA@classic:\n", StringComparison.Ordinal);
			var armed = yaml.IndexOf("\t\tHarvesterValueTarget: true\n", StringComparison.Ordinal);
			Assert.That(armed, Is.GreaterThan(generic));
			Assert.That(armed, Is.LessThan(classic));
		}
	}
}
