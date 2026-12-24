#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is made available under the GNU General Public License
 * version 3 or any later version. See COPYING for details.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// The idle-harvester branch had a dangling else: "else NoResourcesCooldown" bound to the lease check, so a harvester whose
	// Harvest lease was refused got the no-resources cool-off, and one with no field got none. Both branches are tested here.
	[TestFixture]
	public sealed class HarvesterIdleOrderTest
	{
		static string Module() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs")).Replace("\r\n", "\n");

		[Test]
		public void NoFieldStartsTheCoolOffAndNeverAsksForTheLease()
		{
			var asked = false;
			Assert.That(HarvesterIdleOrder.StepFor(false, () => { asked = true; return true; }), Is.EqualTo(HarvesterIdleOrder.Step.NoResource));
			Assert.That(asked, Is.False, "no field = no claim on the unit");
		}

		[Test]
		public void AFieldAndAGrantedLeaseIsAnOrder()
		{
			var asks = 0;
			Assert.That(HarvesterIdleOrder.StepFor(true, () => { asks++; return true; }), Is.EqualTo(HarvesterIdleOrder.Step.Order));
			Assert.That(asks, Is.EqualTo(1), "the lease is asked once");
		}

		[Test]
		public void AFieldAndARefusedLeaseIsNeitherAnOrderNorACoolOff()
		{
			Assert.That(HarvesterIdleOrder.StepFor(true, () => false), Is.EqualTo(HarvesterIdleOrder.Step.Refused));
		}

		[Test]
		public void TheModuleActsOnEachStepAndTheRefusedStepDoesNothing()
		{
			var module = Module();
			var from = module.IndexOf("switch (HarvesterIdleOrder.StepFor(newSafeResourcePatch.Type != TargetType.Invalid, () => HarvestOrderMayIssue(h.Actor)))", StringComparison.Ordinal);
			Assert.That(from, Is.GreaterThan(0));
			var to = module.IndexOf("return true;", from, StringComparison.Ordinal);
			var block = module[from..to];
			Assert.That(block, Does.Contain("case HarvesterIdleOrder.Step.Order:\n\t\t\t\t\tbot.QueueOrder(new Order(\"Harvest\", h.Actor, newSafeResourcePatch, false));\n\t\t\t\t\tHarvReturnDestination(h.Actor, newSafeResourcePatch, \"idle\");\n\t\t\t\t\tbreak;"));
			Assert.That(block, Does.Contain("case HarvesterIdleOrder.Step.NoResource:\n\t\t\t\t\th.NoResourcesCooldown = Info.ScanIntervalMultiplerWhenNoResources;\n\t\t\t\t\tbreak;"));
			Assert.That(block, Does.Not.Contain("Step.Refused"), "a refused lease starts no cool-off and issues no order");

			// The cool-off has one writer besides its countdown.
			Assert.That(module.Split("h.NoResourcesCooldown = ").Length - 1, Is.EqualTo(1));
		}

		[Test]
		public void EveryLeaseCheckedHarvestOrderIsBraced()
		{
			var module = Module();
			var sites = module.Split("if (HarvestOrderMayIssue(").Length - 1;
			var braced = module.Split("if (HarvestOrderMayIssue(harv))\n\t\t\t\t\t\t\t\t{\n").Length - 1
				+ module.Split("if (HarvestOrderMayIssue(harv))\n\t\t\t\t\t\t\t{\n").Length - 1;
			Assert.That(braced, Is.EqualTo(2), "the two assignment sites carry braces (they sat on mis-indented single lines)");
			Assert.That(sites, Is.EqualTo(5), "two assignment sites and three order sites; the idle site goes through HarvesterIdleOrder");
		}

		// L1-H-a: a unit whose Harvest lease was refused was still counted as moved (needHarvs, harvestersCanAssign, usedHarvs), so the
		// scan ended one short and, once the lane is strict, would hide the refused unit from its own arithmetic.
		[Test]
		public void OnlyAnOrderedHarvesterIsCountedAsMoved()
		{
			var module = Module();
			// HARV-INDICE-VALUE-01 (build 5 row 18): the value count (assigned) is raised in the same lease block, directly after the order.
			const string Counted = "\tassigned++;\n{0}\tneedHarvs--;\n{0}\tharvestersCanAssign--;\n{0}\tusedHarvs.Add(harv);\n{0}}\n";
			var deep = "\t\t\t\t\t\t\t\t";
			var shallow = "\t\t\t\t\t\t\t";
			Assert.That(module, Does.Contain("bot.QueueOrder(new Order(\"Harvest\", harv, Target.FromCell(world, tcell), false));\n" + deep + Counted.Replace("{0}", deep)),
				"the path-checked site counts inside the lease block");
			Assert.That(module, Does.Contain("nearbyResources.Random(BotRng.For(player, nameof(HarvesterBotModuleCA)))), false));\n" + shallow + Counted.Replace("{0}", shallow)),
				"the no-Mobile site counts inside the lease block");

			// No other writer appeared: the two ordered sites, plus the parachute skip, which spends the scan budget but fills no need.
			Assert.That(module.Split("assigned++;").Length - 1, Is.EqualTo(2));
			Assert.That(module.Split("needHarvs--;").Length - 1, Is.EqualTo(2));
			Assert.That(module.Split("harvestersCanAssign--;").Length - 1, Is.EqualTo(3));
			Assert.That(module.Split("usedHarvs.Add(harv);").Length - 1, Is.EqualTo(3));
		}
	}
}
