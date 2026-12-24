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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// M2-d commit 3b (M2D_MCV_SINGLE_ISSUER_COMMIT_PLAN_01 section 3b; DESIGN_02 section 1): the never-wander ladder behind the registry switch
	/// McvSingleIssuer (off in code). Pure tests of McvLadderCA (rung order, spiral cursor, budget math, end of ladder, fail clock) and source pins for the
	/// wiring in ExpansionPlannerBotModule.McvLadder.cs. Fable conditions M3 (no Retreat), M4 (Abandoned counts), W1 (drivable legs).
	/// </summary>
	[TestFixture]
	public sealed class McvLadderTest02
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Bots(string file) => Source("mods/Cameo/Traits/BotModules/" + file);

		static string Ladder() => Bots("ExpansionPlannerBotModule.McvLadder.cs");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		static string Section(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text.Substring(a, b - a);
		}

		static CPos C(int x, int y) => new(x, y);

		static bool OnMap(CPos c) => true;

		static bool Never(CPos c) => false;

		// Runs a search to its end the way the planner's tick does: one Step a tick at the budget. Returns the ticks used.
		static int RunToEnd(McvSpiralCursor cursor, int budget, Func<CPos, bool> onMap, Func<CPos, bool> legal)
		{
			var ticks = 0;
			while (!cursor.Done)
			{
				var used = cursor.Step(budget, onMap, legal);
				Assert.That(used, Is.InRange(1, budget), "a step never exceeds the budget and always progresses");
				ticks++;
			}

			return ticks;
		}

		// ---- Rung order (pure) ------------------------------------------------------------------------------------------------------------------------

		[Test]
		public void RungOrderOnSyntheticInputs()
		{
			foreach (var spiral in Enum.GetValues<McvSpiralStatus>())
			{
				Assert.That(McvLadderCA.Choose(true, true, spiral), Is.EqualTo(McvLadderRung.FieldSite), "rung 2 first");
				Assert.That(McvLadderCA.Choose(true, false, spiral), Is.EqualTo(McvLadderRung.FieldSite));
				Assert.That(McvLadderCA.Choose(false, true, spiral), Is.EqualTo(McvLadderRung.OwnCell), "rung 3 before the spiral");
			}

			Assert.That(McvLadderCA.Choose(false, false, McvSpiralStatus.Found), Is.EqualTo(McvLadderRung.SpiralCell), "rung 4");
			Assert.That(McvLadderCA.Choose(false, false, McvSpiralStatus.Running), Is.EqualTo(McvLadderRung.CellBudget), "a search that has not ended: Deferred, cell_budget");
			Assert.That(McvLadderCA.Choose(false, false, McvSpiralStatus.Idle), Is.EqualTo(McvLadderRung.CellBudget));
			Assert.That(McvLadderCA.Choose(false, false, McvSpiralStatus.Exhausted), Is.EqualTo(McvLadderRung.NoCellAnywhere), "K3: the end of the ladder");
			Assert.That(McvLadderCA.CauseCellBudget, Is.EqualTo("cell_budget"));

			// The per-MCV track: the ask wants a search but never runs one; the tick begins and steps it.
			var t = new McvLadderTrack();
			Assert.That(t.Status, Is.EqualTo(McvSpiralStatus.Idle));
			Assert.That(t.Ask(false, true), Is.EqualTo(McvLadderRung.OwnCell));
			Assert.That(t.StartWanted, Is.True, "a failed site wants the search even when rung 3 answers (a backup)");
			Assert.That(t.Spiral, Is.Null, "the ask began nothing");
			Assert.That(t.Ask(false, false), Is.EqualTo(McvLadderRung.CellBudget));

			t.Begin(C(10, 10), McvLadderCA.SpiralCells(2));
			Assert.That(t.StartWanted, Is.False);
			t.Spiral.Step(400, OnMap, c => c == C(11, 11));
			t.AfterStep(0);
			Assert.That(t.FoundCell, Is.EqualTo(C(11, 11)));
			Assert.That(t.Ask(false, false), Is.EqualTo(McvLadderRung.SpiralCell));
			Assert.That(t.Ask(false, true), Is.EqualTo(McvLadderRung.OwnCell), "the own cell still beats the spiral cell");

			// The found cell turned illegal at the ask: the next tick searches again; meanwhile the answer is the compute bound.
			t.FoundStale();
			Assert.That(t.FoundCell, Is.Null);
			Assert.That(t.StartWanted, Is.True);
			Assert.That(t.Ask(false, false), Is.EqualTo(McvLadderRung.CellBudget));

			// A field (rung 2) voids the search.
			Assert.That(t.Ask(true, false), Is.EqualTo(McvLadderRung.FieldSite));
			Assert.That(t.Status, Is.EqualTo(McvSpiralStatus.Idle));
			Assert.That(t.StartWanted, Is.False);
		}

		// ---- Rung 3: the own cell must lie outside every visible threat zone ---------------------------------------------------------------------------

		[Test]
		public void RungThreeRefusesACellInsideAVisibleZone()
		{
			// A visible armed enemy at (20, 10) with a 6-cell weapon range: the zone the ladder builds for it.
			var zones = new List<McvThreatZone> { new(C(20, 10), 6, -1) };
			Assert.That(McvSafePolicyCA.InZone(C(16, 10), zones, 100), Is.True, "inside the weapon range");
			Assert.That(McvSafePolicyCA.InZone(C(13, 10), zones, 100), Is.False, "outside it");

			// Inside the zone the own cell does not count, so the ladder goes on to the spiral (or the compute bound), never deploys there.
			var ownCellOk = !McvSafePolicyCA.InZone(C(16, 10), zones, 100);
			Assert.That(McvLadderCA.Choose(false, ownCellOk, McvSpiralStatus.Running), Is.EqualTo(McvLadderRung.CellBudget));
			Assert.That(McvLadderCA.Choose(false, ownCellOk, McvSpiralStatus.Found), Is.EqualTo(McvLadderRung.SpiralCell));

			// The wiring: every cell test starts with the zone test; the zones are the McvSafe zones plus every visible armed enemy at its weapon range (fog-honest).
			var ladder = Ladder();
			var cellOk = Section(ladder, "bool McvLadderCellOk(Actor mcv, CPos cell,", "bool McvLadderSpiralCellOk(CPos cell)");
			Assert.That(cellOk, Does.Contain("if (!world.Map.Contains(cell) || McvSafePolicyCA.InZone(cell, zones, now))\n\t\t\t\treturn false;"));
			Assert.That(cellOk, Does.Contain("if (!world.CanPlaceBuilding(topLeft, profile.Info, profile.Building, mcv))\n\t\t\t\treturn false;"), "the engine's CanDeployAt, part 1");
			Assert.That(cellOk, Does.Contain("if (veto.VetoesPlacement(player, topLeft, profile.Info))\n\t\t\t\t\treturn false;"), "the engine's CanDeployAt, part 2");
			Assert.That(cellOk, Does.Contain("var topLeft = cell + profile.Offset;"), "the yard's top-left is the cell plus the Transforms offset");

			var zonesSrc = Section(ladder, "IReadOnlyList<McvThreatZone> McvLadderZones(int now)", "McvLadderTrack McvLadderTrackOf(uint id)");
			Assert.That(zonesSrc, Does.Contain("mcvLadderZones.AddRange(McvZones(policy, now));"));
			Assert.That(zonesSrc, Does.Contain("|| player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy || !a.CanBeViewedByPlayer(player))"), "fog-honest");
			Assert.That(zonesSrc, Does.Contain("mcvLadderZones.Add(new McvThreatZone(world.Map.CellContaining(a.CenterPosition), range, -1));"));

			var ask = Section(ladder, "BotMcvPlan McvLadderAnswer(Actor mcv)", "bool McvLadderField(Actor mcv,");
			Assert.That(ask, Does.Contain("var own = McvLadderCellOk(mcv, mcv.Location, profile, zones, now, false);"));
			Assert.That(ask, Does.Contain("case McvLadderRung.OwnCell:\n\t\t\t\t\treturn BotMcvPlan.DeployHere(mcv.Location);"));
		}

		// ---- Rung 4: the spiral and its budget (pure) --------------------------------------------------------------------------------------------------

		[Test]
		public void TheSpiralCoversNCellsInCeilNOverBudgetSteps()
		{
			foreach (var total in new long[] { 1, 9, 25, 399, 400, 401, 1000, 16641 })
				foreach (var budget in new[] { 1, 7, 400 })
				{
					var cursor = new McvSpiralCursor(C(50, 50), total);
					var ticks = RunToEnd(cursor, budget, OnMap, Never);
					Assert.That(ticks, Is.EqualTo(McvLadderCA.Steps(total, budget)), $"total {total}, budget {budget}");
					Assert.That(ticks, Is.EqualTo((total + budget - 1) / budget), "ceil(N / budget)");
					Assert.That(cursor.Next, Is.EqualTo(total));
					Assert.That(cursor.Scanned, Is.EqualTo(total));
					Assert.That(cursor.Found, Is.Null);
				}

			Assert.That(McvLadderCA.Steps(0, 400), Is.Zero);
			Assert.That(McvLadderCA.StepBudget(0), Is.EqualTo(1), "a zero yaml value cannot stall the search");
			Assert.That(McvLadderCA.StepBudget(-5), Is.EqualTo(1));
			Assert.That(McvLadderCA.DefaultCellBudget, Is.EqualTo(400));
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs"), Does.Contain("public readonly int McvLadderCellBudget = 400;"), "the Info default is the CA default");
		}

		[Test]
		public void TheSpiralWalksOutwardRingByRingAndResumes()
		{
			var origin = C(10, 20);
			Assert.That(McvLadderCA.SpiralCell(origin, 0), Is.EqualTo(origin));
			for (var r = 0; r <= 6; r++)
			{
				var n = McvLadderCA.SpiralCells(r);
				var cells = new HashSet<CPos>();
				var last = 0;
				for (long i = 0; i < n; i++)
				{
					var c = McvLadderCA.SpiralCell(origin, i);
					var ring = Math.Max(Math.Abs(c.X - origin.X), Math.Abs(c.Y - origin.Y));
					Assert.That(ring, Is.GreaterThanOrEqualTo(last), "outward: never back to an inner ring");
					Assert.That(ring, Is.LessThanOrEqualTo(r));
					last = ring;
					Assert.That(cells.Add(c), Is.True, $"index {i} visits a new cell");
				}

				Assert.That(cells.Count, Is.EqualTo((2 * r + 1) * (2 * r + 1)), "the whole square of radius r, each cell once");
			}

			// Resumable: one cell a tick visits exactly the cells of the closed form, in order.
			var cursor = new McvSpiralCursor(origin, 49);
			var seen = new List<CPos>();
			while (!cursor.Done)
				cursor.Step(1, c => { seen.Add(c); return true; }, Never);

			Assert.That(seen, Is.EqualTo(Enumerable.Range(0, 49).Select(i => McvLadderCA.SpiralCell(origin, i)).ToList()));

			// The first legal cell ends the search; off-map cells are visited (they spend budget) but not tested or counted as scanned.
			var found = new McvSpiralCursor(origin, 49);
			RunToEnd(found, 400, c => c.X >= origin.X, c => c == C(12, 21));
			Assert.That(found.Found, Is.EqualTo(C(12, 21)));
			Assert.That(found.Scanned, Is.LessThan(found.Next));

			Assert.That(McvLadderCA.CoverRadius(C(2, 3), C(0, 0), C(9, 5)), Is.EqualTo(7), "the farthest box edge");
			Assert.That(McvLadderCA.SpiralCells(McvLadderCA.CoverRadius(C(0, 0), C(0, 0), C(127, 127))), Is.EqualTo(255L * 255), "a 128-cell map from its corner");
			foreach (var n in new long[] { 0, 1, 2, 3, 4, 15, 16, 17, 99, 100, 1L << 40 })
				Assert.That(McvLadderCA.ISqrt(n), Is.EqualTo((long)Math.Floor(Math.Sqrt(n))), $"isqrt {n}");
		}

		[Test]
		public void AFullMapWithNoCellGivesNoLegalSiteOnce()
		{
			var t = new McvLadderTrack();
			Assert.That(t.Ask(false, false), Is.EqualTo(McvLadderRung.CellBudget));
			t.Begin(C(3, 3), McvLadderCA.SpiralCells(McvLadderCA.CoverRadius(C(3, 3), C(0, 0), C(7, 7))));
			var ticks = 0;
			while (t.Scanning)
			{
				Assert.That(t.Ask(false, false), Is.EqualTo(McvLadderRung.CellBudget), "an ask before the search ends: the compute bound");
				t.Spiral.Step(10, c => c.X >= 0 && c.Y >= 0 && c.X <= 7 && c.Y <= 7, Never);
				t.AfterStep(ticks);
				ticks++;
			}

			Assert.That(ticks, Is.EqualTo(McvLadderCA.Steps(t.Spiral.Total, 10)));
			Assert.That(t.Spiral.Scanned, Is.EqualTo(64), "every map cell tested once");
			Assert.That(t.Exhausted, Is.True);
			Assert.That(t.Ask(false, false), Is.EqualTo(McvLadderRung.NoCellAnywhere), "NoLegalSite");
			Assert.That(t.TakeNoCellRow(), Is.True, "the row mcv_no_cell_anywhere");
			Assert.That(t.TakeNoCellRow(), Is.False, "written once");

			// The terminal answer stands through a re-scan (wanted by that ask), and a second empty map writes no second row.
			Assert.That(t.StartWanted, Is.True);
			t.Begin(C(3, 3), 64);
			Assert.That(t.Ask(false, false), Is.EqualTo(McvLadderRung.NoCellAnywhere), "still NoLegalSite while the re-scan runs");
			RunToEnd(t.Spiral, 400, OnMap, Never);
			t.AfterStep(1000);
			Assert.That(t.Ask(false, false), Is.EqualTo(McvLadderRung.NoCellAnywhere));
			Assert.That(t.TakeNoCellRow(), Is.False, "once per MCV");

			// Rung 3 still applies at the end of the ladder; a re-scan that finds a cell ends the terminal state.
			Assert.That(t.Ask(false, true), Is.EqualTo(McvLadderRung.OwnCell));
			t.Begin(C(3, 3), 64);
			RunToEnd(t.Spiral, 400, OnMap, c => c == C(4, 4));
			t.AfterStep(2000);
			Assert.That(t.Exhausted, Is.False);
			Assert.That(t.Ask(false, false), Is.EqualTo(McvLadderRung.SpiralCell));

			// The wiring: the terminal answer is NoLegalSite and the row sits in the planner's tick, DEV only.
			var ladder = Ladder();
			Assert.That(ladder, Does.Contain("case McvLadderRung.NoCellAnywhere:\n\t\t\t\t\treturn BotMcvPlan.NoLegalSite();"));
			Assert.That(ladder, Does.Contain("default:\n\t\t\t\t\treturn BotMcvPlan.Deferred();"), "the compute bound is the only Deferred");
			var tick = Section(ladder, "void McvLadderTick()", "#endif");
			Assert.That(tick, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t\tif (track.TakeNoCellRow())\n\t\t\t\t\tif (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))\n\t\t\t\t\t\tLog.Write(\"debug\", $\"AI ({player.ClientIndex}): mcv_no_cell_anywhere mcv={id}"));
		}

		// ---- K1 in rung 2 -----------------------------------------------------------------------------------------------------------------------------

		[Test]
		public void NineUnthinnableWaypointsTakeNextRung()
		{
			// Nine waypoints, each needed (only neighbours see each other): the thinned route has 9 > MaxPlanVia points, so the field is not reachable on
			// this ask and the ladder takes the next rung; there is never a truncated Via.
			var wps = Enumerable.Range(1, 9).Select(i => C(i, i % 2)).ToList();
			static bool Neighbours(CPos a, CPos b) => Math.Abs(a.X - b.X) <= 1;
			Assert.That(McvViaThin.TryPlanVia(wps, C(0, 1), C(10, 1), Neighbours, out var via), Is.False);
			Assert.That(via.IsDefaultOrEmpty, Is.True, "no partial Via");
			var fieldOk = false;
			Assert.That(McvLadderCA.Choose(fieldOk, true, McvSpiralStatus.Idle), Is.EqualTo(McvLadderRung.OwnCell), "the next rung: the own cell");
			Assert.That(McvLadderCA.Choose(fieldOk, false, McvSpiralStatus.Found), Is.EqualTo(McvLadderRung.SpiralCell), "or the spiral cell");

			// The wiring: rung 2 thins through McvPlanVia (the same K1 + W1 leg test as rung 1); a false result drops that field, and with none left the
			// ask goes on to rung 3.
			var field = Section(Ladder(), "bool McvLadderField(Actor mcv,", "bool McvLadderRoute(");
			// M2-d 3c: the routing sits in the per-tier local function HandOutTier (F1), one level deeper.
			Assert.That(field, Does.Contain("ok[i] = McvLadderRoute(safe, mcv, center, out routes[i], out cells[i])\n\t\t\t\t\t\t&& (safe == null || McvPlanVia(safe, mcv, center, routes[i], out vias[i]))\n"
				+ "\t\t\t\t\t\t&& ScalingDeployCellExists(mcv, center);"));
			Assert.That(field, Does.Not.Contain("Take(").And.Not.Contain("RemoveRange(").And.Not.Contain("Slice("), "never cut short");
			var tries = field.IndexOf("var tries = McvLadderCA.FieldRouteTries;", StringComparison.Ordinal);
			Assert.That(tries, Is.GreaterThan(0), "at most FieldRouteTries routes per ask");
			Assert.That(McvLadderCA.FieldRouteTries, Is.EqualTo(3), "the same count as the planned-site loop's attempts");
		}

		// ---- Compute bound: the ask does no spiral work ------------------------------------------------------------------------------------------------

		[Test]
		public void TheAskDoesNoSpiralWork()
		{
			var ladder = Ladder();
			var ask = Section(ladder, "BotMcvPlan McvLadderAnswer(Actor mcv)", "bool McvLadderField(Actor mcv,");
			var field = Section(ladder, "bool McvLadderField(Actor mcv,", "bool McvLadderRoute(");
			foreach (var part in new[] { ask, field })
			{
				Assert.That(part, Does.Not.Contain(".Step(").And.Not.Contain(".Begin(").And.Not.Contain("SpiralCell(").And.Not.Contain("McvLadderSpiralCellOk"),
					"the ask never searches: it judges single cells only");
			}

			// The only step is in the planner's tick, bounded by the shared budget.
			Assert.That(Count(ladder, ".Step("), Is.EqualTo(1));
			Assert.That(Count(ladder, ".Begin("), Is.EqualTo(1));
			var tick = Section(ladder, "void McvLadderTick()", "#if CAMEO_DEV_LOGGING");
			Assert.That(tick, Does.Contain("var budget = McvLadderCA.StepBudget(Info.McvLadderCellBudget);"));
			Assert.That(tick, Does.Contain("if (budget > 0 && track.Scanning)"));
			Assert.That(tick, Does.Contain("budget -= track.Spiral.Step(budget, mcvLadderOnMap, mcvLadderCellTest);"));
			Assert.That(tick, Does.Contain("mcvLadderScratch.Sort();"), "MCV id order: deterministic");

			// The danger trigger starts the search in the tick (the en-route guard's revoke flag), before the manager asks again.
			Assert.That(tick, Does.Contain("if (mcvIssuer.Flagged(id) && mcvGrace?.ContainsKey(id) != true)\n\t\t\t\t\t\tMcvLadderTrackOf(id).Want();"));

			// The tick runs in BotTickVisit right after the armed planner's sweep.
			Assert.That(Section(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs"), "void BotTickVisit(IBot bot)", "void Replan(IBot bot)"),
				Does.Contain("McvIssuerSweep();\n\n\t\t\t// M2-d 3b: the never-wander ladder's rung-4 spiral (at most McvLadderCellBudget cells a tick, never inside the ask) and its DEV rows (nothing while the switch is off).\n\t\t\tMcvLadderTick();"));
		}

		// ---- W1: a leg must be drivable (pure) ---------------------------------------------------------------------------------------------------------

		[Test]
		public void W1_ALegOverAnImpassableCellKeepsTheWaypoint()
		{
			// Water at (5, 0): the straight leg (0, 0) -> (10, 0) is clear of zones and threats but not drivable.
			static bool Dry(CPos c) => c != new CPos(5, 0);
			Assert.That(McvSafePolicyCA.SegmentClear(C(0, 0), C(10, 0), null, 0, null, 5), Is.True, "no terrain test: clear");
			Assert.That(McvSafePolicyCA.SegmentClear(C(0, 0), C(10, 0), null, 0, null, 5, Dry), Is.False, "over the water: not clear");
			Assert.That(McvSafePolicyCA.SegmentClear(C(0, 1), C(10, 1), null, 0, null, 5, Dry), Is.True, "beside it: clear");

			// The route bends around the water through (5, 1): that waypoint must stay, the others go.
			var wps = new List<CPos> { C(2, 0), C(4, 1), C(5, 1), C(6, 1), C(8, 0) };
			bool Leg(CPos a, CPos b) => McvSafePolicyCA.SegmentClear(a, b, null, 0, null, 5, Dry);
			var thin = McvViaThin.Thin(wps, C(0, 0), C(10, 0), Leg);
			Assert.That(thin, Is.Not.Empty, "a waypoint survives the thinning");
			var anchor = C(0, 0);
			foreach (var w in thin.Append(C(10, 0)))
			{
				Assert.That(Leg(anchor, w), Is.True, $"every kept leg {anchor} -> {w} is drivable");
				anchor = w;
			}

			Assert.That(McvViaThin.Thin(wps, C(0, 0), C(10, 0), (a, b) => McvSafePolicyCA.SegmentClear(a, b, null, 0, null, 5)), Is.Empty,
				"without the terrain test the leg straight over the water would be taken");

			// The wiring: the leg test asks the MCV's locomotor for every leg cell (terrain only, actors ignored).
			var issuer = Bots("ExpansionPlannerBotModule.McvIssuer.cs");
			Assert.That(issuer, Does.Contain("var passable = McvLegPassable(mcv);"));
			Assert.That(issuer, Does.Contain("return cell => locomotor.MovementCostForCell(cell) != OpenRA.Mods.Common.Pathfinder.PathGraph.MovementCostForUnreachableCell;"));
		}

		// ---- 3c F1: rung 2 keeps the enemy-half tier (pure + pin) --------------------------------------------------------------------------------------

		static McvLadderCandidate Cand(long distance, bool enemyHalf = false, bool ally = false) => new(distance, enemyHalf, ally);

		[Test]
		public void F1_RungTwoOffersTheEnemyHalfOnlyWhenTheOwnSideHandsOutNothing()
		{
			// 0: own side, far. 1: enemy half, near. 2: enemy half, nearer still.
			var candidates = new List<McvLadderCandidate> { Cand(400), Cand(25, true), Cand(9, true) };
			var tried = new List<int[]>();
			int AcceptAll(int[] picks, int n)
			{
				tried.Add(picks.AsSpan(0, n).ToArray());
				return picks[0];
			}

			Assert.That(McvLadderCA.SelectByTier(candidates, true, 3, AcceptAll), Is.EqualTo(0), "the farther own-side field beats the nearer enemy-half fields");
			Assert.That(tried, Has.Count.EqualTo(1), "the enemy-half tier is not even routed");
			Assert.That(tried[0], Is.EqualTo(new[] { 0 }));

			// The own-side tier hands out nothing (no route, park, claim refused): the enemy half is offered, nearest first.
			tried.Clear();
			int RefuseOwnSide(int[] picks, int n)
			{
				tried.Add(picks.AsSpan(0, n).ToArray());
				return candidates[picks[0]].EnemyHalf ? picks[0] : -1;
			}

			Assert.That(McvLadderCA.SelectByTier(candidates, true, 3, RefuseOwnSide), Is.EqualTo(2));
			Assert.That(tried, Has.Count.EqualTo(2));
			Assert.That(tried[0], Is.EqualTo(new[] { 0 }), "tier 0 first");
			Assert.That(tried[1], Is.EqualTo(new[] { 2, 1 }), "then tier 1, nearest first");

			// No own-side candidate at all: the enemy half is used.
			Assert.That(McvLadderCA.SelectByTier(new List<McvLadderCandidate> { Cand(25, true) }, true, 3, AcceptAll), Is.EqualTo(0));

			// Nothing handed out in either tier: no field (the ask goes on to rung 3).
			Assert.That(McvLadderCA.SelectByTier(candidates, true, 3, (p, n) => -1), Is.EqualTo(-1));

			// MCV-SAFE off: no half test today, one tier, nearest first, as before 3c.
			tried.Clear();
			Assert.That(McvLadderCA.SelectByTier(candidates, false, 3, AcceptAll), Is.EqualTo(2));
			Assert.That(tried, Has.Count.EqualTo(1));
			Assert.That(tried[0], Is.EqualTo(new[] { 2, 1, 0 }));
			Assert.That(McvLadderCA.TierCount(false), Is.EqualTo(1));
			Assert.That(McvLadderCA.TierCount(true), Is.EqualTo(McvLadderCA.FieldTiers));
			Assert.That(McvLadderCA.FieldTier(false, true), Is.Zero);
			Assert.That(McvLadderCA.FieldTier(true, true), Is.EqualTo(1));

			// At most FieldRouteTries picks per tier, the nearest; a tie keeps the earlier candidate.
			var many = new List<McvLadderCandidate> { Cand(50), Cand(10), Cand(40), Cand(10), Cand(30) };
			var top = new int[3];
			Assert.That(McvLadderCA.TierPicks(many, true, 0, top), Is.EqualTo(3));
			Assert.That(top, Is.EqualTo(new[] { 1, 3, 4 }));

			// The wiring: rung 2 builds the candidates with rung 1's half test and runs the tiers through SelectByTier.
			var field = Section(Ladder(), "bool McvLadderField(Actor mcv,", "bool McvLadderRoute(");
			Assert.That(field, Does.Contain("var enemyHalf = safe != null && McvSafeCellInEnemyHalf(safe, f.Center, -1);"));
			Assert.That(field, Does.Contain("candidates.Add(new McvLadderCandidate((f.Center - mcv.Location).LengthSquared, enemyHalf, allyExcluded));"));
			Assert.That(field, Does.Contain("var handed = McvLadderCA.SelectByTier(candidates, safe != null, tries, HandOutTier);"));
			Assert.That(field.IndexOf("McvLadderCA.SelectByTier(", StringComparison.Ordinal), Is.GreaterThan(field.IndexOf("int HandOutTier(int[] picks, int n)", StringComparison.Ordinal)));
			Assert.That(Count(field, "McvLadderHandOut("), Is.EqualTo(1), "every hand-out goes through the tiers");
			Assert.That(Bots("ExpansionPlannerBotModule.McvSafe.cs"), Does.Contain("bool McvSafeSiteInEnemyHalf(McvSafeContext ctx, FieldScore f) => McvSafeCellInEnemyHalf(ctx, f.Center, f.Index);"),
				"rung 2's test is rung 1's predicate on the bare cell");
		}

		// ---- 3c N1: an ally-excluded field is ordered behind the others of its tier (pure + pin) ---------------------------------------------------------

		[Test]
		public void N1_AnAllyExcludedFieldComesLastInItsTier()
		{
			Assert.That(McvLadderCA.FieldBefore(false, 100, true, 1), Is.True, "no ally exclusion first, whatever the distance");
			Assert.That(McvLadderCA.FieldBefore(true, 1, false, 100), Is.False);
			Assert.That(McvLadderCA.FieldBefore(true, 1, true, 2), Is.True, "then the distance");
			Assert.That(McvLadderCA.FieldBefore(false, 5, false, 5), Is.False, "a tie keeps the earlier field");

			// The straight-line picks: the ally-excluded nearest field is not dropped but goes behind.
			var candidates = new List<McvLadderCandidate> { Cand(4, ally: true), Cand(100), Cand(49) };
			var picks = new int[3];
			Assert.That(McvLadderCA.TierPicks(candidates, true, 0, picks), Is.EqualTo(3));
			Assert.That(picks, Is.EqualTo(new[] { 2, 1, 0 }));

			// Only ally-excluded fields in the tier: they are still offered (not a ban).
			Assert.That(McvLadderCA.SelectByTier(new List<McvLadderCandidate> { Cand(4, ally: true) }, true, 3, (p, n) => p[0]), Is.EqualTo(0));

			// The hand-out order after routing: no ally exclusion first, then the shortest path; a refused pick gives way to the next.
			var ok = new[] { true, true, true };
			var ally = new[] { true, false, false };
			var cells = new[] { 5, 40, 30 };
			Assert.That(McvLadderCA.NextHandOut(ok, ally, cells, 3), Is.EqualTo(2));
			ok[2] = false;
			Assert.That(McvLadderCA.NextHandOut(ok, ally, cells, 3), Is.EqualTo(1));
			ok[1] = false;
			Assert.That(McvLadderCA.NextHandOut(ok, ally, cells, 3), Is.EqualTo(0), "the ally-excluded field last, not dropped");
			ok[0] = false;
			Assert.That(McvLadderCA.NextHandOut(ok, ally, cells, 3), Is.EqualTo(-1));

			// The wiring: rung 2 reads the ally exclusion the field gate reads (ExpandFixPolicy.AllyExcluded) and hands out through NextHandOut.
			var field = Section(Ladder(), "bool McvLadderField(Actor mcv,", "bool McvLadderRoute(");
			Assert.That(field, Does.Contain("var allyExcluded = expand is { AllyExclusion: true }\n\t\t\t\t\t&& ExpandFixPolicy.AllyExcluded(f.Center, expand.AllyYards, expand.AllyRefineries, expand.ReservationRadius, Info.ClaimRadiusCells);"));
			Assert.That(field, Does.Contain("var best = McvLadderCA.NextHandOut(ok, ally, cells, n);"));
		}

		// ---- 3c N3: no endless re-scan after NoCellAnywhere (pure + pin) --------------------------------------------------------------------------------

		[Test]
		public void N3_AReScanWaitsOneFullScanTime()
		{
			Assert.That(McvLadderCA.RescanDue(-1, 64, 10, 0), Is.True, "no search ended: due");
			Assert.That(McvLadderCA.RescanDue(100, 64, 10, 106), Is.False, "ceil(64 / 10) = 7 ticks");
			Assert.That(McvLadderCA.RescanDue(100, 64, 10, 107), Is.True);
			Assert.That(McvLadderCA.RescanDue(100, 16641, 400, 100 + 42), Is.True, "ceil(16641 / 400) = 42");
			Assert.That(McvLadderCA.RescanDue(100, 16641, 400, 100 + 41), Is.False);

			var t = new McvLadderTrack();
			Assert.That(t.MayBegin(0, 10), Is.True, "nothing exhausted: a search begins at once");
			t.Ask(false, false);
			t.Begin(C(3, 3), 64);
			RunToEnd(t.Spiral, 10, OnMap, Never);
			t.AfterStep(500);
			Assert.That(t.Exhausted, Is.True);
			Assert.That(t.ScanEndedAt, Is.EqualTo(500));

			// The next ask wants a re-scan; the tick may begin it only one full scan time (7 ticks at budget 10) after the end.
			Assert.That(t.Ask(false, false), Is.EqualTo(McvLadderRung.NoCellAnywhere));
			Assert.That(t.StartWanted, Is.True);
			Assert.That(t.MayBegin(506, 10), Is.False);
			Assert.That(t.Ask(false, false), Is.EqualTo(McvLadderRung.NoCellAnywhere), "the answer stays NoLegalSite while the re-scan waits");
			Assert.That(t.Ask(false, true), Is.EqualTo(McvLadderRung.OwnCell), "rung 3 is still judged on every ask");
			Assert.That(t.MayBegin(507, 10), Is.True);
			t.Begin(C(3, 3), 64);
			Assert.That(t.ScanEndedAt, Is.EqualTo(-1), "a new search has not ended");

			// A search that found a cell, or a reset, never waits.
			var f = new McvLadderTrack();
			f.Begin(C(3, 3), 64);
			RunToEnd(f.Spiral, 10, OnMap, c => c == C(4, 4));
			f.AfterStep(10);
			f.FoundStale();
			Assert.That(f.MayBegin(11, 10), Is.True);

			// The wiring: the planner's tick begins a wanted search only when MayBegin allows it, and the step records its end tick.
			var tick = Section(Ladder(), "void McvLadderTick()", "#if CAMEO_DEV_LOGGING");
			Assert.That(tick, Does.Contain("if (track.StartWanted && track.MayBegin(now, Info.McvLadderCellBudget))"));
			Assert.That(tick, Does.Contain("track.AfterStep(now);"));
		}

		// ---- 3c N5: rung 2's hand-out keeps rung 1's order (pin) ---------------------------------------------------------------------------------------

		[Test]
		public void N5_RungTwoAdvancesTheStreakBeforeTheClaimLikeRungOne()
		{
			var handOut = Section(Ladder(), "bool McvLadderHandOut(Actor mcv,", "bool McvLadderCellOk(Actor mcv,");
			var planner = Bots("ExpansionPlannerBotModule.cs");
			var rungOne = Section(planner, "RecordMcvSiteCandidate(mcv, s, tick);", "LastMcvSite = s.Center;");
			foreach (var (name, part) in new[] { ("rung 1", rungOne), ("rung 2", handOut) })
			{
				var streak = part.IndexOf("(mcvHandout, var park) = TrackMcvHandout(mcvHandout, s.Index, Info.McvMaxSiteHandouts);", StringComparison.Ordinal);
				var claim = part.IndexOf("if (!TryPublishLeaseClaim(mcv, s.Center))", StringComparison.Ordinal);
				Assert.That(streak, Is.GreaterThanOrEqualTo(0), name);
				Assert.That(claim, Is.GreaterThan(streak), name + ": the streak advances, then the claim may refuse");
			}
		}

		// ---- M4 and the 600-tick fail check (pure) -----------------------------------------------------------------------------------------------------

		[Test]
		public void M4_TheFailCheckCountsAnAbandonedTrip()
		{
			Assert.That(McvLadderCA.NoOrderTicks, Is.EqualTo(600));
			var t = new McvLadderTrack();
			t.Asked(100);
			Assert.That(t.WaitSince, Is.EqualTo(100));
			Assert.That(t.Receipt(BotMcvPlanOutcome.Ordered, 101), Is.False);
			Assert.That(t.NoOrderRowDue(900, out _), Is.False, "an open plan: the MCV moves or deploys");

			// The DeployHere cell turned illegal on the way: the manager closes the plan as Abandoned when the MCV is idle again. The trip's time counts.
			Assert.That(t.Receipt(BotMcvPlanOutcome.Abandoned, 900), Is.False);
			Assert.That(t.Abandoned, Is.EqualTo(1));
			Assert.That(t.NoOrderRowDue(901, out var since), Is.True, "mcv_noorder: asked at 100, no outcome by 901");
			Assert.That(since, Is.EqualTo(100));
			Assert.That(t.NoOrderRowDue(902, out _), Is.False, "the clock restarted");
			Assert.That(t.NoOrderRowDue(1501, out _), Is.True, "one row per 600 stuck ticks");

			// Deferred and NoLegalSite answers leave no receipt: the clock runs through them.
			var d = new McvLadderTrack();
			d.Asked(0);
			d.Asked(300);
			Assert.That(d.NoOrderRowDue(599, out _), Is.False);
			Assert.That(d.NoOrderRowDue(600, out _), Is.True);

			// Rejected counts like Abandoned; Revoked is the guard acting (a fresh start); Deployed and Lost end the state.
			var r = new McvLadderTrack();
			r.Asked(0);
			r.Receipt(BotMcvPlanOutcome.Rejected, 10);
			Assert.That(r.WaitSince, Is.EqualTo(0));
			r.Receipt(BotMcvPlanOutcome.Ordered, 20);
			r.Receipt(BotMcvPlanOutcome.Revoked, 700);
			Assert.That(r.WaitSince, Is.EqualTo(700));
			Assert.That(r.NoOrderRowDue(1299, out _), Is.False);
			Assert.That(r.Receipt(BotMcvPlanOutcome.Deployed, 800), Is.True);
			Assert.That(new McvLadderTrack().Receipt(BotMcvPlanOutcome.Lost, 1), Is.True);

			// The wiring: every receipt feeds the clock before the issuer book; the row is DEV only.
			var issuer = Bots("ExpansionPlannerBotModule.McvIssuer.cs");
			var receipt = Section(issuer, "void IBotMcvExpansionSiteProvider.McvPlanReceipt(", "bool IBotMcvExpansionSiteProvider.McvPlanRevoked(");
			Assert.That(receipt.IndexOf("McvLadderReceipt(id, outcome);", StringComparison.Ordinal), Is.LessThan(receipt.IndexOf("if (!mcvIssuer.Receipt(id, plan, outcome))", StringComparison.Ordinal)));
			Assert.That(receipt.IndexOf("McvLadderReceipt(id, outcome);", StringComparison.Ordinal), Is.GreaterThan(receipt.IndexOf("!McvSingleIssuerArmed)\n\t\t\t\treturn;", StringComparison.Ordinal)), "armed only");
			Assert.That(Section(issuer, "BotMcvPlan McvArmedAnswer(Actor mcv)", "BotMcvPlan McvNoSiteAnswer(Actor mcv)"), Does.Contain("McvLadderAsked(mcv);"));
			Assert.That(Ladder(), Does.Contain("if (track.NoOrderRowDue(now, out var since))\n\t\t\t\t\tif (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))\n\t\t\t\t\t\tLog.Write(\"debug\", $\"AI ({player.ClientIndex}): mcv_noorder mcv={id}"));
		}

		// ---- M3: the planner never answers Retreat; switch off = nothing ------------------------------------------------------------------------------

		[Test]
		public void M3_NoRetreatAnswerAndNoOrderAndNothingWhileOff()
		{
			Assert.That(Enum.GetNames<McvLadderRung>(), Does.Not.Contain("Retreat"));
			var ladder = Ladder();
			foreach (var file in new[] { "ExpansionPlannerBotModule.McvLadder.cs", "ExpansionPlannerBotModule.McvIssuer.cs", "ExpansionPlannerBotModule.cs" })
				Assert.That(Bots(file), Does.Not.Contain("BotMcvPlan.Retreat("), file + ": rungs 3 and 4 deploy instead (a Retreat has no open plan and cannot be revoked)");

			Assert.That(ladder, Does.Not.Contain("QueueOrder").And.Not.Contain("new Order("), "the manager is the only issuer");

			// Off: both books stay empty (they are filled only on an armed ask, receipt or revoke flag), so the tick returns at its first statement.
			Assert.That(Section(ladder, "void McvLadderTick()", "// The danger trigger"), Does.Contain("{\n\t\t\tif (mcvLadder.Count == 0 && mcvIssuer.Count == 0)\n\t\t\t\treturn;"));
			Assert.That(Section(ladder, "BotMcvPlan McvLadderAnswer(Actor mcv)", "var id = mcv.ActorID;"),
				Does.Contain("if (mcv == null || mcv.IsDead || !mcv.Info.HasTraitInfo<MobileInfo>() || DeployProfile(mcv) is not { } profile)\n\t\t\t\treturn default;"), "a yard stays NoOpinion");

			// Fable's N1 note and the 3a review point (a) are in the issuer partial.
			var issuer = Bots("ExpansionPlannerBotModule.McvIssuer.cs");
			Assert.That(issuer, Does.Contain("N1 (Fable, owed from 3a)").And.Contain("GrantTimedConditionOnDeploy"));
			Assert.That(issuer, Does.Contain("Fable 3a review point (a)"));
		}
	}
}
