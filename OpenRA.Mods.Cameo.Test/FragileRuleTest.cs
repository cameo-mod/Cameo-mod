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
using System.Linq;
using NUnit.Framework;
using OpenRA;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// FRAGILE-TEMPLATE-01 (Orchestrator 12-10): fragile = BotFragile marker AND Building AND a Buildable in a player queue.
	/// A neutral derrick (no Buildable) and a unit (no Building) that carry the marker are not fragile.
	/// </summary>
	[TestFixture]
	public class FragileRuleTest
	{
		static BuildableInfo Buildable(string queue) =>
			FieldLoader.Load<BuildableInfo>(MiniYaml.FromString("buildable:\n\tQueue: " + queue, "t").Single().Value);

		[Test]
		public void NeutralDerrickWithTheMarkerIsNotFragile()
		{
			var derrick = new ActorInfo("oilb", new BotFragileInfo(), new BuildingInfo());
			Assert.That(BotFragileRule.IsFragile(derrick), Is.False, "a neutral oil derrick is never built, so it is not fragile");
		}

		[Test]
		public void UnitWithTheMarkerIsNotFragile()
		{
			var unit = new ActorInfo("zombie.squad", new BotFragileInfo(), Buildable("Infantry"));
			Assert.That(BotFragileRule.IsFragile(unit), Is.False, "a unit has no Building trait, so the marker does not make it fragile");
		}

		[Test]
		public void NullQueueUpgradeStateIsNotFragile()
		{
			var state = new ActorInfo("drpplant2", new BotFragileInfo(), new BuildingInfo(), Buildable("Null"));
			Assert.That(BotFragileRule.IsFragile(state), Is.False);
		}

		[Test]
		public void BuildingWithTheMarkerAndAPlayerQueueIsFragile()
		{
			var palace = new ActorInfo("dunepalace", new BotFragileInfo(), new BuildingInfo(), Buildable("Building"));
			Assert.That(BotFragileRule.IsFragile(palace), Is.True);
		}

		[Test]
		public void BuildingWithoutTheMarkerIsNotFragile()
		{
			var depot = new ActorInfo("depot", new BuildingInfo(), Buildable("Building"));
			Assert.That(BotFragileRule.IsFragile(depot), Is.False);
		}

		[Test]
		public void PaidFragileBuildingClassifiesAsFragileWhateverTheOtherRollsSay()
		{
			// S23 item 6 pin (placement seam): a fragile building is never reclassified as a link, defence or crawl
			// by the rolls that follow it. The cancel path for a fragile building with no cell is NOT pinned here.
			Assert.That(BaseBuilderQueueEvalCA.ClassifyPlacement(false, false, true, true, true, true), Is.EqualTo(BuildingType.Fragile));
			Assert.That(BaseBuilderQueueEvalCA.ClassifyPlacement(false, false, true, false, false, true), Is.EqualTo(BuildingType.Fragile));
		}

		[Test]
		public void TechCentreIsNeverACrawlLink()
		{
			// S23 item 6 pin: the tech centre has a buildable area and a player queue, but it is fragile, so it is never a link.
			var techCentre = new ActorInfo("ra1_allies_techcenter", new BotFragileInfo(), new BuildingInfo(),
				Buildable("Building"), new GivesBuildableAreaInfo());
			Assert.That(BotFragileRule.IsFragile(techCentre), Is.True);
			Assert.That(ExpansionPlannerBotModule.IsCrawlLink(techCentre), Is.False);
			Assert.That(BaseBuilderQueueEvalCA.IsCrawlLinkType(techCentre), Is.False);
		}

		[Test]
		public void SuperweaponIsNeverACrawlLink()
		{
			var superweapon = new ActorInfo("ts_nod_missilesilo", new BotFragileInfo(), new BuildingInfo(),
				Buildable("Building"), new GivesBuildableAreaInfo());
			Assert.That(BotFragileRule.IsFragile(superweapon), Is.True);
			Assert.That(ExpansionPlannerBotModule.IsCrawlLink(superweapon), Is.False);
			Assert.That(BaseBuilderQueueEvalCA.IsCrawlLinkType(superweapon), Is.False);
		}

		[Test]
		public void DuneOutpostIsCrawlEligible()
		{
			// S23 item 6 pin: a Dune outpost carries no marker (not fragile) and still extends the buildable area, so it is a crawl link.
			var outpost = new ActorInfo("atreides_outpost", new BuildingInfo(), Buildable("Building"), new GivesBuildableAreaInfo());
			Assert.That(BotFragileRule.IsFragile(outpost), Is.False);
			Assert.That(ExpansionPlannerBotModule.IsCrawlLink(outpost), Is.True);
			Assert.That(BaseBuilderQueueEvalCA.IsCrawlLinkType(outpost), Is.True);
		}

		[Test]
		public void PaidFragileUsesALegalCellAndCancelsOnlyAfterExhaustion()
		{
			// The cold or revalidated hot cell wins. A partial search and the hot-cell wait cannot cancel the item.
			var manager = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source",
				"mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs")).Replace("\r\n", "\n");
			var gate = manager.IndexOf("if (location == null && (PlaceAnywhereOn || FragileRearHandles(currentBuilding)) && !refineryDefers && plugInfo == null)", StringComparison.Ordinal);
			Assert.That(gate, Is.GreaterThan(0), "the PlaceAnywhere fallback gate exists");
			// The fallback block ends where PLACE-ANYWHERE-GAP-01's verdict test begins (it used to be the next `if (location == null)`; PROTOSS-STALL-FIX-01 and the gap verdict now sit between).
			var end = manager.IndexOf("if (preferredIncomplete && location == null && !PlaceGapVerdictIsFinal)", gate + 1, StringComparison.Ordinal);
			var block = manager.Substring(gate, end - gate);
			Assert.That(block, Does.Contain("PlaceAnywhereSearch(currentBuilding"));
			Assert.That(block, Does.Contain("location = anywhere.Cell;"));
			var found = block.IndexOf("if (anywhere.Cell != null)", StringComparison.Ordinal);
			var stillSearching = block.IndexOf("else if (!anywhere.Complete)", StringComparison.Ordinal);
			var holding = block.IndexOf("if (FragileRearHolding(currentBuilding))", StringComparison.Ordinal);
			var cancel = block.IndexOf("CancelFragileRear(bot, queue, currentBuilding);", StringComparison.Ordinal);
			Assert.That(found, Is.GreaterThanOrEqualTo(0));
			Assert.That(stillSearching, Is.GreaterThan(found));
			Assert.That(holding, Is.GreaterThan(stillSearching));
			Assert.That(cancel, Is.GreaterThan(holding));
			Assert.That(block.Substring(found, stillSearching - found), Does.Not.Contain("Cancel"));
			Assert.That(block.Substring(stillSearching, holding - stillSearching), Does.Contain("return false;").And.Not.Contain("Cancel"));
			Assert.That(block, Does.Contain("else\n\t\t\t\t\t\t\tCancelFragileRear(bot, queue, currentBuilding);"));
		}

		[Test]
		public void OnlyNoLegalCellAnywhereMayCancelWhenArmed()
		{
			// S23 item 6 pin (the only legitimate cancel): with PlaceAnywhere armed, a cancel is allowed only when the
			// whole-area search completed and found no legal cell. A found cell or an unfinished search never cancels.
			Assert.That(PlaceAnywhereCA.MayCancel(true, true, true, false), Is.True, "completed search, no legal cell: cancel");
			Assert.That(PlaceAnywhereCA.MayCancel(true, true, true, true), Is.False, "a legal cell was found: never cancel");
			Assert.That(PlaceAnywhereCA.MayCancel(true, true, false, false), Is.False, "search still running: never cancel");
		}
	}
}
