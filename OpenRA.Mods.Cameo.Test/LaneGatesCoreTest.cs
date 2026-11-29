#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// DEF-LANES P3b (design notes 03, 04, 05; Sol PASS_DESIGN DAFC97DB): the pure core. No world.
	[TestFixture]
	public class LaneGatesCoreTest
	{
		const long Floor = 100;

		static LaneFootprint Cell(int x, int y) => LaneFootprint.From([new CPos(x, y)]);

		static LaneObligations Store(int count)
		{
			var store = new LaneObligations();
			store.Rebuild(Enumerable.Range(0, count).Select(i => new LaneObligation(Cell(i * 5, 0), Cell(i * 5, 1)) { Owner = "a" }));
			return store;
		}

		static void Cover(LaneObligations store, int index, long value)
		{
			store.QueueCover(new CPos(index * 5, 0), 0, value);
			store.StepCover(int.MaxValue);
		}

		static LaneGraph Graph(CPos[] centres, params (CPos Gate, int A, int B)[] gates)
		{
			var list = gates.Select(g => (LaneFootprint.From([g.Gate]), (IReadOnlyList<int>)new[] { g.A, g.B })).ToList();
			return new LaneGraph(1, centres, list);
		}

		static string Source(string file) =>
			System.IO.File.ReadAllText(System.IO.Path.Combine(System.AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void OffMeansNoGateStateIsTouched()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/DefenseCoveragePlanner.cs");
			Assert.That(planner, Does.Contain("public readonly bool LaneGates = false;"));
			Assert.That(planner, Does.Contain("if (Info.LaneGates && GatesArmed)\n\t\t\t\t\tGateDefenceAdded(a);"));
			Assert.That(planner, Does.Contain("if (Info.LaneGates && buildings.Contains(a) && GatesArmed)\n\t\t\t\tGateDefenceRemoved(a);"));
			Assert.That(planner, Does.Contain("if (Info.LaneGates && roles.Any(r => r != BotUnitRole.AntiAir) && ChooseGateCell(defense, canPlace) is { } gateCell)"));
			Assert.That(planner, Does.Contain("if (Info.LaneGates)\n\t\t\t\tGateOtherPlaced();"));

			var gates = Source("mods/Cameo/Traits/BotModules/DefenseCoveragePlanner.Gates.cs");
			Assert.That(gates, Does.Contain("bool GatesArmed => Info.LaneGates && LanesArmed && !ablateGates.Off(player, AblationIds.DefLanesGate);"));
			Assert.That(gates, Does.Contain("if (!Info.LaneGates || !GatesArmed)\n\t\t\t\treturn null;"));
			Assert.That(OpenRA.Mods.CA.Traits.AblationIds.DefLanesGate, Is.EqualTo("def_lanes_gate"));
		}

		// ---- identity (note 05 B)

		[Test]
		public void AFootprintIsItsCellsWhateverTheOrder()
		{
			var a = LaneFootprint.From([new CPos(3, 2), new CPos(4, 2), new CPos(5, 2), new CPos(4, 3)]);
			var b = LaneFootprint.From([new CPos(4, 3), new CPos(5, 2), new CPos(3, 2), new CPos(4, 2), new CPos(4, 2)]);
			Assert.That(a, Is.EqualTo(b));
			Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
			Assert.That(a.Count, Is.EqualTo(4));
			Assert.That(a.Anchor, Is.EqualTo(new CPos(3, 2)));
			Assert.That(a.Encode(), Is.EqualTo("2,3,3,3,4,1"), "rows of consecutive cells: Y, first X, count");
			Assert.That(a.Cells(), Is.EqualTo(new[] { new CPos(3, 2), new CPos(4, 2), new CPos(5, 2), new CPos(4, 3) }));
			Assert.That(a.Contains(new CPos(5, 2)) && !a.Contains(new CPos(6, 2)), Is.True);
		}

		[Test]
		public void NoPrefixAndNoTruncation()
		{
			// Two long footprints that differ only in their last cell are two gates.
			var a = LaneFootprint.From(Enumerable.Range(0, 100).Select(i => new CPos(i % 10 * 2, i / 10)));
			var b = LaneFootprint.From(Enumerable.Range(0, 100).Select(i => i == 99 ? new CPos(40, 9) : new CPos(i % 10 * 2, i / 10)));
			Assert.That(a, Is.Not.EqualTo(b));
			Assert.That(a.Overlap(b), Is.EqualTo(99));
		}

		[Test]
		public void AHashCollisionCostsTimeNeverIdentity()
		{
			var a = LaneFootprint.From([new CPos(1, 1)], _ => 7UL);
			var b = LaneFootprint.From([new CPos(2, 1)], _ => 7UL);
			Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
			Assert.That(a, Is.Not.EqualTo(b));
			var byGate = new Dictionary<LaneFootprint, string> { [a] = "a", [b] = "b" };
			Assert.That(byGate.Count, Is.EqualTo(2));
			Assert.That(byGate[LaneFootprint.From([new CPos(2, 1)], _ => 7UL)], Is.EqualTo("b"));
		}

		[Test]
		public void TheSaveTextRoundTripsAndABadTextIsNothing()
		{
			var a = LaneFootprint.From([new CPos(-3, 2), new CPos(-2, 2), new CPos(7, 9)]);
			Assert.That(LaneFootprint.Decode(a.Encode()), Is.EqualTo(a));
			Assert.That(LaneFootprint.Decode("2,3"), Is.Null);
			Assert.That(LaneFootprint.Decode("2,x,1"), Is.Null);
			Assert.That(LaneFootprint.Decode("2,3,0"), Is.Null);
			Assert.That(LaneFootprint.Decode(""), Is.Null);

			// Valid but not canonical (two touching runs): still the one identity.
			Assert.That(LaneFootprint.Decode("2,3,1,2,4,1"), Is.EqualTo(LaneFootprint.From([new CPos(3, 2), new CPos(4, 2)])));
		}

		[Test]
		public void AShiftByOneCellIsFoundByOverlap()
		{
			var old = LaneFootprint.From([new CPos(5, 5), new CPos(6, 5), new CPos(7, 5)]);
			var shifted = LaneFootprint.From([new CPos(6, 5), new CPos(7, 5), new CPos(8, 5)]);
			var other = LaneFootprint.From([new CPos(5, 6), new CPos(6, 6)]);
			Assert.That(old.Overlap(shifted), Is.EqualTo(2));
			Assert.That(shifted.Overlap(old), Is.EqualTo(2));
			Assert.That(old.Overlap(other), Is.EqualTo(0));
			Assert.That(old.Middle, Is.EqualTo(new CPos(6, 5)));
		}

		// ---- applicability (note 05 A)

		[Test]
		public void TheGateToAnAllyZoneIsApplicableWhenTheEnemyReachesThatZone()
		{
			// X = 0 (ours), Y = 1 (an ally's base), Z = 2 (third, the enemy source). Gates X-Y and Y-Z.
			CPos[] centres = [new CPos(0, 0), new CPos(10, 0), new CPos(20, 0)];
			var graph = Graph(centres, (new CPos(5, 0), 0, 1), (new CPos(15, 0), 1, 2));
			var reach = new LaneReach(graph, [0], [2]);
			Assert.That(reach.Applicable(0), Is.True, "not ready = applicable, the safe side");
			reach.Step(int.MaxValue);
			Assert.That(reach.Done, Is.True);
			Assert.That(reach.Applicable(0), Is.True, "Y is reached from Z without crossing X");
			Assert.That(reach.Applicable(1), Is.False, "the gate Y-Z does not touch X: not an obligation of X");

			// The same map with no way into Y: not applicable.
			var closed = Graph(centres, (new CPos(5, 0), 0, 1));
			var none = new LaneReach(closed, [0], [2]);
			none.Step(int.MaxValue);
			Assert.That(none.Applicable(0), Is.False);

			// The ally in Y owns (Y-Z, Y).
			var ally = new LaneReach(graph, [1], [2]);
			ally.Step(int.MaxValue);
			Assert.That(ally.Applicable(1), Is.True);
			Assert.That(ally.Applicable(0), Is.False, "X is only reached through Y itself");
		}

		[Test]
		public void TheReachPassIsTheSameHoweverTheBudgetIsCut()
		{
			CPos[] centres = [new CPos(0, 0), new CPos(10, 0), new CPos(20, 0), new CPos(30, 0), new CPos(40, 0)];
			var graph = Graph(centres, (new CPos(5, 0), 0, 1), (new CPos(15, 0), 1, 2), (new CPos(25, 0), 2, 3), (new CPos(35, 0), 3, 4));
			var whole = new LaneReach(graph, [2], [4]);
			whole.Step(int.MaxValue);
			var sliced = new LaneReach(graph, [2], [4]);
			var turns = 0;
			while (!sliced.Done && turns++ < 100)
				Assert.That(sliced.Step(1), Is.LessThanOrEqualTo(1));

			for (var z = 0; z < 5; z++)
				Assert.That(sliced.Reached(z), Is.EqualTo(whole.Reached(z)));

			Assert.That(whole.Reached(3) && !whole.Reached(1) && !whole.Reached(0), Is.True, "the defended zone 2 cuts the map");
		}

		// ---- routes (note 03 section 3.5)

		[Test]
		public void EqualRoutesTakeTheSmallestGateKeyWhateverTheOrder()
		{
			// A diamond: 0 - 1 - 3 and 0 - 2 - 3, both of cost 20. Gate keys in (Y, X) order: (5,0) (0,5) (10,5) (5,10).
			CPos[] centres = [new CPos(0, 0), new CPos(10, 0), new CPos(0, 10), new CPos(10, 10)];
			(CPos, int, int)[] gates = [(new CPos(5, 0), 0, 1), (new CPos(0, 5), 0, 2), (new CPos(10, 5), 1, 3), (new CPos(5, 10), 2, 3)];
			var forward = new LaneRoutes(Graph(centres, gates), [0]);
			forward.Step(int.MaxValue);
			var reversed = new LaneRoutes(Graph(centres, Enumerable.Reverse(gates).ToArray()), [0]);
			var turns = 0;
			while (!reversed.Done && turns++ < 1000)
				reversed.Step(1);

			foreach (var routes in new[] { forward, reversed })
			{
				Assert.That(routes.Done, Is.True);
				Assert.That(routes.Cost(3), Is.EqualTo(20));
				Assert.That(routes.GateToward(3), Is.EqualTo(2), "the gate at (10,5), the smaller key of the two equal ways");
				Assert.That(routes.NextToward(3), Is.EqualTo(1));
				Assert.That(routes.GateToward(0), Is.EqualTo(-1));
				Assert.That(routes.Cost(1), Is.EqualTo(10));
			}

			var island = new LaneRoutes(Graph([.. centres, new CPos(50, 50)], gates), [0]);
			island.Step(int.MaxValue);
			Assert.That(island.Cost(4), Is.EqualTo(LaneRoutes.Unreached));
		}

		// ---- the selector (note 03 section 3.2)

		[Test]
		public void AnOpenFloorBeatsALargerExtra()
		{
			// Sol's pin: floor 100; A cover 0, extra 0; B cover 100, extra 200. A is chosen although B's total unmet is larger.
			var a = LaneRank.Of(0, 0, 100, 0);
			var b = LaneRank.Of(1, 100, 100, 200);
			Assert.That(a.Phase, Is.EqualTo(LaneRank.Floor));
			Assert.That(b.Phase, Is.EqualTo(LaneRank.Extra));
			Assert.That(b.Unmet, Is.GreaterThan(a.Unmet));
			Assert.That(a.Before(b) && !b.Before(a), Is.True);
			Assert.That(LaneRank.Of(2, 300, 100, 200).Qualifies, Is.False);
			Assert.That(LaneRank.Of(0, 40, 100, 0).Before(LaneRank.Of(1, 40, 100, 0)), Is.True, "ties by gate key");
			Assert.That(LaneRank.Of(1, 10, 100, 0).Before(LaneRank.Of(0, 40, 100, 0)), Is.True, "the larger unmet floor first");
		}

		[Test]
		public void TheFirstDefencesFollowCoverageAndAnOpenFloorAlternatesStrictly()
		{
			var turns = new LaneGateTurns();
			Assert.That(turns.GateTurn(0, 2, true, true), Is.False);
			Assert.That(turns.GateTurn(1, 2, true, true), Is.False, "the first min_count defences are coverage");

			// A learned split of 0 (splitSaysLane false) can not starve the floors; the floors can not starve coverage.
			Assert.That(turns.GateTurn(2, 2, true, false), Is.True, "starting with the floor");
			Assert.That(turns.GateTurn(2, 2, true, false), Is.True, "asking does not move the alternation");
			turns.Committed(true, true);
			Assert.That(turns.GateTurn(3, 2, true, true), Is.False);
			turns.Committed(true, false);
			Assert.That(turns.GateTurn(4, 2, true, false), Is.True);

			// Extra phase: the split decides.
			turns.Committed(false, true);
			Assert.That(turns.GateTurn(5, 2, false, false), Is.False);
			Assert.That(turns.GateTurn(5, 2, false, true), Is.True);
		}

		// ---- cover and sweeps (note 04 B, note 05 C)

		[Test]
		public void TheTwentiethGateAloneBelowItsFloorIsChosen()
		{
			var store = Store(20);
			for (var i = 0; i < 19; i++)
				Cover(store, i, 100);

			var sweep = new LaneSweep(4, 16);
			store.Attach(sweep);
			sweep.Step(store, int.MaxValue, i => store.Rank(i, 0, Floor, true));
			Assert.That(sweep.Choose(store, i => store.Rank(i, 0, Floor, true), out var floorOpen), Is.EqualTo(19), "no nearest-16 cut");
			Assert.That(floorOpen, Is.True);
		}

		[Test]
		public void SeventyDefencesOnOneGateAllCount()
		{
			var store = Store(3);
			for (var d = 0; d < 70; d++)
				store.QueueCover(new CPos(5, 1), 1, 10);

			Assert.That(store.CoverLagging, Is.True);
			var used = 0;
			while (store.CoverLagging)
				used += store.StepCover(7);

			Assert.That(used, Is.EqualTo(70 * 3), "one range test per defence and obligation");
			Assert.That(store[1].Standing, Is.EqualTo(700));
			Assert.That(store[0].Standing, Is.EqualTo(0));

			// A lost defence takes exactly its own value back.
			store.QueueCover(new CPos(5, 1), 1, -10);
			store.StepCover(int.MaxValue);
			Assert.That(store[1].Standing, Is.EqualTo(690));
		}

		[Test]
		public void ContinuousUpdatesDoNotRestartASweep()
		{
			// Note 05 C pin 1: 40 obligations, 8 per turn, a cover change on every turn: done in 5 turns.
			var store = Store(40);
			var sweep = new LaneSweep(4, 16);
			store.Attach(sweep);
			for (var turn = 1; turn <= 5; turn++)
			{
				Assert.That(sweep.Completed, Is.EqualTo(0));
				Assert.That(sweep.Step(store, 8, i => store.Rank(i, turn, Floor, true)), Is.EqualTo(8));
				store.SetExtra(turn, turn + 1);
			}

			Assert.That(sweep.Completed, Is.EqualTo(1));
			Assert.That(sweep.HasResult && sweep.Requested, Is.True, "the changes ask for the next sweep; requests coalesce");
		}

		[Test]
		public void APledgeAfterTheSweepSendsThePlacementToTheSecond()
		{
			// Note 05 C pin 3.
			var store = Store(3);
			var sweep = new LaneSweep(4, 16);
			store.Attach(sweep);
			sweep.Step(store, int.MaxValue, i => store.Rank(i, 0, Floor, true));
			Assert.That(sweep.Choose(store, i => store.Rank(i, 0, Floor, true), out _), Is.EqualTo(0));

			store.AddPledge(0, "b", 100, 500);
			Assert.That(sweep.Choose(store, i => store.Rank(i, 10, Floor, true), out _), Is.EqualTo(1));

			// The pledge runs out: the first gate is open again on the live state.
			Assert.That(sweep.Choose(store, i => store.Rank(i, 500, Floor, true), out _), Is.EqualTo(0));
		}

		[Test]
		public void AnExtraCanNotWinAfterAFloorOpened()
		{
			// Sol's code pin: six gates at their floor with an extra each; the sweep keeps the first four. Then gate 5 loses its defence.
			var store = Store(6);
			for (var i = 0; i < 6; i++)
			{
				Cover(store, i, 100);
				store.SetExtra(i, 50);
			}

			var sweep = new LaneSweep(4, 16);
			store.Attach(sweep);
			sweep.Step(store, int.MaxValue, i => store.Rank(i, 0, Floor, true));
			Assert.That(sweep.Choose(store, i => store.Rank(i, 0, Floor, true), out var before), Is.EqualTo(0));
			Assert.That(before, Is.False);

			Cover(store, 5, -100);
			Assert.That(sweep.Choose(store, i => store.Rank(i, 0, Floor, true), out var after), Is.EqualTo(5));
			Assert.That(after, Is.True);
		}

		[Test]
		public void MoreChangesThanTheListHoldsMeansTheCoverageRule()
		{
			var store = Store(20);
			var sweep = new LaneSweep(4, 16);
			store.Attach(sweep);
			sweep.Step(store, int.MaxValue, i => store.Rank(i, 0, Floor, true));
			for (var i = 0; i < 16; i++)
				store.SetExtra(i, 5);

			Assert.That(sweep.Choose(store, i => store.Rank(i, 0, Floor, true), out _), Is.EqualTo(0), "16 changes still fit");
			store.SetExtra(16, 5);
			Assert.That(sweep.Choose(store, i => store.Rank(i, 0, Floor, true), out _), Is.EqualTo(-1));
			Assert.That(sweep.Requested, Is.True);

			// The next sweep clears it.
			sweep.Step(store, int.MaxValue, i => store.Rank(i, 0, Floor, true));
			Assert.That(sweep.Choose(store, i => store.Rank(i, 0, Floor, true), out _), Is.EqualTo(0));
		}

		[Test]
		public void ANewGenerationDiscardsTheSweepAndKeepsThePledges()
		{
			var store = Store(3);
			var sweep = new LaneSweep(4, 16);
			store.Attach(sweep);
			sweep.Step(store, int.MaxValue, i => store.Rank(i, 0, Floor, true));
			store.AddPledge(2, "a", 100, 900);
			store.MarkUnbuildable(1, "b", 400);

			// A re-cut: gate 0 is gone, a new gate sorts in front. Indices move; keys carry the state.
			var kept = new[] { store[1], store[2] };
			store.Rebuild(kept.Append(new LaneObligation(Cell(-5, 0), Cell(-5, 1))));
			Assert.That(sweep.Choose(store, i => store.Rank(i, 0, Floor, true), out _), Is.EqualTo(-1), "the old result is void");
			Assert.That(store.Count, Is.EqualTo(3));
			Assert.That(store.Cover(2, 0), Is.EqualTo(100), "the pledge followed its key to the new index");
			Assert.That(store.Rank(1, 399, Floor, true).Qualifies, Is.False, "so did the unbuildable time");
			Assert.That(store.Rank(1, 400, Floor, true).Qualifies, Is.True);
		}

		// ---- Sonnet review of a0905634 + 7b1e8b6a (FIX 1-3, two minors)

		[Test]
		public void TheEndOfAnUnbuildableTimeIsAnEventForTheSweep()
		{
			var store = Store(3);
			Cover(store, 0, 100);
			Cover(store, 2, 100);
			store.MarkUnbuildable(1, "b", 400);
			var sweep = new LaneSweep(4, 16);
			store.Attach(sweep);
			sweep.Step(store, int.MaxValue, i => store.Rank(i, 0, Floor, true));
			Assert.That(sweep.Choose(store, i => store.Rank(i, 399, Floor, true), out _), Is.EqualTo(-1), "skipped while unbuildable");

			store.Expire(399);
			Assert.That(store[1].UnbuildableUntil, Is.EqualTo(400), "not yet");
			store.Expire(400);
			Assert.That(store[1].UnbuildableUntil, Is.EqualTo(int.MinValue));
			Assert.That(sweep.Choose(store, i => store.Rank(i, 400, Floor, true), out var floorOpen), Is.EqualTo(1), "the gate is looked at again without a new sweep");
			Assert.That(floorOpen, Is.True);
		}

		[Test]
		public void TheUnbuildableTimeSurvivesANewLayoutAndStillEnds()
		{
			var store = Store(2);
			store.MarkUnbuildable(1, "b", 400);
			store.Rebuild(new[] { store[0], store[1] }.Select(o => new LaneObligation(o.Gate, o.Side) { Owner = "a" }));
			Assert.That(store[1].UnbuildableUntil, Is.EqualTo(400));
			store.Expire(500);
			Assert.That(store[1].UnbuildableUntil, Is.EqualTo(int.MinValue));
		}

		[Test]
		public void ASeatThatStoppedAskingNoLongerDilutesTheShares()
		{
			var budget = new LaneWorkBudget(100, 10, 50);
			budget.SetPending("a", true);
			budget.SetPending("b", true);
			Assert.That(budget.Take(0, "a", 10), Is.EqualTo(10));
			Assert.That(budget.Take(0, "b", 10), Is.EqualTo(10));

			// Inside the idle time the silent seat still holds its share.
			Assert.That(budget.Take(40, "b", 1000), Is.EqualTo(50));

			// After it, the seat that asks gets the whole tick.
			Assert.That(budget.Take(100, "b", 1000), Is.EqualTo(100));

			// The seat comes back: it is counted again from the next tick it is pending in.
			budget.SetPending("a", true);
			Assert.That(budget.Take(101, "a", 1000), Is.EqualTo(50));
		}

		[Test]
		public void NewSourcesMakeEveryGateApplicableUntilTheNewPassIsDone()
		{
			var board = new TeamGateBoard();
			board.Store.Rebuild(Enumerable.Range(0, 2).Select(i => new LaneObligation(Cell(i * 5, 0), Cell(i * 5, 1)) { Owner = "a" }));
			board.Store.SetApplicable(0, false);
			board.SetSources([3]);
			Assert.That(board.Store[0].Applicable, Is.True);

			board.Store.SetApplicable(1, false);
			board.SetSources([3]);
			Assert.That(board.Store[1].Applicable, Is.False, "the same sources: nothing restarts");
		}

		[Test]
		public void TheFloorIsKnownBeforeTheSweepAndLaggingCoverPlacesNothing()
		{
			var gates = Source("mods/Cameo/Traits/BotModules/DefenseCoveragePlanner.Gates.cs");

			// FIX 1: the basic value is set before the gate work, and a changed floor asks for a new sweep.
			var basic = gates.IndexOf("gateBasicValue = Math.Max(1, ValueOf(defense));", System.StringComparison.Ordinal);
			var refresh = gates.IndexOf("if (!RefreshGates() || gateLayoutSeen != gateBoard.Store.Generation)", System.StringComparison.Ordinal);
			Assert.That(basic, Is.GreaterThan(0));
			Assert.That(basic, Is.LessThan(refresh));
			Assert.That(gates, Does.Contain("if (GateFloor != gateFloorSwept)\n\t\t\t{\n\t\t\t\tgateFloorSwept = GateFloor;\n\t\t\t\tgateSweep.Request();\n\t\t\t}\n\n\t\t\tgateBoard.Store.Expire(tick);\n\t\t\tGateWork(tick);"));

			// FIX 3: no gate placement while cover jobs wait; a new layout queues the whole team's defences once.
			var lagging = gates.IndexOf("if (store.CoverLagging)\n\t\t\t\treturn null;", System.StringComparison.Ordinal);
			var choose = gates.IndexOf("gateSweep.Choose(store", System.StringComparison.Ordinal);
			Assert.That(lagging, Is.GreaterThan(0));
			Assert.That(lagging, Is.LessThan(choose));
			Assert.That(gates, Does.Contain("gateBoard.QueuedGeneration = store.Generation;\n\t\t\tforeach (var a in world.Actors)"));
			Assert.That(gates, Does.Contain("(a.Owner == player || gateBoard.IsMember(a.Owner.InternalName))"), "members only: a human ally's defences are never taken out again");
			Assert.That(gates, Does.Not.Contain("a.Owner.IsAlliedWith(player)"));
		}

		[Test]
		public void APlacedDefenceLeavesNoDipBetweenItsPledgeAndItsCover()
		{
			var store = Store(1);
			store.AddPledge(0, "a", 100, 900);
			Assert.That(store.Cover(0, 0), Is.EqualTo(100));

			// The planner ends the pledge and queues the cover in one call: the store is lagging for as long as the cover reads low.
			store.EndPledge(0, "a", false);
			store.QueueCover(new CPos(0, 0), 0, 100);
			Assert.That(store.Cover(0, 0), Is.EqualTo(0));
			Assert.That(store.CoverLagging, Is.True, "ChooseGateCell places nothing now");
			store.StepCover(int.MaxValue);
			Assert.That(store.CoverLagging, Is.False);
			Assert.That(store.Cover(0, 0), Is.EqualTo(100));
		}

		[Test]
		public void TheOwnerPlacesUntilItFailsThenTheNextMemberHelps()
		{
			var store = Store(1);
			string[] members = ["a", "b", "c"];
			bool Never(string _) => false;
			bool Always(string _) => true;
			Assert.That(store.ActingOwner(0, members, 0, Never, Always), Is.EqualTo("a"));

			// The owner's pledge runs out unfulfilled: b helps; b can not build there: c.
			store.AddPledge(0, "a", 100, 50);
			store.Expire(50);
			Assert.That(store.ActingOwner(0, members, 60, Never, Always), Is.EqualTo("b"));
			Assert.That(store.ActingOwner(0, members, 60, Never, m => m != "b"), Is.EqualTo("c"));

			// The owner pledges again: it has the gate back.
			store.AddPledge(0, "a", 100, 200);
			Assert.That(store.ActingOwner(0, members, 70, Never, Always), Is.EqualTo("a"));

			// A defeated owner: the next member at once.
			Assert.That(store.ActingOwner(0, members, 70, m => m == "a", Always), Is.EqualTo("b"));
			Assert.That(store.ActingOwner(0, members, 70, _ => true, Always), Is.Null);
		}

		// ---- the budget (note 05 C)

		[Test]
		public void TwelveSeatsAtTheFloorBudgetAllFinishTogether()
		{
			// Note 05 C pin 2: 384 per tick, 32 per seat, every seat with a 100-obligation sweep: all done within 4 turns.
			var budget = new LaneWorkBudget(384, 32);
			var seats = Enumerable.Range(0, 12).Select(i => "seat" + i.ToString("00")).ToArray();
			var left = seats.ToDictionary(s => s, _ => 100);
			foreach (var seat in seats)
				budget.SetPending(seat, true);

			for (var tick = 0; tick < 4; tick++)
			{
				Assert.That(left.Values.All(v => v > 0), Is.True, "nobody is done before the others");
				foreach (var seat in seats)
					left[seat] -= budget.Take(tick, seat, left[seat]);

				Assert.That(budget.SpentThisTick, Is.LessThanOrEqualTo(384));
				Assert.That(left.Values.Max() - left.Values.Min(), Is.LessThanOrEqualTo(32), "no seat is more than one turn behind");
			}

			Assert.That(left.Values.All(v => v == 0), Is.True);
		}

		[Test]
		public void TheGlobalCapHoldsWhenTheMinimumsDoNotFit()
		{
			// Sol's code pin: 12 seats x 32 = 384 > 100. Never more than 100 in a tick, and the rotation evens it out.
			var budget = new LaneWorkBudget(100, 32);
			var seats = Enumerable.Range(0, 12).Select(i => "seat" + i.ToString("00")).ToArray();
			var got = seats.ToDictionary(s => s, _ => 0);
			foreach (var seat in seats)
				budget.SetPending(seat, true);

			for (var tick = 0; tick < 12; tick++)
			{
				var inTick = 0;
				foreach (var seat in seats)
				{
					var grant = budget.Take(tick, seat, 1000);
					got[seat] += grant;
					inTick += grant;
				}

				Assert.That(inTick, Is.EqualTo(100));
			}

			Assert.That(got.Values.Distinct().Count(), Is.EqualTo(1), "after one full rotation every seat had the same");
			Assert.That(got.Values.First(), Is.EqualTo(100));
		}

		[Test]
		public void AnUnusedShareGoesToTheSeatsThatAskLater()
		{
			var budget = new LaneWorkBudget(100, 10);
			budget.SetPending("a", true);
			budget.SetPending("b", true);
			Assert.That(budget.Take(0, "a", 10), Is.EqualTo(10));
			Assert.That(budget.Take(0, "b", 1000), Is.EqualTo(90));
			Assert.That(budget.Take(0, "a", 1000), Is.EqualTo(0), "the tick is spent");

			// A seat that was not counted for this tick still gets what is over, never more.
			Assert.That(budget.Take(1, "c", 30), Is.EqualTo(0));
			Assert.That(budget.Take(1, "a", 20), Is.EqualTo(20));
			Assert.That(budget.Take(1, "c", 1000), Is.EqualTo(30));
			budget.GiveBack(1, 5);
			Assert.That(budget.Take(1, "b", 1000), Is.EqualTo(55));
		}

		[Test]
		public void CoverUpdatesCanNotStarveTheSweepInsideASeat()
		{
			// Sol's code pin: cover work that never ends. The sweep still gets its part of every grant.
			var swept = 0;
			var covered = 0;
			var used = LaneSeatWork.Run(30, null, b => { covered += b; return b; }, b => { swept += b; return b; }, false, true, true);
			Assert.That(used, Is.EqualTo(30));
			Assert.That(swept, Is.EqualTo(15));
			Assert.That(covered, Is.EqualTo(15));

			// A kind that needs little leaves the rest to the others, in order.
			swept = 0;
			var tables = 0;
			LaneSeatWork.Run(30, b => { var n = System.Math.Min(b, 4 - tables); tables += n; return n; }, null, b => { swept += b; return b; }, true, false, true);
			Assert.That(tables, Is.EqualTo(4));
			Assert.That(swept, Is.EqualTo(26));
		}
	}
}
