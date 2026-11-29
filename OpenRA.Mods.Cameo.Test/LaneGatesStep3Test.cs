#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// DEF-LANES P3b step 3: the approach walk, the gate an attack came through, the split of the lane budget, the save of the alternation,
	// and the pins of their wiring into the planner.
	[TestFixture]
	public class LaneGatesStep3Test
	{
		static string Source(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static LaneGraph Graph(CPos[] centres, params (CPos Gate, int A, int B)[] gates)
		{
			var list = gates.Select(g => (LaneFootprint.From([g.Gate]), (IReadOnlyList<int>)new[] { g.A, g.B })).ToList();
			return new LaneGraph(1, centres, list);
		}

		// ---- the approach walk

		[Test]
		public void TheWalkTakesTheFirstLegalCellTowardTheBaseThatStillCoversTheGate()
		{
			var gate = new CPos(10, 20);
			var home = new CPos(10, 0);

			// Steps of 3 cells, range 8: the points (10,17) and (10,14); (10,11) is 9 cells from the gate and is never looked at.
			Assert.That(LaneApproach.Walk(gate, home, 3, 8, _ => true, c => c == new CPos(10, 14), out _), Is.EqualTo(new CPos(10, 14)));
			Assert.That(LaneApproach.Walk(gate, home, 3, 8, _ => true, c => c == new CPos(11, 14), out _), Is.EqualTo(new CPos(11, 14)), "the surroundings of a point");
			Assert.That(LaneApproach.Walk(gate, home, 3, 8, _ => true, c => c.Y <= 17, out _), Is.EqualTo(new CPos(10, 17)), "the nearest point first");
			Assert.That(LaneApproach.Walk(gate, home, 3, 8, _ => true, c => c == new CPos(10, 11), out _), Is.Null, "a cell out of range would not cover the gate");

			Assert.That(LaneApproach.Walk(gate, home, 3, 8, _ => true, _ => false, out var tested), Is.Null);
			Assert.That(tested, Is.EqualTo(18), "two points, nine cells each");

			Assert.That(LaneApproach.Walk(gate, home, 3, 8, _ => false, _ => true, out tested), Is.Null, "the other side of the gate is not the defended side");
			Assert.That(tested, Is.Zero);

			Assert.That(LaneApproach.Walk(gate, gate, 3, 8, _ => true, _ => true, out _), Is.Null, "no way to walk");
		}

		[Test]
		public void TheWalkIsBounded()
		{
			var visited = 0;
			Assert.That(LaneApproach.Walk(new CPos(10, 200), new CPos(10, 0), 1, 100, _ => true, _ => { visited++; return false; }, out var tested), Is.Null);
			Assert.That(tested, Is.EqualTo(LaneApproach.MaxCells + 1));
			Assert.That(visited, Is.EqualTo(LaneApproach.MaxCells), "the cell over the bound is not asked");

			// Sixteen hops at most, whatever the cell bound: a step of 4 cells ends 64 cells from the gate.
			var farthest = 0;
			LaneApproach.Walk(new CPos(10, 200), new CPos(10, 0), 4, 1000, c => { farthest = Math.Max(farthest, 200 - c.Y); return false; }, _ => false, out _);
			Assert.That(farthest, Is.EqualTo(LaneApproach.MaxHops * 4 + 1));
		}

		// ---- which gate an attack came through

		[Test]
		public void AnAttackComesThroughTheGateItsZoneRouteEntersTheBaseZoneBy()
		{
			// Zones in a row: 0 the base, 1, 2. Gate A (20,10) joins 0-1, gate B (40,10) joins 1-2.
			var graph = Graph([new CPos(10, 10), new CPos(30, 10), new CPos(50, 10)], (new CPos(20, 10), 0, 1), (new CPos(40, 10), 1, 2));
			var routes = new LaneRoutes(graph, [0]);
			Assert.That(LaneApproach.EntryGate(routes, 2, 0), Is.EqualTo(-1), "not done: nothing");
			while (!routes.Done)
				routes.Step(1000);

			var fromFar = LaneApproach.EntryGate(routes, 2, 0);
			Assert.That(fromFar, Is.GreaterThanOrEqualTo(0));
			Assert.That(graph.Gate(fromFar).Middle, Is.EqualTo(new CPos(20, 10)), "two zones away: still the gate into the base zone");
			Assert.That(LaneApproach.EntryGate(routes, 1, 0), Is.EqualTo(fromFar));
			Assert.That(LaneApproach.EntryGate(routes, 0, 0), Is.EqualTo(-1), "already inside");
			Assert.That(LaneApproach.EntryGate(routes, -1, 0), Is.EqualTo(-1), "in no zone");
			Assert.That(LaneApproach.EntryGate(null, 2, 0), Is.EqualTo(-1));
		}

		[Test]
		public void AnUnreachedZoneGivesNoGate()
		{
			// Zone 2 has no gate at all.
			var graph = Graph([new CPos(10, 10), new CPos(30, 10), new CPos(90, 90)], (new CPos(20, 10), 0, 1));
			var routes = new LaneRoutes(graph, [0]);
			while (!routes.Done)
				routes.Step(1000);

			Assert.That(LaneApproach.EntryGate(routes, 2, 0), Is.EqualTo(-1));
		}

		// ---- the lane budget over the gates

		[Test]
		public void TheLaneBudgetIsSplitByGateWeight()
		{
			Assert.That(LaneApproach.Budget(0, 600, 500), Is.EqualTo(300), "no defence yet: one basic defence is the base");
			Assert.That(LaneApproach.Budget(4000, 600, 500), Is.EqualTo(2000));
			Assert.That(LaneApproach.Budget(4000, 600, 0), Is.Zero);
			Assert.That(LaneApproach.Budget(4000, 600, -5), Is.Zero);

			Assert.That(LaneApproach.Split(2000, 30, 40), Is.EqualTo(1500));
			Assert.That(LaneApproach.Split(2000, 10, 40), Is.EqualTo(500));
			Assert.That(LaneApproach.Split(2000, 0, 40), Is.Zero, "a gate nobody came through gets no extra");
			Assert.That(LaneApproach.Split(2000, 10, 0), Is.Zero);
			Assert.That(LaneApproach.Split(0, 10, 40), Is.Zero);

			// Note 03 pin: the extra never beats an open floor.
			Assert.That(LaneRank.Of(0, 0, 100, 0).Before(LaneRank.Of(1, 100, 100, LaneApproach.Split(2000, 30, 40))), Is.True);
		}

		// ---- the save of the alternation

		[Test]
		public void TheAlternationRoundTripsAndADamagedTextRestoresNothing()
		{
			Assert.That(LaneGateSave.Encode(true, 600), Is.EqualTo("1,1,600"));
			Assert.That(LaneGateSave.Decode(LaneGateSave.Encode(true, 600), out var next, out var basic), Is.True);
			Assert.That(next, Is.True);
			Assert.That(basic, Is.EqualTo(600));
			Assert.That(LaneGateSave.Decode(LaneGateSave.Encode(false, 1), out next, out basic), Is.True);
			Assert.That(next, Is.False);
			Assert.That(basic, Is.EqualTo(1));

			foreach (var bad in new[] { null, "", "1,1", "2,1,600", "1,2,600", "1,1,-4", "1,x,600", "1,1,600,0" })
			{
				Assert.That(LaneGateSave.Decode(bad, out next, out basic), Is.False, bad ?? "null");
				Assert.That(next, Is.False);
				Assert.That(basic, Is.Zero);
			}

			var turns = new LaneGateTurns();
			turns.Committed(true, true);
			Assert.That(turns.CoverageIsNext, Is.True);
			var restored = new LaneGateTurns();
			LaneGateSave.Decode(LaneGateSave.Encode(turns.CoverageIsNext, 600), out next, out _);
			restored.Restore(next);
			Assert.That(restored.GateTurn(5, 2, true, true), Is.False, "after the load the coverage rule still has its turn");
		}

		// ---- the wiring

		[Test]
		public void OffMeansNoStepThreeStateIsTouched()
		{
			var gates = Source("mods/Cameo/Traits/BotModules/DefenseCoveragePlanner.Gates.cs");
			foreach (var entry in new[] { "void GateHit(", "void GateAttemptMasked(", "void GateSave(", "void GateRestore(" })
			{
				var at = gates.IndexOf(entry, StringComparison.Ordinal);
				Assert.That(at, Is.GreaterThan(0), entry);
				var guard = gates.IndexOf("if (!Info.LaneGates || ", at, StringComparison.Ordinal);
				Assert.That(guard, Is.GreaterThan(at).And.LessThan(at + 200), entry + ": the switch is asked first");
			}

			var lanes = Source("mods/Cameo/Traits/BotModules/DefenseCoveragePlanner.Lanes.cs");
			Assert.That(lanes, Does.Contain("if (seen && Info.LaneGates)\n\t\t\t\tGateHit(attacker, tick, e.Damage.Value);"), "observed only: an attacker the bot sees");
			Assert.That(lanes, Does.Contain("var nodes = LaneSaveNodes();\n\t\t\tif (Info.LaneGates)\n\t\t\t\tGateSave(ref nodes);\n\n\t\t\treturn nodes;"));
			Assert.That(lanes, Does.Contain("if (Info.LaneGates)\n\t\t\t\tGateRestore(data);"));

			var retry = Source("mods/Cameo/Traits/BotModules/DefenseCoveragePlanner.Retry.cs");
			Assert.That(retry, Does.Contain("if (Info.LaneGates)\n\t\t\t\tGateAttemptMasked(type, cell);"));
		}

		[Test]
		public void TheWiringFollowsTheNotes()
		{
			var gates = Source("mods/Cameo/Traits/BotModules/DefenseCoveragePlanner.Gates.cs");

			// A refusal ends the pledge at once, is not a failure of the owner, and the gate keeps its turn.
			Assert.That(gates, Does.Contain("store.EndPledge(gatePending[p].Index, player.InternalName, false);\n\n\t\t\t\t\tgatePending.RemoveAt(p);\n\t\t\t\t\tgateTurns.Restore(false);"));

			// Ground attackers only, and only the owner of a gate sets its extra.
			Assert.That(gates, Does.Contain("attacker.Info.HasTraitInfo<AircraftInfo>()"));
			Assert.That(gates, Does.Contain("if (string.Equals(store[i].Owner, player.InternalName, StringComparison.Ordinal))\n\t\t\t\t\tstore.SetExtra(i, LaneApproach.Split(budget, gateLanes.Weight(i), total));"));

			// The extras are set before the choice; the approach walk runs only when the reach found nothing; an extra placement counts in the split.
			var extras = gates.IndexOf("RefreshGateExtras(tick);\n\t\t\tvar index = gateSweep.Choose(store", StringComparison.Ordinal);
			var walk = gates.IndexOf("best = LaneApproach.Walk(middle, player.HomeLocation, LaneApproach.StepCells, MaxRangeCells(defense)", StringComparison.Ordinal);
			var unbuildable = gates.IndexOf("store.MarkUnbuildable(index, player.InternalName, tick + gateUnbuildable);", StringComparison.Ordinal);
			Assert.That(extras, Is.GreaterThan(0));
			Assert.That(walk, Is.GreaterThan(extras));
			Assert.That(unbuildable, Is.GreaterThan(walk), "unbuildable only after the walk found nothing either");
			Assert.That(gates, Does.Contain("if (!floorOpen)\n\t\t\t\tlaneSplit.NotePlacement(true);"));

			// Follow-up (Sonnet nits 1 and 2): the walk steps in small steps from inside the reach, and a refused extra placement leaves the split.
			Assert.That(LaneApproach.StepCells, Is.EqualTo(2));
			Assert.That(gates, Does.Contain("gatePending.Add((defense.Name, best.Value, index, store.Generation, !floorOpen));"));
			Assert.That(gates, Does.Contain("if (gatePending[p].Extra)\n\t\t\t\t\t\tlaneSplit.UndoPlacement(true);"));
			var split = new LaneSplit();
			split.NotePlacement(true);
			split.NotePlacement(false);
			split.UndoPlacement(true);
			Assert.That((split.LanePlaced, split.CoveragePlaced), Is.EqualTo((0, 1)));
			split.UndoPlacement(true);
			Assert.That(split.LanePlaced, Is.EqualTo(0), "never below zero");

			// A defence of range 4 at a gate whose reach found nothing: with the old step (= the reach, 6) the first point was already out of range.
			Assert.That(LaneApproach.Walk(new CPos(10, 20), new CPos(10, 0), LaneApproach.StepCells, 4, _ => true, c => c.Y <= 17, out _), Is.EqualTo(new CPos(10, 17)));
			Assert.That(LaneApproach.Walk(new CPos(10, 20), new CPos(10, 0), 6, 4, _ => true, c => c.Y <= 17, out _), Is.Null);

			// The route table is lane work under the one budget.
			Assert.That(gates, Does.Contain("var tablesWork = gateBoard.PendingReach() != null || gateRoutes is { Done: false };"));
			Assert.That(gates, Does.Contain("if (used < budget && gateRoutes is { Done: false })\n\t\t\t\tused += Math.Max(1, gateRoutes.Step(budget - used));"));

			var pure = Source("mods/Cameo/Traits/BotModules/LaneApproach.cs");
			foreach (var word in new[] { "World", "Actor", "Random", "DateTime", "Stopwatch" })
				Assert.That(pure, Does.Not.Contain(word), word);
		}
	}
}
