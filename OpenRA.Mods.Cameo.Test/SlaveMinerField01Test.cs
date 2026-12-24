#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

// SLAVE-MINER-FIELD-01 (row slave_miner_field_01): a mobile refinery deploys next to its field's resources, takes the nearest safe unserved field, holds it and moves on when it is empty.
// Pure tests and source pins.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using Miner = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionPlannerBotModule.SlaveMinerSite;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class SlaveMinerField01Test
	{
		const string Planner = "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule";

		static readonly CVec[] TwoByTwo = [new(0, 0), new(1, 0), new(0, 1), new(1, 1)];

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// A 4 x 3 patch, x 20..23, y 20..22.
		static List<CPos> Patch() =>
			Enumerable.Range(20, 4).SelectMany(x => Enumerable.Range(20, 3).Select(y => new CPos(x, y))).ToList();

		[Test]
		public void TheGapIsCountedFromTheNearestFootprintCell()
		{
			Assert.That(Miner.Gap(TwoByTwo, new CPos(18, 21), new CPos(20, 21)), Is.EqualTo(1), "touching");
			Assert.That(Miner.Gap(TwoByTwo, new CPos(10, 21), new CPos(20, 21)), Is.EqualTo(9));
			Assert.That(Miner.Gap(TwoByTwo, new CPos(20, 21), new CPos(20, 21)), Is.EqualTo(0), "on it");
			Assert.That(Miner.Gap(TwoByTwo, new CPos(17, 17), new CPos(20, 21)), Is.EqualTo(3), "the larger axis");
		}

		// Game g4: the construction-yard search left miners 8 to 11 cells from the field. The first cell beside the patch wins, on the side the miner comes from.
		[Test]
		public void TheFirstFreeCellTouchesTheResources()
		{
			var patch = Patch();
			var sites = Miner.Rank(new CPos(21, 21), 12, 8, patch, TwoByTwo, new CPos(5, 21));
			var free = sites.First(s => patch.All(o => Miner.Gap(TwoByTwo, s.Cell, o) > 0));

			Assert.That(free.Cell, Is.EqualTo(new CPos(18, 21)));
			Assert.That(free.Distance, Is.EqualTo(1));
			Assert.That(free.InReach, Is.EqualTo(12), "the whole patch");
			Assert.That(sites.All(s => s.Distance <= 8 && s.InReach > 0), Is.True, "no cell beyond reach is offered");
			Assert.That(sites.Select(s => s.Distance), Is.Ordered, "nearest to the resources first");
		}

		[Test]
		public void EveryRankedSiteStatesItsOwnGapAndReach()
		{
			var patch = Patch();
			foreach (var s in Miner.Rank(new CPos(21, 21), 9, 5, patch, TwoByTwo, new CPos(40, 40)))
			{
				Assert.That(s.Distance, Is.EqualTo(patch.Min(o => Miner.Gap(TwoByTwo, s.Cell, o))), s.Cell.ToString());
				Assert.That(s.InReach, Is.EqualTo(patch.Count(o => Miner.Gap(TwoByTwo, s.Cell, o) <= 5)), s.Cell.ToString());
			}
		}

		[Test]
		public void WithoutResourcesThereIsNoSite()
		{
			Assert.That(Miner.Rank(new CPos(21, 21), 12, 8, new List<CPos>(), TwoByTwo, new CPos(5, 21)), Is.Empty);
			Assert.That(Miner.Rank(new CPos(60, 60), 4, 8, Patch(), TwoByTwo, new CPos(5, 21)), Is.Empty, "a patch out of every candidate's reach");
		}

		[Test]
		public void TheShortestTravelAmongTheNearestFieldsOfTheOwnHalfWins()
		{
			var fields = new List<(int, int)> { (0, 100), (0, 25), (1, 1), (0, 400) };
			int? Travel(int i) => new[] { 12, 30, 1, 5 }[i];

			Assert.That(Miner.Nearest(fields, Travel, 3, 9), Is.EqualTo(3), "the shortest path of the three own-half fields");
			Assert.That(Miner.Nearest(fields, Travel, 2, 9), Is.EqualTo(0), "only the two nearest in a straight line are compared");
		}

		[Test]
		public void TheEnemyHalfIsTakenOnlyWhenNoOwnFieldCanBeUsed()
		{
			var fields = new List<(int, int)> { (0, 100), (1, 1), (0, 25) };

			Assert.That(Miner.Nearest(fields, i => i == 1 ? 1 : (int?)null, 3, 9), Is.EqualTo(1));
			Assert.That(Miner.Nearest(fields, i => i == 0 ? 90 : 1, 3, 9), Is.EqualTo(2));
			Assert.That(Miner.Nearest(fields, _ => null, 3, 9), Is.EqualTo(-1));
			Assert.That(Miner.Nearest(new List<(int, int)>(), _ => 1, 3, 9), Is.EqualTo(-1));
		}

		[Test]
		public void TheSearchStopsAfterItsCalls()
		{
			var asked = 0;
			var fields = Enumerable.Range(0, 50).Select(i => (0, i)).ToList();

			Assert.That(Miner.Nearest(fields, _ => { asked++; return null; }, 3, 9), Is.EqualTo(-1));
			Assert.That(asked, Is.EqualTo(9));
		}

		[Test]
		public void TheGoalIsHeldUntilTheFieldIsUnsafeEmptyServedOrUnusable()
		{
			var part = Source(Planner + ".SlaveMinerField01.cs");
			Assert.That(part, Does.Contain("reason = MinerGoalEnds(mcv, goal, safe);"), "a held goal is only checked");
			Assert.That(part, Does.Contain("if (goal == null)\n\t\t\t{"), "a new field only without a goal");
			Assert.That(part, Does.Contain("return \"unsafe\";").And.Contain("return \"empty\";").And.Contain("return \"served\";").And.Contain("return \"stuck\";"));
			Assert.That(part, Does.Contain("if (mcv.IsIdle && ++goal.Asks > Info.McvMaxSiteHandouts)"), "safety exit: a goal the miner cannot use ends");
			Assert.That(part, Does.Contain("return BotMcvPlan.DeployHere(goal.Cell, via);"), "the manager deploys on exactly this cell");
			Assert.That(part, Does.Not.Contain("BotMcvPlan.FieldSite"), "never the construction-yard search");
		}

		[Test]
		public void ADeployedMinerWithNothingInReachPacksUpWhenAFieldWaits()
		{
			var part = Source(Planner + ".SlaveMinerField01.cs");
			Assert.That(part, Does.Contain("if (inReach > 0 || packed || !MinerFieldWaits(miner, vehicle))\n\t\t\t\t\tcontinue;"));
			Assert.That(part, Does.Contain("bot.QueueOrder(new Order(\"DeployTransform\", miner, false));"));
		}

		[Test]
		public void TheWiring()
		{
			var planner = Source(Planner + ".cs");
			Assert.That(planner, Does.Contain("public readonly bool SlaveMinerField = false;"), "code default off");
			Assert.That(planner, Does.Contain("public readonly int SlaveMinerReachCells = 8;"));
			Assert.That(planner, Does.Contain("SlaveMinerTick(bot);"));

			var issuer = Source(Planner + ".McvIssuer.cs");
			Assert.That(issuer, Does.Contain("if (!IsTraitDisabled && !McvSingleIssuerArmed && SlaveMinerOwns(mcv))\n\t\t\t\treturn SlaveMinerAnswer(mcv);"));
			Assert.That(issuer, Does.Contain("if (SlaveMinerOwns(mcv))\n\t\t\t\treturn SlaveMinerAnswer(mcv);\n\n\t\t\tif (YardSiteSelectionApplies(mcv))"), "field refinery deploy bypasses yard site selection");
			Assert.That(issuer, Does.Contain("return YardSiteAnswer(mcv);\n\n\t\t\treturn WantsMcvGrace(mcv)"), "the old MCV choice follows the armed yard site check");

			var part = Source(Planner + ".SlaveMinerField01.cs");
			Assert.That(part, Does.Contain("bool SlaveMinerOn => Info.SlaveMinerField && !ablateSlaveMiner.Off(player, AblationIds.SlaveMinerField01);"));
			Assert.That(part, Does.Contain("mcv != null && SlaveMinerOn &&"), "row off = the MCV rules");
			Assert.That(part, Does.Contain("RoleOf(mcv.Info) == McvRole.FieldRefinery"), "by traits, no actor name list");
			Assert.That(part, Does.Contain("RefineryLearn.Resolve(RefineryKnobs, \"slave_miner.reach_cells\", Info.SlaveMinerReachCells, 3, 12)"));
			Assert.That(AblationIds.SlaveMinerField01, Is.EqualTo("slave_miner_field_01"));

			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tSlaveMinerField: true\n"), "armed for the generic bots");
		}
	}
}
