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
	// BWM step 5 slice 8b (row fog_resource_sites, capability; needs fog_resource_view): the base builder's resource layer is a wrapper that answers from the team's ore view. Pinned on source.
	[TestFixture]
	public sealed class FogResourceSitesTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");
		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		[Test]
		public void TheRowIsOffInCodeLatchedAtCreationAndWrapsTheBaseBuildersLayerFieldOnce()
		{
			var bb = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(bb, Does.Contain("public readonly bool FogResourceSites = false;"));
			Assert.That(bb, Does.Contain("bool FogResourceSitesOn => Info.FogResourceSites && switchesActive && !ablateFogResourceSites.Off(player, AblationIds.FogResourceSites);"));
			Assert.That(bb, Does.Contain("_ = ablateFogResourceSites.Off(player, AblationIds.FogResourceSites); // LATCH-LOAD-01"));
			Assert.That(bb, Does.Contain("resourceLayer = new FogResourceLayer(resourceLayer, player, () => FogResourceSitesOn);"));
			Assert.That(bb.Split("new FogResourceLayer(").Length - 1, Is.EqualTo(1), "one wrapper, at the one field the queue managers, the site search and the static helpers receive");
			Assert.That(Source("mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.FogResourceSites.cs"), Does.Contain("FogResourceSites = \"fog_resource_sites\""));

			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml.Split("FogResourceSites: true").Length - 1, Is.EqualTo(2), "armed in the expansion planner block and the genericbot base builder block only");
			var first = yaml.IndexOf("FogResourceSites: true", StringComparison.Ordinal);
			var second = yaml.IndexOf("FogResourceSites: true", first + 1, StringComparison.Ordinal);
			var plannerBlock = yaml.Substring(0, first);
			Assert.That(plannerBlock.Substring(plannerBlock.LastIndexOf("\n\tE", StringComparison.Ordinal), 40), Does.StartWith("\n\tExpansionPlannerBotModule:"));
			var block = yaml.Substring(0, second);
			Assert.That(block.Substring(block.LastIndexOf("\n\tB", StringComparison.Ordinal), 40), Does.StartWith("\n\tBaseBuilderBotModuleCA@generic"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  fog_resource_sites: [fog_resource_view]"));
			Assert.That(switches, Does.Contain("\n  fog_resource_sites: capability"));
			Assert.That(switches, Does.Contain("\n  fog_resource_sites:                #"));
		}

		[Test]
		public void TheWrapperAnswersFromTheSeamOnlyWhileArmedAndDelegatesEverythingElseToTheLiveLayer()
		{
			var src = Source("mods/CA/Traits/BotModules/BotModuleLogic/FogResourceLayer.cs");
			Assert.That(src, Does.Contain("if (armed())"));
			Assert.That(src, Does.Contain("seam.TryResourceTypeNow(cell, out var type, out var amount)"));
			Assert.That(src, Does.Contain("return live.GetResource(cell);"), "the live answer is the fallback, whatever declines");
			foreach (var member in new[] { "live.GetMaxDensity(", "live.CanAddResource(", "live.AddResource(", "live.RemoveResource(", "live.ClearResources(", "live.IsVisible(", "live.IsEmpty", "live.Info", "live.CellChanged += value", "live.CellChanged -= value" })
				Assert.That(src, Does.Contain(member));
		}

		[Test]
		public void ThePlannersRefineryFallbackScanReadsTheWrapperAndIsMarkedDirtyByBeliefChanges()
		{
			var src = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(src, Does.Contain("public readonly bool FogResourceSites = false;"));
			Assert.That(src, Does.Contain("bool FogResourceSitesOn => Info.FogResourceSites && !IsTraitDisabled && !ablateFogResourceSites.Off(player, AblationIds.FogResourceSites);"));
			Assert.That(src, Does.Contain("resourceLayer = live != null && Info.FogResourceSites ? new FogResourceLayer(live, player, () => FogResourceSitesOn) : live;"));
			Assert.That(src.Split("world.WorldActor.TraitOrDefault<IResourceLayer>()").Length - 1, Is.EqualTo(2), "the fallback wrapper's live read and the field-model build; no other raw read of the field");
			Assert.That(src, Does.Not.Contain("resourceLayer ??="), "the field is filled only by FallbackResourceLayer");
			Assert.That(src, Does.Contain("var layer = FallbackResourceLayer();"));
			Assert.That(src, Does.Contain("fallbackLayer.CellChanged += FallbackResourceDirty;"));
			Assert.That(src, Does.Contain("beliefSeam.ResourceBeliefChanged += FallbackDirtyCell;"), "a belief-only change marks the cell dirty like a live change");
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.LatchLoad.cs"), Does.Contain("ablateFogResourceSites.Off(player, AblationIds.FogResourceSites);"));
			Assert.That(Source("mods/CA/Traits/BotModules/IBotTeamMemory.cs"), Does.Contain("event System.Action<CPos> ResourceBeliefChanged;"));
			var situation = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			var evt = situation.Substring(situation.IndexOf("event System.Action<CPos> IBotTeamMemory.ResourceBeliefChanged", StringComparison.Ordinal));
			evt = evt.Substring(0, evt.IndexOf("bool IBotTeamMemory.TryKnownSiteCounts(", StringComparison.Ordinal));
			Assert.That(evt, Does.Contain("if (teamResource != null)\n					teamResource.BeliefChanged += value;"), "a bot without a joined view subscribes to nothing (teamResource is null for it)");
			Assert.That(evt, Does.Contain("if (teamResource != null)\n					teamResource.BeliefChanged -= value;"));
			Assert.That(evt, Does.Not.Contain("=> teamResource."), "no unguarded dereference");
			Assert.That(Source("mods/Cameo/Traits/BotModules/TeamResourceView.cs"), Does.Contain("public event Action<CPos> BeliefChanged"));
		}

		// Slice 8c (rides row fog_resource_view; no new row): the scout's site interest, the influence layer's grid fallback and the spacing advisor's frontage read the team's ore view; a declining seam keeps the live read.
		[Test]
		public void TheScoutInfluenceAndSpacingReadsGoThroughTheSeamAndKeepTheLiveReadWhenItDeclines()
		{
			var scout = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.cs");
			Assert.That(scout, Does.Contain("teamMemory = self.Owner.PlayerActor.TraitsImplementing<IBotTeamMemory>().FirstOrDefault();"));
			Assert.That(scout, Does.Contain("var cells = teamMemory != null && teamMemory.TryResourceIndiceView(resourceMap, i, out var believed) ? believed.Cells : indice.ResourceCellsCount;"));

			var layers = Source("mods/Cameo/Traits/BotModules/BotInfluenceLayers.cs");
			Assert.That(layers, Does.Contain("int tick, IBotTeamMemory resourceSeam = null)"), "optional: the world-free tests keep their five-argument call");
			Assert.That(layers, Does.Contain("var cellCount = resourceSeam != null && resourceSeam.TryResourceIndiceView(resourceMap, i, out var believed) ? believed.Cells : indice.ResourceCellsCount;"));
			Assert.That(Source("mods/Cameo/Traits/BotModules/BotSituation.cs"), Does.Contain(".FirstEnabledTraitOrDefault(), tick, this);"));

			var spacing = Source("mods/Cameo/Traits/BotModules/SpacingAdvisorBotModule.cs");
			Assert.That(spacing, Does.Contain("teamMemory.TryResourceTypeNow(c, out var seenType, out var seenAmount)"));
			Assert.That(spacing, Does.Contain("? (seenAmount > 0 ? seenType : null)"));
			Assert.That(spacing, Does.Contain(": resourceLayer.GetResource(c).Type;"), "the live layer answers whenever the seam declines");
		}

		[Test]
		public void TheNowReadTestsVisibilityBeforeItReadsTheLiveValue()
		{
			var src = Source("mods/Cameo/Traits/BotModules/TeamResourceView.cs");
			var now = src.Substring(src.IndexOf("public bool TryNow(", StringComparison.Ordinal));
			now = now.Substring(0, now.IndexOf("public bool TryAt(", StringComparison.Ordinal) > 0 ? now.IndexOf("/// <summary>True while the view serves", StringComparison.Ordinal) : now.Length);
			Assert.That(now.IndexOf("if (SeenNow(cell))", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(now.IndexOf("layer.GetResource(cell)", StringComparison.Ordinal)));
			Assert.That(now, Does.Contain("board.TryAt(cell, tick, out type, out amount, out _);"), "an unseen cell is answered from the remembered record");
			Assert.That(Source("mods/Cameo/Traits/BotModules/BotSituation.cs"), Does.Contain("return FogResourceViewOn && teamResource.TryNow(cell, player.World.WorldTick, out type, out amount);"));
		}

		[Test]
		public void OreAgeInterestIsBoundedAndZeroForFreshOrMissingMemory()
		{
			Assert.That(OpenRA.Mods.Cameo.Traits.BotModules.ScoutBotModule.OreAgeScore(1000, 0), Is.EqualTo(0));
			Assert.That(OpenRA.Mods.Cameo.Traits.BotModules.ScoutBotModule.OreAgeScore(1000, 1250), Is.EqualTo(500));
			Assert.That(OpenRA.Mods.Cameo.Traits.BotModules.ScoutBotModule.OreAgeScore(1000, 5000), Is.EqualTo(1000));
			Assert.That(OpenRA.Mods.Cameo.Traits.BotModules.ScoutBotModule.OreAgeScore(-1, 2500), Is.EqualTo(0));
			Assert.That(OpenRA.Mods.Cameo.Traits.BotModules.ScoutBotModule.OreAgeScore(4000, 2500), Is.EqualTo(3000));
		}

		[Test]
		public void OreAgeUsesTheGatedTeamViewInEachScoutPick()
		{
			var src = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.cs");
			Assert.That(src, Does.Contain("AblationIds.ScoutOreAge"));
			Assert.That(src, Does.Contain("scout.ore_age_interest_weight"));
			Assert.That(Source("packaging/learnables.yaml"), Does.Contain("    scout.ore_age_interest_weight:"));
			Assert.That(src, Does.Contain("resourceMap == null || teamMemory == null"));
			Assert.That(src, Does.Contain("oreAgeMemoTick == tick"));
			Assert.That(src.Split("OreAgeBonus(oreAgeInterest, i)").Length - 1, Is.EqualTo(6));
			Assert.That(src, Does.Contain("view.EverCells <= 0 || view.OldestEverAgeTicks <= 0"));
		}
	}
}
