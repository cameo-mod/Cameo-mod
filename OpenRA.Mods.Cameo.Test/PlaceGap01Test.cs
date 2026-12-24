#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// PLACE-ANYWHERE-GAP-01 (PT1213-PLACE, row place_gap_01): the 1-cell gap between buildings of any owner is placement legality in every search, including PLACE-ANYWHERE.
	/// The ring walk and the no-space dominance are pure rules; the wiring, the row and the spec rows are static pins.
	/// </summary>
	[TestFixture]
	public sealed class PlaceGap01Test
	{
		const string Logic = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");
		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static IEnumerable<CPos> Block(int x, int y, int w, int h)
		{
			for (var dy = 0; dy < h; dy++)
				for (var dx = 0; dx < w; dx++)
					yield return new CPos(x + dx, y + dy);
		}

		static bool Free(IEnumerable<CPos> footprint, int gap, params CPos[] buildings) => PlaceGapCA.RingFree(footprint, gap, c => buildings.Contains(c));

		[Test]
		public void ABuildingTouchingTheFootprintBlocksTheCell()
		{
			// A 2x2 footprint at (0,0)-(1,1): a building cell at (2,0) shares an edge with it.
			Assert.That(Free(Block(0, 0, 2, 2), 1, new CPos(2, 0)), Is.False);
		}

		[Test]
		public void ADiagonalNeighbourAlsoBlocks()
		{
			Assert.That(Free(Block(0, 0, 2, 2), 1, new CPos(2, 2)), Is.False);
			Assert.That(Free(Block(0, 0, 2, 2), 1, new CPos(-1, -1)), Is.False);
		}

		[Test]
		public void OneFreeCellBetweenIsLegal()
		{
			// The building cell at (3,0) leaves the column x = 2 free: one cell of gap.
			Assert.That(Free(Block(0, 0, 2, 2), 1, new CPos(3, 0)), Is.True);
			Assert.That(Free(Block(0, 0, 2, 2), 1, new CPos(3, 3)), Is.True);
		}

		[Test]
		public void TheFootprintItselfIsNeverARingCell()
		{
			// A building cell inside the footprint is the engine's overlap test, not the gap's: the ring excludes the footprint.
			Assert.That(Free(Block(0, 0, 2, 2), 1, new CPos(1, 1)), Is.True);
		}

		[Test]
		public void AGapOfZeroIsNoRule()
		{
			Assert.That(Free(Block(0, 0, 2, 2), 0, new CPos(2, 0)), Is.True);
			Assert.That(PlaceGapCA.MinGapCells, Is.EqualTo(1));
		}

		[Test]
		public void EveryRingCellIsAskedAtMostOnce()
		{
			var asked = new List<CPos>();
			PlaceGapCA.RingFree(Block(0, 0, 3, 3), 1, c =>
			{
				asked.Add(c);
				return false;
			});

			Assert.That(asked.Count, Is.EqualTo(asked.Distinct().Count()));
			Assert.That(asked.Count, Is.EqualTo(16), "a 3x3 footprint has a ring of 5x5 - 3x3 = 16 cells");
		}

		[Test]
		public void ATranslatedRingKeepsTheOldOrderAndReadsLiveBlockers()
		{
			var footprint = new[] { new CPos(0, 0), new CPos(1, 0), new CPos(0, 2), new CPos(2, 2) };
			var origin = new CPos(41, 12, 1);
			var translated = footprint.Select(tile => origin + (tile - CPos.Zero)).ToArray();
			var originalWalk = new List<CPos>();
			PlaceGapCA.RingFree(translated, PlaceGapCA.MinGapCells, c =>
			{
				originalWalk.Add(c);
				return false;
			});

			var ring = PlaceGapCA.RingOffsets(footprint, PlaceGapCA.MinGapCells);
			var cachedWalk = new List<CPos>();
			Assert.That(PlaceGapCA.RingFree(origin, ring, c =>
			{
				cachedWalk.Add(c);
				return false;
			}), Is.True);
			Assert.That(cachedWalk, Is.EqualTo(originalWalk));

			var buildings = new HashSet<CPos>();
			Assert.That(PlaceGapCA.RingFree(origin, ring, buildings.Contains), Is.True);
			buildings.Add(originalWalk[^1]);
			Assert.That(PlaceGapCA.RingFree(origin, ring, buildings.Contains), Is.False);
			buildings.Clear();
			Assert.That(PlaceGapCA.RingFree(origin, ring, buildings.Contains), Is.True);
		}

		[Test]
		public void TheRearIsNotNearerTheEnemyThanTheBaseCentre()
		{
			var baseCenter = new CPos(10, 10);
			var enemy = new CPos(30, 10);
			Assert.That(PlaceGapCA.IsRear(new CPos(5, 10), baseCenter, enemy), Is.True);
			Assert.That(PlaceGapCA.IsRear(new CPos(10, 40), baseCenter, enemy), Is.True, "level with the centre, to the side: not nearer the enemy by distance");
			Assert.That(PlaceGapCA.IsRear(new CPos(16, 10), baseCenter, enemy), Is.False, "forward");
			Assert.That(PlaceGapCA.IsRear(new CPos(16, 10), baseCenter, null), Is.True, "no known enemy: no front");
		}

		[Test]
		public void TheSwitchIsOffInCodeAndArmedInAiYaml()
		{
			Assert.That(Source(Logic + "../BaseBuilderBotModuleCA.cs"), Does.Contain("public readonly bool PlaceGap = false;"));
			Assert.That(Source(Logic + "../BaseBuilderBotModuleCA.cs"), Does.Contain("public bool PlaceGapArmed => Info.PlaceGap && switchesActive;"));
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"(?m)^\t\tPlaceGap: true$").Count, Is.EqualTo(1));
		}

		[Test]
		public void TheAblationRowIsPlaceGapAndIsInTheRegistry()
		{
			Assert.That(AblationIds.PlaceGap01, Is.EqualTo("place_gap_01"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("place_gap_01"));
		}

		[Test]
		public void EverySearchAdmitsACellOnlyThroughTheGapTest()
		{
			var q = Source(Logic + "BaseBuilderQueueManagerCA.cs");
			Assert.That(Regex.Matches(q, @"Any\(ownBuildingBuffer\.Contains\)\) && SpaceGapOk\(actorInfo, bi, cell\)").Count, Is.EqualTo(5),
				"the preferred search (Legal), ranked list, crawl advance search, plain loop and defence advisor use the native gap predicate");
			Assert.That(q, Does.Contain("|| !RingClear(cell))"), "the advisor legal-cell list still rejects a blocked spacing ring");
			Assert.That(q, Does.Contain("if (PlaceGapOn && !bi.AllowInvalidPlacement && !GapExempt(actorInfo))\n\t\t\t\tPlaceGapCA.RingFree("),
				"the cached ring uses the same feature gate and placement exemptions");
			// PERF-ANNULUS-01: the advisor legal-cell list makes the same buffer test through AdvisorBuffered, on the same footprint offsets and still right before the ring test (6 -> 5 + 1).
			Assert.That(Regex.Matches(q, @"Any\(ownBuildingBuffer\.Contains\)").Count, Is.EqualTo(5), "no admission test is left without the gap");
			Assert.That(q, Does.Contain("|| BaseBuilderQueueEvalCA.AdvisorBuffered(cell, footprint, bi.AllowInvalidPlacement, ownBuildingBuffer)\n\t\t\t\t\t|| !RingClear(cell))\n\t\t\t\t\tcontinue;"),
				"the advisor legal-cell list tests the buffer, then the spacing ring");
			Assert.That(Regex.Matches(q, @"AdvisorBuffered\(").Count, Is.EqualTo(1));

			var a = Source(Logic + "BaseBuilderQueueManagerCA.PlaceAnywhere01.cs");
			Assert.That(a, Does.Contain("&& !baseBuilder.PlacementMasked(item.Item, cell)\n\t\t\t\t\t&& !BaseBuilderBotModuleCA.CrawlFootprintBlocked(objectivePlan, bi, cell)\n\t\t\t\t\t&& PlaceAnywhereGapOk(actorInfo, bi, cell)\n\t\t\t\t\t&& FragileRearWideAllows(item, actorInfo, cell));"),
				"PLACE-ANYWHERE keeps the placement mask and gap while excluding the active crawl footprint");
		}

		[Test]
		public void TheGapIsAnyOwnerAndExemptsWallsAndGates()
		{
			var g = Source(Logic + "BaseBuilderQueueManagerCA.PlaceGap01.cs");
			Assert.That(g, Does.Contain("world.ActorMap.GetActorsAt(cell)"), "any owner: the world's actors, not the own list");
			Assert.That(g, Does.Contain("info.HasTraitInfo<LineBuildInfo>() || info.HasTraitInfo<LineBuildNodeInfo>() || info.HasTraitInfo<GateInfo>()"));
			Assert.That(g, Does.Contain("if (!PlaceGapOn || bi.AllowInvalidPlacement || GapExempt(actorInfo))"));
			Assert.That(g, Does.Contain("PlaceGapCA.RingOffsets(bi.Tiles(CPos.Zero), PlaceGapCA.MinGapCells)"), "the cached clamp is still a constant");
			Assert.That(g, Does.Contain("PlaceGapCA.RingFree(bi.Tiles(cell), PlaceGapCA.MinGapCells, gapBlockedAt)"), "the packed-boundary fallback uses the same clamp");
			Assert.That(g, Does.Contain("return PlaceGapCA.RingFree(cell, ring, gapBlockedAt);"), "the hot path still reads the live blockers");
		}

		[Test]
		public void OnlyAFragileItemMayDropTheGapAndOnlyInTheRear()
		{
			var g = Source(Logic + "BaseBuilderQueueManagerCA.PlaceGap01.cs");
			Assert.That(g, Does.Contain("if (!placeGapFragile)\n\t\t\t\treturn SpaceGapOk(actorInfo, bi, cell);"), "a non-fragile item keeps the gap in every phase");
			Assert.That(g, Does.Contain("PlaceGapCA.IsRear(cell, placeGapBase, placeGapAnchor) && (placeGapPhase == 1 || SpaceGapOk(actorInfo, bi, cell))"));

			var a = Source(Logic + "BaseBuilderQueueManagerCA.PlaceAnywhere01.cs");
			Assert.That(a, Does.Contain("placeGapFragile = (PlaceGapOn || refineryReleased) && baseBuilder.IsFragileType(item.Item);"), "the existing fragile classification, no type list");
			Assert.That(a, Does.Contain("if (step.Complete && step.Found == null && placeGapFragile && placeGapPhase == 0)"), "phase 1 only after a full gap-legal rear pass found nothing");
			Assert.That(a, Does.Contain("placeGapPhase = 1;"));
		}

		[Test]
		public void ThePlacementReasonIsLogged()
		{
			var g = Source(Logic + "BaseBuilderQueueManagerCA.PlaceGap01.cs");
			Assert.That(g, Does.Contain("\"fragile_gap_skipped\""));
			Assert.That(g, Does.Contain("\"forward_widened\""));
			Assert.That(g, Does.Contain("\"gap_kept\""));
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.cs"), Does.Contain("PlaceAnywhereLog(placeGapReason, currentBuilding.Item, location, true);"));
		}

		[Test]
		public void ANoSpaceVerdictFallsIntoTheExistingFailurePath()
		{
			var q = Source(Logic + "BaseBuilderQueueManagerCA.cs");
			// REFINERY-EXIT logging put the refinery's exit row inside the braces; the exit is still `return false` (an incomplete preferred pass waits).
			Assert.That(q, Does.Contain("if (preferredIncomplete && location == null && !PlaceGapVerdictIsFinal)\n\t\t\t{\n\t\t\t\tif (IsRefineryItem(currentBuilding.Item))\n\t\t\t\t\tRefineryExitLog(\"preferred_incomplete\", currentBuilding.Item, RefineryHandoffsOf(queue, currentBuilding), \"\");\n\t\t\t\treturn false;\n\t\t\t}"));
			Assert.That(q, Does.Contain("PlaceAnywhereLog(\"no_legal_cell\", currentBuilding.Item, null, false);"));
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.PlaceAnywhere01.cs"), Does.Contain("BeginUnrestricted(item, actorInfo, placeGapFragile ? \"rear\" : \"spacing\")"));
			Assert.That(q, Does.Not.Contain("NoGapSpaceFor"), "no per-footprint no-space memo (Fable F1/F2)");
			Assert.That(q, Does.Not.Contain("NoteNoGapSpace"));
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.PlaceGap01.cs"), Does.Contain("PlaceGapOn && placeAnywhereRan && placeAnywhereComplete && !placeAnywhereFound"));
		}

		[Test]
		public void OnlyRealStructuresCountAsNeighbours()
		{
			var g = Source(Logic + "BaseBuilderQueueManagerCA.PlaceGap01.cs");
			Assert.That(g, Does.Contain("info.HasTraitInfo<BuildingInfo>() && info.HasTraitInfo<ISelectableInfo>() && !GapExempt(info)"), "trees, rocks and husks have Building but no selection trait: terrain");
			Assert.That(g, Does.Contain("if (!world.Map.Contains(cell) || !world.ActorMap.AnyActorsAt(cell))"));
			Assert.That(g, Does.Contain("IsGapStructure(a.Info)"));
		}

		[Test]
		public void ARingCellFarFromEveryTileOfAnLShapeIsNotAsked()
		{
			// L footprint: (0,0) (1,0) (0,1) (0,2).
			var asked = new List<CPos>();
			PlaceGapCA.RingFree(new[] { new CPos(0, 0), new CPos(1, 0), new CPos(0, 1), new CPos(0, 2) }, 1, c =>
			{
				asked.Add(c);
				return false;
			});

			Assert.That(asked, Does.Not.Contain(new CPos(3, 2)), "farther than 1 from every tile");
			Assert.That(asked, Does.Not.Contain(new CPos(0, 0)), "a footprint tile");
			Assert.That(asked, Does.Contain(new CPos(1, 1)), "inside the bounding box, beside the L: a ring cell");
			Assert.That(asked.Count, Is.EqualTo(asked.Distinct().Count()));
		}

		[Test]
		public void TheSpecRowsAreInTheIncrementCatalogue()
		{
			var inc = Fixture("increment_switches.yaml");
			Assert.That(inc, Does.Contain("place_gap_01: restraint"));
			Assert.That(Regex.IsMatch(inc, @"(?m)^  place_gap_01: *#.*\n    BaseBuilderBotModuleCA@generic:\n      PlaceGap: true$"), Is.True);
		}
	}
}
