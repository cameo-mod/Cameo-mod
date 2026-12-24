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

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// AI_ARCHITECTURE 12.20: the three merged mechanisms' pure rules (building gap, per-field harvester cap, army-first gate).
	[TestFixture]
	public class SpreadRulesTest
	{
		[Test]
		public void GapBufferCoversChebyshevRadiusAroundFootprint()
		{
			var buffer = BuildingGapRule.BufferCells(new[] { new CPos(10, 10) }, 2);
			Assert.That(buffer.Count, Is.EqualTo(25));
			Assert.That(buffer.Contains(new CPos(12, 8)), Is.True);
			Assert.That(buffer.Contains(new CPos(13, 10)), Is.False);
		}

		[Test]
		public void ZeroGapIsEmptyBuffer() => Assert.That(BuildingGapRule.BufferCells(new[] { new CPos(1, 1) }, 0), Is.Empty);

		[Test]
		public void NoAdvisorMeansNoGap() => Assert.That(BuildingGapRule.Resolve(null, false), Is.EqualTo(0));

		[TestCase(0, 500, 20, 8)]
		[TestCase(1, 1000, 20, 4)]
		[TestCase(1, 1500, 20, 4)]
		[TestCase(1, 500, 3, 3)]
		[TestCase(1, 500, 0, 0)]
		[TestCase(2, 500, 20, 16)]
		[TestCase(2, 1000, 20, 8)]
		[TestCase(2, 500, 12, 12)]
		public void ValueAreaCapUsesStandingRefineriesAskingPriceAndOreCells(int refineries, int price, int oreCells, int expected)
		{
			Assert.That(HarvesterFieldCap.ByValue(4000, refineries, price, oreCells), Is.EqualTo(expected));
		}

		static string HarvesterModule() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source",
			"mods", "CA", "Traits", "BotModules", "HarvesterBotModuleCA.cs")).Replace("\r\n", "\n");

		[Test]
		public void FullFieldsStillOfferReachableOreInLoadOrder()
		{
			Assert.That(HarvesterFieldCap.Load(5, true), Is.EqualTo(4));
			Assert.That(HarvesterFieldCap.Load(5, false), Is.EqualTo(5));

			var module = HarvesterModule();
			Assert.That(module, Does.Contain("valueFallback = loads;"));
			Assert.That(module, Does.Contain("if (path.Count == 0 && valueFallback != null)"));
			Assert.That(module, Does.Contain("cells.GroupBy(cell => valueFallback[cell]).OrderBy(group => group.Key)"));
			Assert.That(module, Does.Contain("FindResourcePath(actor.Location, group)"));
			Assert.That(module, Does.Contain("var preferred = HarvSafeOn ? HarvSafeTargets(reachable) : reachable;\n\t\t\t\tpath = FindLeastFilled(preferred);"));
			Assert.That(module, Does.Not.Contain("FindLeastFilled(reachable.Except(preferred))"), "an empty safety result must keep the rebuy hold");
		}

		[Test]
		public void FailedPathCannotSpendAnAssignedWorker()
		{
			var module = HarvesterModule();
			var first = module.IndexOf("var assigned = 0;", StringComparison.Ordinal);
			var last = module.IndexOf("harvesters.RemoveAll(usedHarvs.Contains);", first, StringComparison.Ordinal);
			var loop = module[first..last];

			Assert.That(loop, Does.Contain("harvCount + assigned >= HarvesterFieldCap.ByValue"));
			Assert.That(loop, Does.Contain("if (needHarvs > 1)\n\t\t\t\t\t\t\t\t\tneedHarvs = 1;"));
			Assert.That(Regex.Matches(loop, @"bot\.QueueOrder\(new Order\(""Harvest"".*\n\s*assigned\+\+;").Count, Is.EqualTo(2));
			Assert.That(Regex.Matches(loop, @"assigned\+\+;").Count, Is.EqualTo(2));
		}

		[Test]
		public void FieldCapZeroIsUnlimited()
		{
			Assert.That(HarvesterFieldCap.Saturated(99, 0), Is.False);
			Assert.That(HarvesterFieldCap.Surplus(99, 0), Is.EqualTo(0));
			Assert.That(HarvesterFieldCap.Need(3, 99, 0), Is.EqualTo(3));
		}

		[Test]
		public void FieldCapSaturatesAtCapAndLimitsReceivers()
		{
			Assert.That(HarvesterFieldCap.Saturated(3, 4), Is.False);
			Assert.That(HarvesterFieldCap.Saturated(4, 4), Is.True);
			Assert.That(HarvesterFieldCap.Surplus(6, 4), Is.EqualTo(2));
			Assert.That(HarvesterFieldCap.Need(3, 3, 4), Is.EqualTo(1));
			Assert.That(HarvesterFieldCap.Need(1, 1, 4), Is.EqualTo(1));
		}

		[Test]
		public void CashPoorVoteHasHysteresisAndReleasesWithoutProducer()
		{
			Assert.That(ArmyFirstEval.NextPaused(false, true, 2000, 2500, 4000), Is.True);
			Assert.That(ArmyFirstEval.NextPaused(true, true, 3000, 2500, 4000), Is.True);
			Assert.That(ArmyFirstEval.NextPaused(true, true, 4000, 2500, 4000), Is.False);
			Assert.That(ArmyFirstEval.NextPaused(true, false, 0, 2500, 4000), Is.False);
		}

		[Test]
		public void ArmyCountGateNeedsMinCashAndProducer()
		{
			Assert.That(ArmyFirstEval.ArmyCountHolds(true, 2000, 5, 14, 1500), Is.True);
			Assert.That(ArmyFirstEval.ArmyCountHolds(true, 1500, 5, 14, 1500), Is.False);
			Assert.That(ArmyFirstEval.ArmyCountHolds(true, 2000, 14, 14, 1500), Is.False);
			Assert.That(ArmyFirstEval.ArmyCountHolds(false, 2000, 5, 14, 1500), Is.False);
			Assert.That(ArmyFirstEval.ArmyCountHolds(true, 9000, 0, 0, 1500), Is.False);
		}

		[Test]
		public void EssentialsAlwaysPass()
		{
			Assert.That(ArmyFirstEval.Holds(true, true, true), Is.False);
			Assert.That(ArmyFirstEval.Holds(false, true, false), Is.True);
			Assert.That(ArmyFirstEval.Holds(false, false, true), Is.True);
			Assert.That(ArmyFirstEval.Holds(false, false, false), Is.False);
		}

		[Test]
		public void ArmyFirstScanCooldownMatchesVisitCadenceAndDisabledFreeze()
		{
			var cooldown = new BotCooldown();
			Assert.That(ArmyFirstEval.ShouldScan(ref cooldown, 0, 25), Is.True);
			var disabledFromTick = ArmyFirstEval.PauseScan(1, 0);

			// No scan visits occur while the conditional trait is disabled.
			ArmyFirstEval.ResumeScan(ref cooldown, 31, disabledFromTick);
			Assert.That(ArmyFirstEval.ShouldScan(ref cooldown, 54, 25), Is.False);
			Assert.That(ArmyFirstEval.ShouldScan(ref cooldown, 55, 25), Is.True);
		}
	}
}
