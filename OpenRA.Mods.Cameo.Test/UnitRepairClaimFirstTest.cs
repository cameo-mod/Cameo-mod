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
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// UNIT-REPAIR-01: with the switch ClaimBeforeOrder on, the Repair lease is claimed before each repair order
	/// (RepairNear, Repair and the mobile-repairer Move), and a refused claim issues no order (DEV line). Off = the order
	/// first and the claim after, as before. Static source pins only.
	/// </summary>
	[TestFixture]
	public class UnitRepairClaimFirstTest
	{
		const string Module = "OpenRA.Mods.Cameo/Traits/BotModules/UnitRepairBotModule.cs";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;
			Assert.That(dir, Is.Not.Null, "repo root (mod.config) not found");
			return File.ReadAllText(Path.Combine(dir.FullName, relative));
		}

		[Test]
		public void TheSwitchIsOffInCodeAndArmedForGenericInYaml()
		{
			var source = RepoFile(Module);
			Assert.That(source, Does.Contain("public readonly bool ClaimBeforeOrder = false;"));
			Assert.That(source, Does.Contain("bool ClaimBeforeOrderOn => Info.ClaimBeforeOrder;"));

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			var block = yaml.IndexOf("\tUnitRepairBotModule:\n", StringComparison.Ordinal);
			Assert.That(block, Is.GreaterThan(0));
			Assert.That(yaml.IndexOf("\t\tClaimBeforeOrder: true\n", block, StringComparison.Ordinal), Is.GreaterThan(block), "armed in the UnitRepairBotModule block (genericbot only)");
		}

		[Test]
		public void EachRepairOrderIsPrecededByItsClaim()
		{
			var source = RepoFile(Module);

			var move = source.IndexOf("bot.QueueOrder(new Order(\"Move\", actor, Target.FromCell(actor.World, bestRepairer.Location), false));", StringComparison.Ordinal);
			var mobileClaim = source.LastIndexOf("if (ClaimBeforeOrderOn && !ClaimFirst(bot, leases, actor))", move, StringComparison.Ordinal);
			Assert.That(mobileClaim, Is.GreaterThan(0));
			Assert.That(mobileClaim, Is.LessThan(move), "the mobile-repairer Move comes after its claim");

			var repairNear = source.IndexOf("bot.QueueOrder(new Order(\"RepairNear\", actor, Target.FromActor(repairBuilding), false));", StringComparison.Ordinal);
			var repair = source.IndexOf("bot.QueueOrder(new Order(\"Repair\", actor, Target.FromActor(repairBuilding), false));", StringComparison.Ordinal);
			Assert.That(repairNear, Is.GreaterThan(0));
			Assert.That(repair, Is.GreaterThan(0));

			var claimsBeforeNear = source.LastIndexOf("if (ClaimBeforeOrderOn && !ClaimFirst(bot, leases, actor))", repairNear, StringComparison.Ordinal);
			Assert.That(claimsBeforeNear, Is.GreaterThan(source.IndexOf("if (repairableNear != null)", StringComparison.Ordinal)), "RepairNear has its claim inside its branch");
			Assert.That(claimsBeforeNear, Is.LessThan(repairNear), "RepairNear: claim, then order");

			var claimsBeforeRepair = source.LastIndexOf("if (ClaimBeforeOrderOn && !ClaimFirst(bot, leases, actor))", repair, StringComparison.Ordinal);
			Assert.That(claimsBeforeRepair, Is.GreaterThan(repairNear), "Repair has its own claim");
			Assert.That(claimsBeforeRepair, Is.LessThan(repair), "Repair: claim, then order");
		}

		[Test]
		public void ARefusedClaimIssuesNoOrderAndLogsOnce()
		{
			var source = RepoFile(Module);
			Assert.That(source, Does.Contain("if (ClaimBeforeOrderOn && !ClaimFirst(bot, leases, actor))\n\t\t\t\treturn MobileRepairResult.ClaimRefused;"), "the mobile path returns before its Move");
			Assert.That(source, Does.Contain("if (mobileRepair == MobileRepairResult.ClaimRefused)"), "the caller does not offer the unit another order this scan");
			Assert.That(source, Does.Contain("UNIT-REPAIR refused the repair lease for"), "one DEV line per refusal");
		}

		[Test]
		public void TheClaimIsNotMadeTwiceWhenTheSwitchIsOn()
		{
			var source = RepoFile(Module);
			Assert.That(source, Does.Contain("// Switch on: the claim was already made before the order (ClaimFirst).\n\t\t\tif (ClaimBeforeOrderOn)\n\t\t\t\treturn;"));
		}

		[Test]
		public void NoRegistryOrdersAsBefore()
		{
			var source = RepoFile(Module);
			Assert.That(source, Does.Contain("// No registry (classic): there is no claim to make, so the order goes out as before.\n\t\t\tif (leases == null)\n\t\t\t\treturn true;"), "a null registry passes the claim, it does not refuse the order");
		}

		[Test]
		public void TheIncrementRowIsInPlace()
		{
			var rows = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(rows, Does.Contain("  unit_repair_claim_first: restraint"), "class row");
			Assert.That(rows, Does.Contain("    UnitRepairBotModule:\n      ClaimBeforeOrder: true\n"), "group row");
		}
	}
}
