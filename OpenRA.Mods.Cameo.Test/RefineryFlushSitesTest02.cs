#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// G-REF-2 (M1-b; G_REF_2_DESIGN_01 3b860a12 + DESIGN_02 e57af5aa, Fable PASS 0a4182fa with C1-C5): the one flush owner, its three readers and the link carry.
	// World-free tests of RefineryFlushSites plus source pins of the readers, the switch and the engine mirror.
	[TestFixture]
	public sealed class RefineryFlushSitesTest02
	{
		// GATE-FIX e738fb65 successor: source shape changed in reviewed commit 10e1e1e72; pinned original remains unedited.
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Bbqm = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs";
		const string Eval = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueEvalCA.cs";
		const string Planner = "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs";
		const string Flush = "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.RefineryFlush.cs";
		const string Link01 = "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlLink01.cs";

		static readonly CVec[] OneCell = { new(0, 0) };

		static string Section(string text, string start, string end)
		{
			var a = text.IndexOf(start, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), start);
			var b = text.IndexOf(end, a + start.Length, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), end);
			return text[a..b];
		}

		// A 1x1 refinery, a two-cell field and one buildable tile east of it: the domain is the gap ring within Adjacent 2 of that tile.
		static RefineryFlushSites TwoCellField(out long key, out List<CPos> field, out List<CPos> near)
		{
			var s = new RefineryFlushSites();
			s.UseType("proc", OneCell);
			key = RefineryFlushSites.Key(0, 1);
			field = new List<CPos> { new(10, 10), new(11, 10) };
			near = new List<CPos> { new(14, 10) };
			s.BeginReplan();
			s.Prepare(key, field, RefineryFlushSites.CellsKeyOf(field), near, RefineryFlushSites.CellsKeyOf(near), 2);
			return s;
		}

		[Test]
		public void TheDomainIsTheGapRingWithinAdjacentOfTheFrontierNearestFirst()
		{
			var zone0 = RefineryFlushSites.Dilate(new[] { new CPos(10, 10), new CPos(11, 10) });
			var zone1 = RefineryFlushSites.Dilate(zone0);
			zone1.ExceptWith(zone0);
			var domain = RefineryFlushSites.Domain(zone0, zone1, OneCell, new CVec(0, 0), new CVec(0, 0), new[] { new CPos(14, 10) }, 2, 192, out var capped);

			Assert.That(capped, Is.False);
			Assert.That(domain, Has.Count.EqualTo(10), "x 12..13 (within 2 of x 14), y 8..12 (gap 0 and gap 1 rows)");
			Assert.That(domain.All(c => c.X >= 12 && c.Y >= 8 && c.Y <= 12), Is.True);
			Assert.That(domain.Take(3), Is.EqualTo(new[] { new CPos(13, 9), new CPos(13, 10), new CPos(13, 11) }), "nearest the frontier first (distance 1), then X, then Y");
			Assert.That(domain[3], Is.EqualTo(new CPos(12, 8)));
		}

		[Test]
		public void TheDomainIsCappedAndACappedNoneNeverParksButStillLeavesTheClaim()
		{
			var s = new RefineryFlushSites();
			s.UseType("proc", OneCell);
			var key = RefineryFlushSites.Key(0, 2);
			var field = Enumerable.Range(0, 100).Select(x => new CPos(x, 0)).ToList();
			var near = Enumerable.Range(0, 100).Select(x => new CPos(x, 3)).ToList();
			s.BeginReplan();
			s.Prepare(key, field, RefineryFlushSites.CellsKeyOf(field), near, RefineryFlushSites.CellsKeyOf(near), 3);
			Assert.That(s.Stats(key).Candidates, Is.EqualTo(RefineryFlushSites.MaxCandidates));

			for (var i = 0; i < 10 && s.NeedsTests(key); i++)
				s.Step(key, _ => RefineryFlushSites.Illegal, RefineryFlushSites.ChecksPerReplan);

			Assert.That(s.Verdict(key, out var capped), Is.EqualTo(RefineryFlushVerdict.None));
			Assert.That(capped, Is.True, "DEV reports it as capped");
			Assert.That(RefineryFlushSites.ParkDecision(RefineryFlushVerdict.None, capped, 1), Is.EqualTo(RefineryFlushPark.Continue), "C1: a capped None is not a proven None");
			Assert.That(RefineryFlushSites.ClaimExcluded(RefineryFlushVerdict.None, false), Is.True, "the claim filter may keep excluding it");
		}

		[Test]
		public void StepsAreBudgetedAndTheVerdictIsPendingUntilTheScanFinishes()
		{
			var s = TwoCellField(out var key, out _, out _);
			var tested = new List<CPos>();
			byte Test(CPos c)
			{
				tested.Add(c);
				return c == new CPos(12, 12) ? RefineryFlushSites.Encode(1, false) : RefineryFlushSites.Illegal;
			}

			Assert.That(s.Step(key, Test, 4), Is.EqualTo(4));
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.Pending));
			Assert.That(s.Step(key, Test, 4), Is.EqualTo(4));
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.Pending));
			Assert.That(s.Step(key, Test, 4), Is.EqualTo(2), "10 candidates");
			Assert.That(s.Verdict(key, out var capped), Is.EqualTo(RefineryFlushVerdict.Placeable));
			Assert.That(capped, Is.False);
			Assert.That(tested.Distinct().Count(), Is.EqualTo(10), "each candidate once");

			var legal = new List<RefineryFlushCell>();
			s.LegalCells(key, legal);
			Assert.That(legal.Single().TopLeft, Is.EqualTo(new CPos(12, 12)));
			Assert.That(legal.Single().Gap, Is.EqualTo(1));
		}

		[Test]
		public void AnEmptyDomainIsAFinishedNone()
		{
			var s = new RefineryFlushSites();
			s.UseType("proc", OneCell);
			var key = RefineryFlushSites.Key(0, 3);
			var field = new List<CPos> { new(10, 10) };
			var far = new List<CPos> { new(40, 40) };
			s.BeginReplan();
			s.Prepare(key, field, RefineryFlushSites.CellsKeyOf(field), far, RefineryFlushSites.CellsKeyOf(far), 2);
			s.Step(key, _ => RefineryFlushSites.Encode(0, false), 48);
			Assert.That(s.Verdict(key, out var capped), Is.EqualTo(RefineryFlushVerdict.None));
			Assert.That(capped, Is.False);
		}

		[Test]
		public void PendingUsesTheLastFinishedVerdictWhileARescanRuns()
		{
			var s = TwoCellField(out var key, out _, out _);
			s.Step(key, _ => RefineryFlushSites.Encode(0, false), 48);
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.Placeable));

			s.Invalidate(new[] { new CPos(12, 8) }, 1);
			Assert.That(s.NeedsTests(key), Is.True);
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.Placeable), "K2: the last finished verdict stands meanwhile");

			s.Step(key, _ => RefineryFlushSites.Illegal, 48);
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.Placeable), "untouched cells keep their legal result");
		}

		[Test]
		public void FirstScanParkContinuesAndTheClaimStaysClaimable()
		{
			Assert.That(RefineryFlushSites.ParkDecision(RefineryFlushVerdict.Pending, false, 1), Is.EqualTo(RefineryFlushPark.Continue));
			Assert.That(RefineryFlushSites.ClaimExcluded(RefineryFlushVerdict.Pending, false), Is.False);
			Assert.That(RefineryFlushSites.ClaimExcluded(RefineryFlushVerdict.Placeable, false), Is.False);
		}

		[Test]
		public void TheIncrementalRescanTouchesOnlyTheChangedWindow()
		{
			var s = new RefineryFlushSites();
			s.UseType("proc", OneCell);
			var key = RefineryFlushSites.Key(0, 4);
			var field = Enumerable.Range(0, 30).Select(x => new CPos(x, 0)).ToList();
			var near = Enumerable.Range(0, 30).Select(x => new CPos(x, 3)).ToList();
			s.BeginReplan();
			s.Prepare(key, field, RefineryFlushSites.CellsKeyOf(field), near, RefineryFlushSites.CellsKeyOf(near), 3);
			for (var i = 0; i < 10 && s.NeedsTests(key); i++)
				s.Step(key, _ => RefineryFlushSites.Encode(0, false), 48);

			var all = s.Stats(key).Candidates;
			s.Invalidate(new[] { new CPos(0, 0) }, 2);
			var retested = s.Stats(key).Candidates - s.Stats(key).Tested;
			Assert.That(retested, Is.GreaterThan(0));
			Assert.That(retested, Is.LessThan(all / 3), "only the cells around the change, not the whole field");
			Assert.That(s.Stats(key).Rescans, Is.EqualTo(2), "the first scan and this one");
		}

		[Test]
		public void TheStaticKeyIgnoresMovingActorsAndChangesOnAStaticAddOrRemove()
		{
			// The planner feeds the change log only from static occupants (FlushActorChanged); the owner itself only sees changed cells.
			var flush = Source(Flush);
			var changed = Section(flush, "void FlushActorChanged(Actor a)", "long FlushFieldKey(");
			Assert.That(changed, Does.Contain("if (bi == null && a.Info.HasTraitInfo<IMoveInfo>())\n\t\t\t\treturn;"), "a moving actor never changes a verdict");
			Assert.That(changed, Does.Contain("flushChangedAll = true;"), "a refinery anywhere rescans every field");
			Assert.That(flush, Does.Contain("world.ActorAdded += FlushActorChanged;"));
			Assert.That(flush, Does.Contain("world.ActorRemoved += FlushActorChanged;"));
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpandFix.cs"), Does.Contain("UnhookRefineryTxn();\n\t\t\tUnhookRefineryFlush();"));

			// No timer: the same keys never rebuild, a new frontier key rebuilds and keeps the results of candidates that stay.
			var s = TwoCellField(out var key, out var field, out var near);
			s.Step(key, _ => RefineryFlushSites.Encode(0, false), 48);
			s.BeginReplan();
			Assert.That(s.Prepare(key, field, RefineryFlushSites.CellsKeyOf(field), near, RefineryFlushSites.CellsKeyOf(near), 2), Is.False);
			var grown = new List<CPos>(near) { new(15, 10) };
			Assert.That(s.Prepare(key, field, RefineryFlushSites.CellsKeyOf(field), grown, RefineryFlushSites.CellsKeyOf(grown), 2), Is.True);
			Assert.That(s.NeedsTests(key), Is.False, "the domain did not grow (x 15 adds no closer ring cell), results survived");
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.Placeable));

			var moved = new List<CPos> { new(10, 10), new(11, 10), new(12, 10) };
			s.Prepare(key, moved, RefineryFlushSites.CellsKeyOf(moved), near, RefineryFlushSites.CellsKeyOf(near), 2);
			Assert.That(s.NeedsTests(key), Is.True, "new field cells move the gaps: everything is re-tested");
		}

		[Test]
		public void AResourceCellThatEmptiesRescansTheCellsAroundIt()
		{
			// Fable K1: a field whose only flush cell had its dock on ore reads None; the ore empties; the cells around that resource cell are re-tested and the field turns Placeable.
			var s = TwoCellField(out var key, out _, out _);
			var oreGone = false;
			byte Test(CPos c) => oreGone && c == new CPos(13, 10) ? RefineryFlushSites.Encode(0, false) : RefineryFlushSites.Illegal;
			s.Step(key, Test, 48);
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.None));

			oreGone = true;
			s.Invalidate(new[] { new CPos(14, 10) }, 2);
			s.Step(key, Test, 48);
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.Placeable));

			var flush = Source(Flush);
			Assert.That(flush, Does.Contain("flushResourceEvents.CellChanged += FlushResourceChanged;"));
			Assert.That(flush, Does.Contain("flushResourceEvents.CellChanged -= FlushResourceChanged;"));
			var handler = Section(flush, "void FlushResourceChanged(CPos cell, string type)", "long FlushFieldKey(");
			Assert.That(handler, Does.Contain("if (type != null || flushChangedAll)\n\t\t\t\treturn;\n\n\t\t\tflushChangedCells.Add(cell);"), "only an emptied cell; growth is left to the NOW test");
		}

		[Test]
		public void AHarvesterOnTheRingKeepsTheVerdictAndThePlacerDefers()
		{
			// K1: the static test ignores the harvester (the moving-actor rule); the placer's NOW failure hands the cell back for a STATIC re-test, which stays legal.
			Assert.That(RefineryFlushSites.OccupantBlocksStatic(canMove: true, isBuilding: false), Is.False);
			var s = TwoCellField(out var key, out _, out _);
			s.Step(key, c => c == new CPos(13, 10) ? RefineryFlushSites.Encode(0, false) : RefineryFlushSites.Illegal, 48);
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.Placeable));

			s.InvalidateCell(key, new CPos(13, 10));
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.Placeable), "traffic never changes the verdict");
			s.Step(key, c => c == new CPos(13, 10) ? RefineryFlushSites.Encode(0, false) : RefineryFlushSites.Illegal, 48);
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.Placeable));

			var bbqm = Source(Bbqm);
			Assert.That(bbqm, Does.Contain("spacingLaw.RefineryFlushNowFailed(claimFieldId, f.TopLeft);"));
		}

		[Test]
		public void TheStaticRuleIgnoresOnlyMovingActors()
		{
			// Fable C2: one row per case. Owner never matters: enemy and allied units are ignored too.
			Assert.That(RefineryFlushSites.OccupantBlocksStatic(false, false), Is.True, "tree");
			Assert.That(RefineryFlushSites.OccupantBlocksStatic(false, true), Is.True, "wall or building");
			Assert.That(RefineryFlushSites.OccupantBlocksStatic(false, false), Is.True, "husk (no move trait)");
			Assert.That(RefineryFlushSites.OccupantBlocksStatic(false, true), Is.True, "deployed structure without a move trait");
			Assert.That(RefineryFlushSites.OccupantBlocksStatic(true, true), Is.True, "a building that can move still blocks");
			Assert.That(RefineryFlushSites.OccupantBlocksStatic(true, false), Is.False, "infantry, vehicle, harvester (any owner)");

			var eval = Source(Eval);
			var body = Section(eval, "public static bool StaticCellBuildable(", "public static bool StaticCanPlaceBuilding(");
			Assert.That(body, Does.Contain("RefineryFlushSites.OccupantBlocksStatic(a.Info.HasTraitInfo<IMoveInfo>(), a.Info.HasTraitInfo<BuildingInfo>())"));
			Assert.That(body, Does.Contain("if (ai != null && ai.HasTraitInfo<ReplacementInfo>())\n\t\t\t\t\treturn false;"), "no Replaceable mirror: the NOW chain decides");
		}

		[Test]
		public void TheStaticMirrorFollowsTheEngineIsCellBuildable()
		{
			// K1 single owner of the rule + Fable C3: the engine body is linked into the test source copy. A change of the engine function fails here, and the mirror
			// (BaseBuilderQueueEvalCA.StaticCellBuildable) must be re-checked. The clean form is an engine overload with an ignore predicate (G-G).
			var engine = Source("engine/BuildingUtils.cs");
			var section = Section(engine, "public static bool IsCellBuildable(", "public static bool CanPlaceBuilding(");
			var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(section)));
			Assert.That(hash, Is.EqualTo("5F726485DB31DC4D94CDBE658B39D9B97C860449B25A8DD26D5A694BE132CEEA"), "engine IsCellBuildable changed: re-check StaticCellBuildable");

			var mirror = Section(Source(Eval), "public static bool StaticCellBuildable(", "public static bool StaticCanPlaceBuilding(");
			foreach (var branch in new[]
			{
				"if (!world.Map.Contains(cell))\n\t\t\t\treturn false;",
				"if (world.Map.Ramp[cell] != 0)\n\t\t\t\treturn false;",
				"if (bi.SecondaryTerrainTypes.Count == 0)\n\t\t\t\treturn bi.TerrainTypes.Contains(world.Map.GetTerrainInfo(cell).Type);",
				"return bi.TerrainTypes.Contains(world.Map.GetTerrainInfo(cell).Type) ^ bi.SecondaryTerrainTypes.Contains(world.Map.GetTerrainInfo(topLeft).Type);",
			})
			{
				Assert.That(section, Does.Contain(branch), "engine");
				Assert.That(mirror, Does.Contain(branch), "mirror");
			}
		}

		[Test]
		public void TheParkDecision()
		{
			Assert.That(RefineryFlushSites.ParkDecision(RefineryFlushVerdict.Placeable, false, 30), Is.EqualTo(RefineryFlushPark.ParkPlaceable), "no link needed: the field is reached (G_REF_2_PARK_ORPHAN_RCA_01 F1)");
			Assert.That(RefineryFlushSites.ParkDecision(RefineryFlushVerdict.None, false, 2), Is.EqualTo(RefineryFlushPark.ParkTouching), "D2: a link cannot make a flush cell");
			Assert.That(RefineryFlushSites.ParkDecision(RefineryFlushVerdict.None, false, 1), Is.EqualTo(RefineryFlushPark.ParkTouching));
			Assert.That(RefineryFlushSites.ParkDecision(RefineryFlushVerdict.None, false, 5), Is.EqualTo(RefineryFlushPark.Continue), "a gap: the route and the link go on");
			Assert.That(RefineryFlushSites.ParkDecision(RefineryFlushVerdict.None, true, 1), Is.EqualTo(RefineryFlushPark.Continue), "C1");
			Assert.That(RefineryFlushSites.ParkDecision(RefineryFlushVerdict.Pending, false, 1), Is.EqualTo(RefineryFlushPark.Continue), "K2");

			var parks = Section(Source(Link01), "bool CrawlLinkInReachParks(List<CPos> buildingTiles)", "\n\t\t}\n");
			var reach = parks.IndexOf("if (!CrawlLink01.EdgeInReach(frontierSq, Info.ReachCells))", StringComparison.Ordinal);
			var owner = parks.IndexOf("if (RefineryFlushOn)\n\t\t\t{\n\t\t\t\tvar decision = FlushInReachDecision(target, frontierSq);\n\t\t\t\tif (decision == RefineryFlushPark.Continue)\n\t\t\t\t\treturn false;", StringComparison.Ordinal);
			var park = parks.IndexOf("crawlParkedUntil[target.Index] = world.WorldTick + Info.CrawlNoAdvanceParkTicks;", StringComparison.Ordinal);
			Assert.That(reach, Is.GreaterThanOrEqualTo(0));
			Assert.That(owner, Is.GreaterThan(reach), "only a target already in the claim reach asks the owner");
			Assert.That(park, Is.GreaterThan(owner), "switch off = the old park, unchanged");
		}

		[Test]
		public void APlaceableParkTakesTheSharedReachedStep()
		{
			// G_REF_2_PARK_ORPHAN_RCA_01 F1 (Fable PASS 88936e03): Placeable = the field is reached. Refinery-wait park, reached release under the commit guard and the follow,
			// via the ONE helper the hops <= 0 path also calls; never the no-advance park nor the in_reach_no_link refusal (those stay for ParkTouching and the switch-off path).
			var parks = Section(Source(Link01), "bool CrawlLinkInReachParks(List<CPos> buildingTiles)", "\n\t\t}\n");
			var owner = parks.IndexOf("var decision = FlushInReachDecision(target, frontierSq);", StringComparison.Ordinal);
			var placeable = parks.IndexOf("if (decision == RefineryFlushPark.ParkPlaceable)", StringComparison.Ordinal);
			var oldPark = parks.IndexOf("crawlParkedUntil[target.Index] = world.WorldTick + Info.CrawlNoAdvanceParkTicks;", StringComparison.Ordinal);
			Assert.That(placeable, Is.GreaterThan(owner));
			Assert.That(oldPark, Is.GreaterThan(placeable), "the old park follows the Placeable branch: ParkTouching and switch off reach it unchanged");

			var block = Section(parks, "if (decision == RefineryFlushPark.ParkPlaceable)", "\n\t\t\t\t}\n");
			Assert.That(block, Does.Contain("crawlTargetEdge = null;"));
			Assert.That(block, Does.Contain("RecordCrawlLinkStop(target.Index, tick, \"in_reach_placeable\");"), "the stop row with its detail starts the follow");
			Assert.That(block, Does.Contain("CrawlFieldReached(target.Index, tick);"));
			Assert.That(block, Does.Contain("return true;"));
			Assert.That(block, Does.Not.Contain("in_reach_no_link"));
			Assert.That(block, Does.Not.Contain("crawlParkedUntil"));

			// One owner of "field reached": the refinery-wait park is written in the helper only, and both paths call it.
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner.Split("crawlRefineryParkedUntil[").Length - 1, Is.EqualTo(1), "one write, in CrawlFieldReached");
			Assert.That(planner, Does.Contain("CrawlFieldReached(reached, tick);"));
			var step = Section(planner, "void CrawlFieldReached(int field, int tick)", "bool CrawlRefineryWaitParked(int field)");
			Assert.That(step, Does.Contain("crawlRefineryParkedUntil[field] = tick + Math.Max(1, Info.CrawlNoAdvanceParkTicks);"));
			Assert.That(step, Does.Contain("if (!CrawlGoalCommitOn || crawlCommitIndex == field)"), "Fable C1: a stop on the way leaves a farther commit standing");

			// Fable N2: no new saved field; the refinery-wait park is already in the saved crawl state.
			Assert.That(planner, Does.Contain("crawlItinerary, crawlRefineryParkedUntil, crawlRefineryWait.Snapshot, CrawlGridCenter));"));

			// The stop row keeps its schema for the F7 stop (no detail) and adds the detail only when given.
			var log = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.DecisionLog.cs");
			Assert.That(log, Does.Contain("void RecordCrawlLinkStop(int field, int tick, string detail = null)"));
			Assert.That(log, Does.Contain("if (detail != null)\n\t\t\t\tline = line.Str(\"detail\", detail);"));
		}

		[Test]
		public void ATouchingParkClearsWhenTheFieldBecomesPlaceable()
		{
			var flush = Source(Flush);
			Assert.That(flush, Does.Contain("if (decision == RefineryFlushPark.ParkTouching)\n\t\t\t\tflushTouchingParked.Add(target.Index);"));
			var n1 = Section(flush, "// N1:", "#if CAMEO_DEV_LOGGING");
			Assert.That(n1, Does.Contain("if (flushSites.Verdict(FlushFieldKey(f), out _) == RefineryFlushVerdict.Placeable)\n\t\t\t\t\t\t\tcrawlParkedUntil.Remove(f);"));
		}

		[Test]
		public void TheClaimFilterDropsANoneFieldButKeepsAHandoffYardField()
		{
			Assert.That(RefineryFlushSites.ClaimExcluded(RefineryFlushVerdict.None, false), Is.True);
			Assert.That(RefineryFlushSites.ClaimExcluded(RefineryFlushVerdict.None, true), Is.False, "EXP-REF-TXN keeps its farther tier");

			// One anchor in reach, a refinery elsewhere (so the first-refinery fallback does not apply).
			var anchors = new[] { new CPos(5, 5) };
			var fieldOf = new[] { 0 };
			var cells = new List<IReadOnlyCollection<CPos>> { new[] { new CPos(5, 5) } };
			var refineries = new[] { new CPos(60, 60) };
			var tiles = new[] { new CPos(3, 5) };
			var open = ExpansionPlannerBotModule.ClaimOrder(anchors, fieldOf, cells, refineries, tiles, 4, 6, null, null, null,
				out var unservedOpen, out _, out _, out var claimableOpen, out _);
			var filtered = ExpansionPlannerBotModule.ClaimOrder(anchors, fieldOf, cells, refineries, tiles, 4, 6, null, null, null,
				out var unservedFiltered, out _, out _, out var claimableFiltered, out var beyond, noFlushSite: a => true);

			Assert.That(open, Is.EqualTo(new[] { 0 }));
			Assert.That((unservedOpen, claimableOpen), Is.EqualTo((1, 1)));
			Assert.That(filtered, Is.Empty, "the refinery want no longer counts a field the placer cannot serve");
			Assert.That((unservedFiltered, claimableFiltered, beyond), Is.EqualTo((0, 0, 1)));

			var planner = Source(Planner);
			Assert.That(planner, Does.Contain("var inReach = (inDemand != null ? inDemand[a] : reachDist[a] <= reachCells) && (noFlush == null || !noFlush[a]);"));
			Assert.That(planner.Split("RouteRank, CoverageUnknown, DemandOverride, FlushNoSite());").Length - 1, Is.EqualTo(2), "the kept order and the live claim");
			Assert.That(planner, Does.Contain("RouteRank, CoverageUnknown, DemandOverride); // G-REF-2: no flush filter here, the outpost's future yard opens the field"), "the outpost demand claim ranks with its future yard tiles");
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.RefinerySearch.cs"), Does.Contain("RouteRank, CoverageUnknown, DemandOverride, FlushNoSite());"));
			Assert.That(Source(Flush), Does.Contain("yardRefineryHandoff.ReservedForOtherYard(ResourceFieldIdForAnchor(anchorIndex), uint.MaxValue)"));
		}

		[Test]
		public void ThePlacerPicksTheOldOrderInsideTheClaimAnnulus()
		{
			var anchor = new CPos(0, 0);
			var cells = new[]
			{
				new RefineryFlushCell(new CPos(1, 0), 1, false),
				new RefineryFlushCell(new CPos(3, 0), 0, false),
				new RefineryFlushCell(new CPos(0, 1), 0, true),
				new RefineryFlushCell(new CPos(2, 0), 0, false),
				new RefineryFlushCell(new CPos(9, 0), 0, false),
			};

			var order = RefineryFlushSites.PickOrder(cells, anchor, 5).Select(c => c.TopLeft).ToArray();
			Assert.That(order, Is.EqualTo(new[] { new CPos(2, 0), new CPos(3, 0), new CPos(1, 0), new CPos(0, 1) }),
				"full spacing gap 0 (nearest first), full spacing gap 1, then the fallback spacing; (9,0) is outside the claim radius");

			var law = Section(Source(Bbqm), "(CPos? Location, int Gap, int Variant) LawRefineryPlacement(", "// EXP-REF-TXN-01:");
			Assert.That(law, Does.Contain("int claimRadius, int claimFieldId = -1)"));
			Assert.That(law, Does.Contain("var flushVerdict = spacingLaw.RefineryFlushVerdictFor(claimFieldId, actorType, flushScratch, out var flushCapped);"));
			Assert.That(law, Does.Contain("var ordered = RefineryFlushSites.PickOrder(flushScratch, anchor, claimRadius);")
				.And.Contain("ordered.Take(ClaimLeft()).OrderBy(f => f.FallbackOnly)")
				.And.Contain(".ThenBy(f => ServiceRank(actorInfo, bi, f.TopLeft)).ThenBy(f => f.Gap)")
				.And.Contain("foreach (var f in offers)"));
			Assert.That(law, Does.Contain("BaseBuilderQueueEvalCA.RefinerySiteLegal(world, player, resourceLayer, actorInfo, bi, producer, true, dockOffsets, valuable, f.TopLeft)"), "the NOW test with the real producer");
			Assert.That(law.IndexOf("RefineryFlushVerdictFor(", StringComparison.Ordinal), Is.LessThan(law.IndexOf("foreach (var cell in world.Map.FindTilesInAnnulus(anchor, 0, claimRadius)", StringComparison.Ordinal)),
				"the old scan stays below for Pending, a capped None and no cell passing now");
			Assert.That(Source(Bbqm), Does.Contain("c.Anchor, c.ResourceCells, law.ExpansionTargetClaimRadius, c.FieldId);"));
		}

		[Test]
		public void TheCarryKeepsAndClears()
		{
			Assert.That(RefineryFlushSites.CarryHolds("pbox", 3, 3, false, false, true), Is.True);
			Assert.That(RefineryFlushSites.CarryHolds("pbox", 3, 4, false, false, true), Is.False, "target changed");
			Assert.That(RefineryFlushSites.CarryHolds("pbox", 3, 3, true, false, true), Is.False, "parked");
			Assert.That(RefineryFlushSites.CarryHolds("pbox", 3, 3, false, true, true), Is.False, "goal released");
			Assert.That(RefineryFlushSites.CarryHolds("pbox", 3, 3, false, false, false), Is.False, "not in flight");
			Assert.That(RefineryFlushSites.CarryHolds(null, 3, 3, false, false, true), Is.False);
		}

		[Test]
		public void TheCarryIsPlacementOnlyAndReadsTheQueuesOnlyWhileItCanHold()
		{
			var bbqm = Source(Bbqm);
			Assert.That(bbqm, Does.Contain("var lawLink = law != null && (currentBuilding.Item == law.WantedLinkBuilding || currentBuilding.Item == law.CarriedLinkBuilding);"));
			Assert.That(bbqm.Split("CarriedLinkBuilding").Length - 1, Is.EqualTo(1), "no purchase path in the queue manager reads the carry");
			foreach (var purchase in new[]
			{
				"mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs",
				"mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.CrawlProbe.cs",
				"mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs",
			})
				Assert.That(Source(purchase), Does.Not.Contain("CarriedLinkBuilding"), purchase);

			var carry = Section(Source(Flush), "void UpdateLinkCarry()", "string IBotExpansionTargetProvider.CarriedLinkBuilding");
			var guard = carry.IndexOf("if (lastAdmittedLinkTarget == target && !parked && !released)", StringComparison.Ordinal);
			var read = carry.IndexOf("QueuedItemNamesByProducer()", StringComparison.Ordinal);
			Assert.That(carry.IndexOf("if (lastAdmittedLink == null)\n\t\t\t\treturn;", StringComparison.Ordinal), Is.LessThan(guard));
			Assert.That(read, Is.GreaterThan(guard), "N3: the queue read only while a carry exists");
			Assert.That(carry.Split("QueuedItemNamesByProducer(").Length - 1, Is.EqualTo(1));

			var planner = Source(Planner);
			Assert.That(planner, Does.Contain("UpdateCrawlWant(crawlLink, defence, buildingTiles, buildingCells, guards, defences);\n\t\t\t\t// Bind only after the actual route, safety, refinery and commitment gates.\n\t\t\t\tcrawlPowerWait = CrawlPowerWait.Publish(crawlPowerWait, crawlGapCandidate, wantedLinkBuilding,\n\t\t\t\t\tTarget?.Index ?? -1, crawlTargetEdge, crawlFrontierAnchor);\n\t\t\t\tSlowCallMark(SlowMarkCrawlWant);\n\t\t\t\tUpdateLinkCarry();"), "the DEV perf marker sits between want refresh and carry without changing their order");
		}

		[Test]
		public void TheDomainMatchesTheBoxDistanceReference()
			{
				// G-REF-2 defect (2): Domain reads box distances from a grid of the near tiles; the reference scans every near tile per candidate, as before the change.
				var field = new List<CPos>();
				for (var x = 20; x < 32; x++)
					field.Add(new CPos(x, 20 + x % 3));
				var zone0 = RefineryFlushSites.Dilate(field);
				var zone1 = RefineryFlushSites.Dilate(zone0);
				zone1.ExceptWith(zone0);
				var near = new List<CPos>();
				for (var i = 0; i < 40; i++)
					near.Add(new CPos(15 + i * 7 % 30, 12 + i * 11 % 24));
				var footprint = new[] { new CVec(0, 0), new CVec(1, 0), new CVec(0, 1), new CVec(1, 1), new CVec(2, 1) };
				var min = new CVec(0, 0);
				var max = new CVec(2, 1);

				foreach (var adjacent in new[] { 0, 1, 2, 3 })
					foreach (var cap in new[] { 192, 5 })
					{
						var actual = RefineryFlushSites.Domain(zone0, zone1, footprint, min, max, near, adjacent, cap, out var capped);
						var expected = ReferenceDomain(zone0, zone1, footprint, min, max, near, adjacent, cap, out var referenceCapped);
						Assert.That(actual, Is.EqualTo(expected), $"adjacent {adjacent} cap {cap}");
						Assert.That(capped, Is.EqualTo(referenceCapped), $"adjacent {adjacent} cap {cap}");
					}
			}

			static List<CPos> ReferenceDomain(IReadOnlyCollection<CPos> zone0, IReadOnlyCollection<CPos> zone1, CVec[] footprint, CVec min, CVec max,
				List<CPos> near, int adjacent, int cap, out bool capped)
			{
				capped = false;
				var result = new List<CPos>();
				if (near.Count == 0 || footprint.Length == 0)
					return result;

				var seen = new HashSet<CPos>();
				var scored = new List<(CPos Cell, int Dist)>();
				void Consider(CPos z)
				{
					foreach (var off in footprint)
					{
						var tl = z - off;
						if (!seen.Add(tl))
							continue;

						var d = RefineryFlushSites.BoxDistance(tl + min, tl + max, near);
						if (d <= adjacent)
							scored.Add((tl, d));
					}
				}

				foreach (var z in zone0)
					Consider(z);
				foreach (var z in zone1)
					Consider(z);

				scored.Sort((a, b) => a.Dist != b.Dist ? a.Dist.CompareTo(b.Dist) : a.Cell.X != b.Cell.X ? a.Cell.X.CompareTo(b.Cell.X) : a.Cell.Y.CompareTo(b.Cell.Y));
				var n = Math.Min(cap, scored.Count);
				capped = scored.Count > cap;
				for (var i = 0; i < n; i++)
					result.Add(scored[i].Cell);

				return result;
			}

			[Test]
			public void ARebuildBudgetCapsThePreparesPerReplan()
			{
				Assert.That(RefineryFlushSites.PreparesPerReplan, Is.EqualTo(1));
				var flush = Source(Flush);
				Assert.That(flush, Does.Contain("flushPreparesLeft = RefineryFlushSites.PreparesPerReplan;"));
				var gate = flush.IndexOf("if (flushSites.WouldRebuild(key, cellsKey, frontierKey))", StringComparison.Ordinal);
				var prepare = flush.IndexOf("flushSites.Prepare(key, cells, cellsKey, flushNearScratch, frontierKey, flushAdjacent);", StringComparison.Ordinal);
				Assert.That(gate, Is.GreaterThanOrEqualTo(0));
				Assert.That(prepare, Is.GreaterThan(gate), "the rebuild is gated before Prepare");
				Assert.That(flush, Does.Not.Contain("flushSites.Prepare(key, cells, RefineryFlushSites.CellsKeyOf(cells)"));
				Assert.That(flush, Does.Contain("flushSites.Touch(key);"), "a deferred field keeps its entry past the 8-replan drop");
			}

			[Test]
			public void TheFlushPassRowSplitsPrepareFromStepDevOnly()
			{
				// G-REF-2 defect (2) DEV telemetry: the flush_pass row carries prepare_us and step_us; the timers and accumulators exist only under CAMEO_DEV_LOGGING.
				var flush = Source(Flush);
				Assert.That(flush, Does.Contain("G-REF-2 flush_pass {micros}us prepare_us {prepareUs} step_us {stepUs} tests {used}"));
				Assert.That(flush, Does.Contain("flushPrepareTicks += System.Diagnostics.Stopwatch.GetTimestamp() - prepStart;"));
				Assert.That(flush, Does.Contain("flushStepTicks += System.Diagnostics.Stopwatch.GetTimestamp() - stepStart;"));
				var accumulate = flush.IndexOf("flushPrepareTicks += ", StringComparison.Ordinal);
				var open = flush.LastIndexOf("#if CAMEO_DEV_LOGGING", accumulate, StringComparison.Ordinal);
				var close = flush.IndexOf("#endif", accumulate, StringComparison.Ordinal);
				Assert.That(open, Is.GreaterThanOrEqualTo(0));
				Assert.That(close, Is.GreaterThan(accumulate));
			}

			[Test]
			public void ThePassRunsBeforeTheClaimOrderIsRebuilt()
		{
			var update = Section(Source(Planner), "void UpdateAnchorClaim(", "var tick = world.WorldTick;");
			var pass = update.IndexOf("RefineryFlushReplan(buildingTiles);", StringComparison.Ordinal);
			Assert.That(pass, Is.GreaterThan(update.IndexOf("EnsureAnchorModel(", StringComparison.Ordinal)));
			Assert.That(pass, Is.LessThan(update.IndexOf("keptClaimOrder.Clear();", StringComparison.Ordinal)), "it reads the last kept order");
			Assert.That(Source(Flush), Does.Contain("var budget = RefineryFlushSites.ChecksPerReplan;"));
			Assert.That(RefineryFlushSites.ChecksPerReplan, Is.EqualTo(48));
			Assert.That(RefineryFlushSites.MaxCandidates, Is.EqualTo(192));
		}

		[Test]
		public void TypeChangesResetAndStaleFieldsAreDropped()
		{
			var s = TwoCellField(out var key, out _, out _);
			Assert.That(s.UseType("proc", OneCell), Is.False);
			Assert.That(s.EntryCount, Is.EqualTo(1));
			for (var i = 0; i < 9; i++)
				s.BeginReplan();
			Assert.That(s.EntryCount, Is.EqualTo(0), "a field nobody asked for in 8 replans is dropped");

			s = TwoCellField(out key, out _, out _);
			Assert.That(s.UseType("nodref", new[] { new CVec(0, 0), new CVec(1, 0) }), Is.True);
			Assert.That(s.EntryCount, Is.EqualTo(0));
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.Pending));
		}

		[Test]
		public void OffInCodeArmedInYamlAndNoSelfOnlyProviders()
		{
			Assert.That(new ExpansionPlannerBotModuleInfo().RefineryFlushOwner, Is.False, "off in code");
			Assert.That(Source(Planner), Does.Contain("public readonly bool RefineryFlushOwner = false;"));
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tRefineryFlushOwner: true\n"));
			Assert.That(Source(Flush), Does.Contain("bool RefineryFlushOn => Info.RefineryFlushOwner && LawActive;"));

			// Open point 1: producer = null in the static test is exact while no provider is self-only. These are the rule files the test source copy carries.
			foreach (var rules in new[] { "packaging/world.yaml", "packaging/player.yaml", "packaging/defaults.yaml", "packaging/redalert2.yaml", "packaging/starcraft.yaml",
				"packaging/ra2-shared-templates.yaml", "packaging/ra2-allies-templates.yaml", "packaging/ra2-yuri-templates.yaml", "packaging/zerg-templates.yaml" })
				Assert.That(Source(rules), Does.Not.Contain("OnlyAllowPlacementFromSelf"), rules);
		}
	}
}
