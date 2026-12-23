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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// BWM step 5 slice 8a-4 (row fog_resource_view): the world-aware host of the team's ore table, pinned on source (nothing is compiled or run by these pins). The visible-first order, the
	// event-marks-only rule, the lazy seed, the join conditions and the seam on IBotTeamMemory.
	[TestFixture]
	public sealed class TeamResourceViewTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string View = "mods/Cameo/Traits/BotModules/TeamResourceView.cs";

		[Test]
		public void TheLiveValueIsReadOnlyForACellSomeLivingMemberSeesAndTheEventOnlyMarks()
		{
			var src = Source(View);
			Assert.That(src, Does.Contain("if (m.WinState == WinState.Undefined && m.Shroud.IsVisible(cell))"), "a living member's shroud, as the team memory board does");
			Assert.That(src, Does.Contain("board.Sweep(tick, SweepBudget, seenNow, live);"), "the board tests visibility before it asks for the live value");
			Assert.That(src, Does.Contain("void OnCellChanged(CPos cell, string type) => board.MarkDirty(cell);"), "the event carries no value into the table");
			Assert.That(src.Split("layer.GetResource(").Length - 1, Is.EqualTo(3), "the live layer is read in exactly three places: the authored seed, the sweep value and the visible-now read (behind SeenNow)");
		}

		[Test]
		public void TheTableIsSeededOnceFromTheAuthoredMapAtTheFirstJoinAndSweptOncePerTick()
		{
			var src = Source(View);
			var join = src.Substring(src.IndexOf("public void Join(", StringComparison.Ordinal));
			join = join.Substring(0, join.IndexOf("bool SeenNow(", StringComparison.Ordinal));
			Assert.That(join.IndexOf("if (started)", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(join.IndexOf("board.Seed(Authored());", StringComparison.Ordinal)), "one seed per team");
			Assert.That(join.IndexOf("board.Seed(Authored());", StringComparison.Ordinal), Is.LessThan(join.IndexOf("layer.CellChanged += OnCellChanged;", StringComparison.Ordinal)));
			Assert.That(join, Does.Contain("if (layer == null)"), "a map without a resource layer serves nothing");

			var serve = src.Substring(src.IndexOf("bool Serve(int tick)", StringComparison.Ordinal));
			Assert.That(serve, Does.Not.Contain("Seed("), "no seed walk in a game tick (PERF RULE)");
			Assert.That(serve, Does.Contain("board.Sweep(tick, SweepBudget, seenNow, live);"));
		}

		[Test]
		public void TheDevRowReportsTheBoardCountersAndIsAbsentFromRelease()
		{
			var src = Source(View);
			var at = src.IndexOf("#if CAMEO_DEV_LOGGING\n\t\t\t// DEV row", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThan(0));
			var row = src.Substring(at, src.IndexOf("#endif", at, StringComparison.Ordinal) - at);
			Assert.That(row, Does.Contain("dirty_overflows={board.DirtyOverflows}").And.Contain("full_refusals={board.FullRefusals}").And.Contain("dirty_queued={board.DirtyQueued}"));
			Assert.That(row, Does.Not.Contain("?."), "no null-conditional on a conditional call");
		}

		[Test]
		public void TheRegionViewIsCachedOnTheEnginesRefreshTickAndUsesTheEnginesCellSet()
		{
			var src = Source(View);
			Assert.That(src, Does.Contain("if (cache.RefreshTick[index] != indice.LastRefreshTick)"));
			Assert.That(src, Does.Contain("world.Map.FindTilesInAnnulus(indice.IndiceCenter, 0, map.GetIndiceScanRadius())"));
			Assert.That(src, Does.Contain("t => t != null && valuable.Contains(t)"), "the engine's ValuableResourceTypes decide what counts");
			Assert.That(src, Does.Contain("cache.Generation != map.Generation"), "a new grid is a new cache");
		}

		[Test]
		public void TheBotJoinsOnlyWithTheRowOnAndTheTeamMemoryJoinedAndReadsThroughTheLatchedDoor()
		{
			var situation = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(situation, Does.Contain("if (Info.FogResourceView01 && teamMember != null)"), "needs bwm_team_memory: only a bot that joined the memory board");
			Assert.That(situation, Does.Contain("_ = ablateFogResourceView.Off(player, AblationIds.FogResourceView); // LATCH-LOAD-01"));
			Assert.That(situation, Does.Contain("bool FogResourceViewOn => teamResource != null && !IsTraitDisabled && !ablateFogResourceView.Off(player, AblationIds.FogResourceView);"));
			Assert.That(situation, Does.Contain("return FogResourceViewOn && teamResource.TryIndiceView(map, index, player.World.WorldTick, out view);"));
			Assert.That(situation, Does.Contain("return FogResourceViewOn && teamResource.TryAt(cell, player.World.WorldTick, out type, out amount, out ageTicks);"));

			var seam = Source("mods/CA/Traits/BotModules/IBotTeamMemory.cs");
			Assert.That(seam, Does.Contain("bool TryResourceIndiceView(ResourceMapBotModule map, int index, out IndiceResourceView view);"));
			Assert.That(seam, Does.Contain("bool TryResourceAt(CPos cell, out string type, out int amount, out int ageTicks);"));
		}

		[Test]
		public void ThePlannerReadsTheFieldCellsAndCentreThroughTheSeamAndKeepsTheLivePathWhenItDeclines()
		{
			var src = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			var loop = src.Substring(src.IndexOf("for (var i = 0; i < resourceMap.GetIndicesLength(); i++)", StringComparison.Ordinal));
			loop = loop.Substring(0, loop.IndexOf("SlowCallMark(SlowMarkFields);", StringComparison.Ordinal));
			Assert.That(loop, Does.Contain("var liveCells = field?.ResourceCellsCount ?? 0;"), "the live value is the default");
			Assert.That(loop, Does.Contain("FogResourceViewSeam() is { } resourceSeam && resourceSeam.TryResourceIndiceView(resourceMap, i, out var seenView)"));
			Assert.That(loop, Does.Not.Contain("field.ResourceCellsCount"), "no direct live read is left in the scoring loop");
			Assert.That(loop, Does.Not.Contain("field.ResourceCellsCenter;\n\t\t\t\t\tinitial"), "the first-seen value comes from the same view");
			Assert.That(loop, Does.Contain("initialCells[i] = value = liveCells;"));
			Assert.That(loop, Does.Contain("EffectiveCenter(liveCells, liveCenter, initialCenters[i])"));
		}

		[Test]
		public void TheHarvesterReadsEveryFieldCellCountAndCentreThroughOneDoor()
		{
			var module = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs");
			var safe = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.HarvSafe01.cs");
			Assert.That(module, Does.Contain("teamMemory.TryResourceIndiceView(resourceMapModule, indice.IndiceIndex.Y * resourceMapModule.GetIndiceColumnCount() + indice.IndiceIndex.X, out var view)"), "the engine grid layout: index = y * columns + x");
			Assert.That(module.Split("resourceLayer.GetResource(").Length - 1, Is.EqualTo(2), "the layer is read in the per-cell filler at load and in the door's live fallback only");
			Assert.That(module.Split("ValuableOreCell(c)").Length - 1, Is.EqualTo(2), "both annulus scans use the door");
			Assert.That(module.Split("ResourceCellsCount").Length - 1, Is.EqualTo(2), "only the door's comment and its live fallback read the engine count");
			Assert.That(module.Split("ResourceCellsCenter").Length - 1, Is.EqualTo(2), "only the door's comment and its live fallback read the engine centre");
			Assert.That(safe, Does.Not.Contain("ResourceCellsCount"));
			Assert.That(safe, Does.Not.Contain("ResourceCellsCenter"));
			Assert.That(safe, Does.Contain("var center = fieldCells > 0 ? fieldCentre : indice.IndiceCenter;"));
		}

		[Test]
		public void TheHarvestTargetsAreCellsTheTeamRemembersOreOnAndTheDoorReportsServingWhenItHasNoOre()
		{
			var module = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs");
			Assert.That(module, Does.Contain("teamMemory == null || !teamMemory.TryResourceAt(cell, out _, out var amount, out _) || amount > 0;"), "not serving = every cell, as before");
			Assert.That(module, Does.Contain("claimLayer.CanClaimCell(actor, kvp.Key) &&\n\t\t\t\t\tCellOreKnown(kvp.Key))"));

			var view = Source(View);
			var at = view.Substring(view.IndexOf("public bool TryAt(", StringComparison.Ordinal));
			Assert.That(at, Does.Contain("if (!Serve(tick))\n\t\t\t\treturn false;\n\n\t\t\tboard.TryAt(cell, tick, out type, out amount, out ageTicks);\n\t\t\treturn true;"), "true while serving, even for a cell with no known ore");
		}

		[TestCase(0)]
		[TestCase(9)]
		public void HiddenLastCellDoesNotChangeTheGateOrTargetTypeUntilSeen(int hidden)
		{
			var board = new TeamResourceBoard();
			var cell = new CPos(1, 2);
			board.Seed(new[] { (cell, "Ore", 2), (cell, "Ore", 2) });
			board.MarkDirty(cell);
			board.Sweep(10, 8, _ => false, _ => throw new InvalidOperationException());
			Assert.That(board.HasKnownOre && board.HasOreAt(cell), Is.True);
			Assert.That(board.PositiveCells().Single().Value, Is.EqualTo("Ore"));
			board.Sweep(11, 8, _ => true, _ => ("Gems", hidden));
			Assert.That(board.HasKnownOre, Is.EqualTo(hidden > 0));
			Assert.That(board.HasOreAt(cell), Is.EqualTo(hidden > 0));
			Assert.That(board.PositiveCells().Select(p => p.Value), Is.EqualTo(hidden > 0 ? new[] { "Gems" } : Array.Empty<string>()));
			board.Note(cell, null, 0, 12);
			board.Note(cell, null, 0, 13);
			Assert.That(board.Count, Is.EqualTo(1));
			Assert.That(board.HasKnownOre, Is.False);
			board.Note(cell, "Ore", 1, 14);
			Assert.That(board.HasKnownOre, Is.True);
		}

		[Test]
		public void UnknownGrowthReturnsThroughTheSweepEvenWhenNoOreWasKnown()
		{
			var board = new TeamResourceBoard();
			var cell = new CPos(4, 4);
			board.MarkDirty(cell);
			board.Sweep(12, 8, _ => false, _ => throw new InvalidOperationException());
			Assert.That(board.HasKnownOre, Is.False);
			board.Sweep(13, 8, _ => true, _ => ("Ore", 1));
			Assert.That(board.PositiveCells().Single().Key, Is.EqualTo(cell));
			Assert.That(board.HasKnownOre, Is.True);
		}

		[Test]
		public void HarvesterOwnSightPrecedesMemoryAndOnlyDeclineUsesTheLiveGate()
		{
			var src = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs");
			Assert.That(src, Does.Contain("public readonly bool HarvesterKnownOre01 = false;"));
			Assert.That(src, Does.Contain("Info.HarvesterKnownOre01 && !ablateKnownOre.Off(player, AblationIds.HarvesterKnownOre01)"));
			Assert.That(src, Does.Contain("known == null ? resourceLayer.IsEmpty : !known.HasKnownOre && visibleOre.Count == 0"));
			Assert.That(src, Does.Contain("player.Shroud.OnShroudChanged += OreSightChanged;").And.Contain("player.Shroud.OnShroudChanged -= OreSightChanged;"));
			Assert.That(src, Does.Contain("player.Shroud.IsVisible(cell) && resourceTypesByCell.TryGetValue(cell, out var type)"));
			Assert.That(src, Does.Contain("if (!player.Shroud.IsVisible(pair.Key))\n\t\t\t\t\tyield return pair;"));
			Assert.That(src, Does.Contain("var targets = known != null\n\t\t\t\t? HarvestCells(known)"));
			Assert.That(Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.HarvSafe01.cs"), Does.Contain("HarvestCells(known).Any("));
			Assert.That(Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.HarvIncomeEdge01.cs"), Does.Contain("known == null || player.Shroud.IsVisible(c) ? resourceTypesByCell.ContainsKey(c) : known.HasOreAt(c)"));
			Assert.That(Source("mods/Cameo/Traits/BotModules/BotSituation.cs"), Does.Contain("FogResourceViewOn ? teamResource.HarvesterOre(player.World.WorldTick) : null"));
			Assert.That(Source(View), Does.Contain("HarvesterOre(int tick) => Serve(tick) ? board : null;"));
			Assert.That(Source("packaging/ai.yaml").Split("HarvesterKnownOre01: true").Length, Is.EqualTo(2));
		}
	}
}
