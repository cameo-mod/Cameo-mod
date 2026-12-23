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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// FIELD-ORDER-VALUE-01 (row field_order_value_01; USER 12-22: two refineries on the ore, the richer field late or never). The score and the reorder are
	// tested directly; the world wiring, the arm and the switch row by pins.
	[TestFixture]
	public sealed class FieldOrderValue01Test
	{
		const int DistBase = 10;
		const int StockHalf = 20000;
		const int DangerHalf = 2000;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static long Score(int value, long stock, int dist, int danger = 0) => FieldScoreCA.Score(value, stock, dist, danger, DistBase, StockHalf, DangerHalf);

		[Test]
		public void ValueBeatsASmallDistanceGain()
		{
			// A field worth 40 % more per unit, two cells farther, with a smaller stock.
			Assert.That(Score(35, 35700, 16), Is.GreaterThan(Score(25, 59000, 14)));
			Assert.That(Score(25, 59000, 10), Is.GreaterThan(Score(35, 35700, 16)), "a large distance gain still wins");
			Assert.That(Score(25, 59000, 10), Is.EqualTo(933544), "25 x 59000 / 79000 / 20, scaled by 1,000,000");
		}

		[Test]
		public void EqualValuesGoToTheNearest()
		{
			Assert.That(Score(30, 50000, 12), Is.GreaterThan(Score(30, 50000, 20)));
			Assert.That(Score(30, 50000, 12), Is.EqualTo(Score(30, 50000, 12)));
		}

		[Test]
		public void RememberedDangerLowersTheScore()
		{
			var calm = Score(35, 35700, 16);
			Assert.That(Score(35, 35700, 16, DangerHalf), Is.EqualTo(calm / 2), "half at the learned threat");
			Assert.That(Score(35, 35700, 16, 500), Is.LessThan(calm).And.GreaterThan(calm / 2));
			Assert.That(Score(35, 35700, 16, DangerHalf), Is.LessThan(Score(25, 59000, 14)), "a watched rich field falls behind a calm plain one");
		}

		[Test]
		public void AFieldWithNoKnownValueScoresNothing()
		{
			Assert.That(Score(0, 59000, 10), Is.EqualTo(0));
			Assert.That(Score(25, 0, 10), Is.EqualTo(0));
			Assert.That(FieldScoreCA.MeanValue(59000, 2360), Is.EqualTo(25));
			Assert.That(FieldScoreCA.MeanValue(0, 0), Is.EqualTo(0));
			Assert.That(FieldScoreCA.Score(25, 59000, 10, 0, 0, 0, 0), Is.GreaterThan(0), "a zero weight is a guard value, not a division by zero");
		}

		[Test]
		public void SixFieldsOfDifferentValueStockAndDistanceComeOutInTheReportedOrder()
		{
			// (value per unit, full stock, cells from the base): the six fields of the USER's game, as numbers only.
			var fields = new[] { (25, 59000L, 10), (35, 35700L, 16), (40, 17000L, 28), (50, 9750L, 32), (45, 18000L, 37), (30, 63000L, 41) };
			var order = Enumerable.Range(0, fields.Length).OrderByDescending(i => Score(fields[i].Item1, fields[i].Item2, fields[i].Item3)).ToArray();
			Assert.That(order, Is.EqualTo(new[] { 0, 1, 2, 4, 5, 3 }));
		}

		[Test]
		public void ASplitPatchIsOneField()
		{
			// Zones 0 and 1 are one resource patch with a refinery at zone 0; zone 2 is another patch with none. ClaimOrder offered the near second zone first.
			var order = new List<int> { 1, 2 };
			var tiers = new[] { 0, 1, 1 };
			var patch = new[] { 0, 0, 1 };
			FieldScoreCA.Reorder(order, a => patch[a] != 0, a => patch[a], null, tiers);
			Assert.That(order, Is.EqualTo(new[] { 2, 1 }), "the field without a refinery first");
			Assert.That(tiers, Is.EqualTo(new[] { 0, 2, 1 }), "the second zone of the served patch is a second refinery");
		}

		[Test]
		public void OpenFieldsAreOrderedByScoreAndOnePerPatchFirst()
		{
			var scores = new long[] { 5, 9, 9, 7 };
			var order = new List<int> { 0, 1, 2, 3 };
			FieldScoreCA.Reorder(order, a => true, a => -1, a => scores[a], null);
			Assert.That(order, Is.EqualTo(new[] { 1, 2, 3, 0 }), "highest first; equal scores keep the claim order");

			// Zones 0 and 1 share an open patch: its second zone waits behind every other open field.
			order = new List<int> { 0, 1, 2, 3 };
			var patch = new[] { 0, 0, 1, -1 };
			scores = new long[] { 9, 8, 5, 4 };
			FieldScoreCA.Reorder(order, a => true, a => patch[a], a => scores[a], null);
			Assert.That(order, Is.EqualTo(new[] { 0, 2, 3, 1 }));
		}

		[Test]
		public void WithoutAScoreTheOrderOfTheOpenFieldsStays()
		{
			// The first refinery: the opening does not move.
			var order = new List<int> { 3, 1, 2 };
			FieldScoreCA.Reorder(order, a => true, a => -1, null, null);
			Assert.That(order, Is.EqualTo(new[] { 3, 1, 2 }));

			var empty = new List<int>();
			FieldScoreCA.Reorder(empty, a => true, a => -1, a => 1, null);
			Assert.That(empty, Is.Empty);

			order = new List<int> { 4, 0, 2 };
			FieldScoreCA.Reorder(order, a => a != 4, a => -1, a => a, new int[5]);
			Assert.That(order, Is.EquivalentTo(new[] { 0, 2, 4 }), "nothing is added or removed");
			Assert.That(order[2], Is.EqualTo(4));
		}

		[Test]
		public void AnUnsafeBestFieldGoesLastAndAllUnsafeChangesNothing()
		{
			// The refinery law reads only the first entry: an unsafe field there would refuse every refinery.
			var order = new List<int> { 3, 1, 2, 0 };
			FieldScoreCA.SafeFirst(order, a => a != 3 && a != 2);
			Assert.That(order, Is.EqualTo(new[] { 1, 0, 3, 2 }), "safe fields first, the unsafe ones last, each part in its order");

			order = new List<int> { 3, 1, 2 };
			FieldScoreCA.SafeFirst(order, a => false);
			Assert.That(order, Is.EqualTo(new[] { 3, 1, 2 }), "all unsafe: the order stays");

			FieldScoreCA.SafeFirst(order, a => true);
			Assert.That(order, Is.EqualTo(new[] { 3, 1, 2 }));

			var glue = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.FieldOrder.cs");
			var apply = glue[glue.IndexOf("void FieldOrderApply(", StringComparison.Ordinal)..];
			var safe = apply.IndexOf("FieldScoreCA.SafeFirst(order, ", StringComparison.Ordinal);
			Assert.That(safe, Is.GreaterThan(apply.IndexOf("FieldScoreCA.Reorder(order, ", StringComparison.Ordinal)), "after the reorder");
			Assert.That(safe, Is.LessThan(apply.IndexOf("FieldOrderObserved(order, tick);", StringComparison.Ordinal)), "before the row");
			Assert.That(apply, Does.Contain("builder.ExpansionRefinerySafe(anchors[a])"));
			Assert.That(apply, Does.Contain("var scored = anyRefinery && !near.HasValue;"), "a requested yard keeps the field nearest to it");
			Assert.That(apply, Does.Contain("if (!near.HasValue)\n\t\t\t{\n\t\t\t\tvar builder ="), "safety order only for the planner's own order");
		}

		[Test]
		public void TheClaimOrderItselfIsUnchangedAndEveryCallIsFollowedByTheReorder()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			var search = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.RefinerySearch.cs");
			Assert.That(Regex.Matches(planner, @"var order = ClaimOrder(?:Core)?\(").Count + Regex.Matches(search, @"var order = ClaimOrder(?:Core)?\(").Count, Is.EqualTo(4));
			Assert.That(Regex.Matches(planner, @"\n\t\t\tFieldOrderApply\(order, ").Count, Is.EqualTo(3));
			Assert.That(Regex.Matches(search, @"\n\t\t\tFieldOrderApply\(order, ").Count, Is.EqualTo(1));
			Assert.That(planner, Does.Contain("FlushNoSite());\n\t\t\tFieldOrderApply(order, null, buildingTiles, null, refineryCells.Count > 0, tick, true);"), "before the order is kept");
			Assert.That(planner.IndexOf("FieldOrderApply(order, null, buildingTiles", StringComparison.Ordinal),
				Is.LessThan(planner.IndexOf("keptClaimOrder.AddRange(order);", StringComparison.Ordinal)));

			var glue = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.FieldOrder.cs");
			Assert.That(glue, Does.Contain("if (order.Count == 0 || !FieldOrderOn)\n\t\t\t\treturn;"), "off = the order as ClaimOrder made it");
			Assert.That(glue, Does.Contain("ZoneStandingCount(anchorFieldIds[a]) > 0 || AnchorCommittedForClaims(a, tick)"));
			Assert.That(glue, Does.Contain("?.ResourceValues;").And.Contain("layer.GetMaxDensity(type)"), "values from the rules");
			Assert.That(glue, Does.Contain("threatProviders.MergedThreatAt(zoneAnchors[field])"), "the bot's own memory");
			Assert.That(glue, Does.Not.Contain("Map.Uid").And.Not.Contain("Map.Title").And.Not.Contain("ResourceTypes["), "never a map or a resource name");
			foreach (var key in new[] { "field.dist_base_cells", "field.stock_half_value", "field.danger_half_value" })
				Assert.That(glue, Does.Contain("RefineryLearn.Resolve(RefineryKnobs, \"" + key + "\", "), key);
		}

		[Test]
		public void TheRowIsOffInCodeAndArmedInTheYaml()
		{
			Assert.That(AblationIds.FieldOrderValue01, Is.EqualTo("field_order_value_01"));
			var info = new ExpansionPlannerBotModuleInfo();
			Assert.That(info.FieldOrderValue, Is.False, "off in code");
			Assert.That((info.FieldOrderDistBaseCells, info.FieldOrderStockHalfValue, info.FieldOrderDangerHalfValue), Is.EqualTo((DistBase, StockHalf, DangerHalf)));

			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, @"\n\t\tFieldOrderValue: true\n").Count, Is.EqualTo(1));
			Assert.That(ai, Does.Contain("\t\tRefDemand: true\n\t\tRefDemandCrawlReach: true\n\t\t# FIELD-ORDER-VALUE-01"), "in the planner block that arms RefDemand");
		}
	}
}
