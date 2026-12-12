#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S1 (section 7; checklist 01 C3): the DEV row placement_plan (plan, goal, fight_cell) for every placement order. Log only.
	[TestFixture]
	public sealed class CrawlPlacementPlanTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		//        type         build  advised claimed fragile goal   front  expected
		[TestCase("Building", false, false, false, false, true, false, "other")]
		[TestCase("BaseCrawl", true, false, false, false, true, false, "link")]
		[TestCase("BaseCrawl", true, true, false, true, false, true, "link")]
		[TestCase("Refinery", true, false, true, false, true, false, "refinery_field")]
		[TestCase("Refinery", true, false, false, false, true, false, "base_rung_fallback")]
		[TestCase("Refinery", true, false, false, false, false, false, "base_no_goal")]
		[TestCase("Defense", true, true, false, false, true, true, "defend_request")]
		[TestCase("Building", true, true, false, false, false, false, "defend_request")]
		[TestCase("Defense", true, false, false, false, true, true, "beside_chain")]
		[TestCase("Defense", true, false, false, false, true, false, "base_rung_fallback")]
		[TestCase("Defense", true, false, false, false, false, false, "base_no_goal")]
		[TestCase("Fragile", true, false, false, false, true, false, "rear_fragile")]
		[TestCase("Building", true, false, false, true, true, false, "rear_fragile")]
		[TestCase("Building", true, false, false, false, true, false, "base_rung_fallback")]
		[TestCase("Building", true, false, false, false, false, false, "base_no_goal")]
		public void ThePlanClassIsTheFirstHit(string type, bool placeBuilding, bool advised, bool claimed, bool fragile, bool goal, bool atFront, string expected)
		{
			Assert.That(CrawlPlacementPlan.Of(type, placeBuilding, advised, claimed, fragile, goal, atFront), Is.EqualTo(expected));
		}

		// The type names are the queue's own enum names; a renamed member must move the classifier with it.
		[Test]
		public void TheTypeNamesAreTheQueuesOwn()
		{
			Assert.That(Source("mods/CA/AIUtils.cs"), Does.Contain("public enum BuildingType { Building, Defense, Refinery, Fragile, BaseCrawl }"));
		}

		[Test]
		public void TheRowCarriesPlanGoalAndFightCell()
		{
			var line = CrawlPlacementPlan.Line(3, 8380, "mcv_expansion", "base_rung_fallback", "weap", "Building", new CPos(88, 24), 10, true, 3790, 41).Build();
			Assert.That(line, Does.StartWith("{\"v\":1,\"kind\":\"decision\",\"t\":8380,\"module\":\"mcv_expansion\",\"seat\":3,"));
			Assert.That(line, Does.Contain("\"decision\":\"placement_plan\",\"reason\":\"base_rung_fallback\",\"item\":\"weap\",\"type\":\"Building\",\"cx\":88,\"cy\":24,"
				+ "\"plan\":\"base_rung_fallback\",\"goal\":10,\"goal_paused\":true,\"fight_cell\":1,\"threat\":3790,\"aim_distance\":41"));

			var calm = CrawlPlacementPlan.Line(3, 100, "mcv_expansion", "link", "nuke", "BaseCrawl", new CPos(1, 2), -1, false, 499, -1).Build();
			Assert.That(calm, Does.Contain("\"goal\":-1,\"goal_paused\":false,\"fight_cell\":0,\"threat\":499,\"aim_distance\":-1"));
			Assert.That(CrawlPlacementPlan.FightCell(CrawlPlacementPlan.FightMinValuePrior), Is.True);
		}

		[Test]
		public void BothPlacementOrdersReportAndOnlyInADevBuild()
		{
			var manager = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(manager.Split(new[] { "baseBuilder.NotePlacementPlanDev(" }, StringSplitOptions.None).Length - 1, Is.EqualTo(2));
			Assert.That(manager.Split(new[] { "\t\t\tNotifyPlacement(" }, StringSplitOptions.None).Length - 1, Is.EqualTo(2), "a new placement order site needs its own report");
			Assert.That(manager, Does.Contain("CrawlPlacementNote(currentBuilding.Item, location.Value);\n\n\t\t\t\t// CRAWL FULL COMMIT S1 (row placement_plan), log only.\n\t\t\t\tbaseBuilder.NotePlacementPlanDev("
				+ "currentBuilding.Item, location.Value, type.ToString(), orderString == \"PlaceBuilding\", advisedDefense || demandAdvisedDefense, refineryClaimed);\n#endif"));
			Assert.That(manager, Does.Contain("BuildingType.Refinery, false, null);\n#if CAMEO_DEV_LOGGING\n\t\t\tbaseBuilder.NotePlacementPlanDev(item.Item, cell, nameof(BuildingType.Refinery), true, false, true);"));

			var builder = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(builder, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t// CRAWL FULL COMMIT S1 (design 02 section 7), DEV log only: hand a sent placement order to the planner for its placement_plan row. Changes nothing.\n\t\tinternal void NotePlacementPlanDev("));

			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlPlacementPlan.cs");
			Assert.That(planner.IndexOf("#if CAMEO_DEV_LOGGING", StringComparison.Ordinal), Is.LessThan(planner.IndexOf("namespace", StringComparison.Ordinal)), "a release build compiles none of it");
			foreach (var forbidden in new[] { "QueueOrder", "crawlCommitIndex =", "frontDefenceCell =", "crawlTargetEdge =", "protectionRequests", "Random", "parkedUntil" })
				Assert.That(planner, Does.Not.Contain(forbidden), forbidden);
		}
	}
}
