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
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// DEF-LANES P3b, the gate before arming (Orchestrator 2026-11-29): the lane work of ALL seats in one tick at 36, 200 and 1000 zones.
	// The worst case on purpose: eight seats, every seat always has table work (its tables are thrown away as soon as they are done),
	// a new cover job per seat per tick and a sweep request per tick. No world: the same pure parts and the same order as
	// DefenseCoveragePlanner.GateWork (budget.Take, LaneSeatWork.Run, budget.GiveBack) with the default budget numbers.
	[TestFixture]
	public class LaneGatesBenchTest
	{
		const int Seats = 8, Ticks = 400, Runs = 5;
		const int PerTick = 2000, MinPerSeat = 32, SweepKeep = 4, SweepChanges = 16;
		const long Floor = 600;

		sealed class Seat
		{
			public string Name;
			public int Zone;
			public LaneReach Reach;
			public LaneRoutes Routes;
			public LaneSweep Sweep;
		}

		static LaneGraph Grid(int zones, out int side)
		{
			side = (int)Math.Ceiling(Math.Sqrt(zones));
			var centres = new List<CPos>();
			for (var i = 0; i < zones; i++)
				centres.Add(new CPos(i % side * 10 + 5, i / side * 10 + 5));

			var gates = new List<(LaneFootprint, IReadOnlyList<int>)>();
			for (var i = 0; i < zones; i++)
			{
				var x = i % side;
				var y = i / side;
				if (x + 1 < side && i + 1 < zones)
					gates.Add((LaneFootprint.From([new CPos(x * 10 + 10, y * 10 + 5)]), new[] { i, i + 1 }));

				if (i + side < zones)
					gates.Add((LaneFootprint.From([new CPos(x * 10 + 5, y * 10 + 10)]), new[] { i, i + side }));
			}

			return new LaneGraph(1, centres, gates);
		}

		// One run: the largest units and the longest time of one tick (all seats) and of one seat call.
		static (int Units, double TickMs, double CallMs) Run(int zones)
		{
			var graph = Grid(zones, out _);
			var store = new LaneObligations();
			store.Rebuild(Enumerable.Range(0, graph.GateCount).Select(g =>
				new LaneObligation(graph.Gate(g), LaneFootprint.From([graph.Gate(g).Anchor + new CVec(1, 1)])) { Owner = "s" + g % Seats }));

			var budget = new LaneWorkBudget(PerTick, MinPerSeat);
			var seats = new Seat[Seats];
			for (var s = 0; s < Seats; s++)
			{
				seats[s] = new Seat { Name = "s" + s, Zone = s * (zones - 1) / (Seats - 1), Sweep = new LaneSweep(SweepKeep, SweepChanges) };
				store.Attach(seats[s].Sweep);
			}

			var maxUnits = 0;
			double maxTick = 0, maxCall = 0;
			for (var tick = 1; tick <= Ticks; tick++)
			{
				var tickUnits = 0;
				double tickMs = 0;
				foreach (var seat in seats)
				{
					// The stream of updates: a defence placed near a gate, and the pick wants a fresh sweep.
					var gate = graph.Gate((tick * 7 + seat.Zone) % graph.GateCount).Anchor;
					store.QueueCover(gate, 6, 600);
					seat.Sweep.Request();
					if (seat.Reach == null || (seat.Reach.Done && seat.Routes.Done))
					{
						seat.Reach = new LaneReach(graph, [seat.Zone], [zones - 1 - seat.Zone]);
						seat.Routes = new LaneRoutes(graph, [seat.Zone]);
					}

					var started = Stopwatch.GetTimestamp();
					budget.SetPending(seat.Name, true);
					var grant = budget.Take(tick, seat.Name, PerTick);
					var used = 0;
					if (grant > 0)
					{
						var now = tick;
						used = LaneSeatWork.Run(
							grant,
							b =>
							{
								var u = 0;
								if (!seat.Reach.Done)
									u += Math.Max(1, seat.Reach.Step(b - u));

								if (!seat.Routes.Done && u < b)
									u += Math.Max(1, seat.Routes.Step(b - u));

								return u;
							},
							store.StepCover,
							b => seat.Sweep.Step(store, b, i => store.Rank(i, now, Floor, true)),
							!seat.Reach.Done || !seat.Routes.Done,
							store.CoverLagging,
							seat.Sweep.HasWork);
						budget.GiveBack(tick, grant - used);
					}

					var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
					tickUnits += used;
					tickMs += ms;
					maxCall = Math.Max(maxCall, ms);
				}

				maxUnits = Math.Max(maxUnits, tickUnits);
				maxTick = Math.Max(maxTick, tickMs);
			}

			return (maxUnits, maxTick, maxCall);
		}

		// The time gates use the best of several runs: a busy host can only make a run slower, never faster.
		static (int Units, double TickMs, double CallMs) Best(int zones)
		{
			Run(zones);
			var units = 0;
			double tick = double.MaxValue, call = double.MaxValue;
			for (var i = 0; i < Runs; i++)
			{
				var r = Run(zones);
				units = Math.Max(units, r.Units);
				tick = Math.Min(tick, r.TickMs);
				call = Math.Min(call, r.CallMs);
			}

			TestContext.Out.WriteLine($"zones {zones}: max units/tick {units}, worst tick (all {Seats} seats) {tick:0.000} ms, worst seat call {call:0.000} ms");
			return (units, tick, call);
		}

		[TestCase(36)]
		[TestCase(200)]
		[TestCase(1000)]
		public void AllSeatsTogetherNeverUseMoreThanTheTickBudgetWhateverTheMapSize(int zones)
		{
			var r = Run(zones);
			Assert.That(r.Units, Is.GreaterThan(0), "the worst case does work");
			Assert.That(r.Units, Is.LessThanOrEqualTo(PerTick), "the budget is one pool for the whole table, not per seat");
		}

		// Wall-clock gates do not belong in the normal suite (a busy host fails them without a defect): run by name before arming or a change
		// of the lane work, --filter "FullyQualifiedName~At36ZonesAllSeats|FullyQualifiedName~NoSingleSeatCall" (a filter on the class alone skips them).
		[Test]
		[Explicit("wall-clock gate: run by name on a quiet host")]
		[NonParallelizable]
		public void At36ZonesAllSeatsInOneTickStayUnderOneMillisecond()
		{
			var r = Best(36);
			Assert.That(r.TickMs, Is.LessThan(1.0), "gate: the lane work of all seats in one tick, 36 zones");
			Assert.That(r.CallMs, Is.LessThan(5.0));
		}

		[TestCase(200)]
		[TestCase(1000)]
		[Explicit("wall-clock gate: run by name on a quiet host")]
		[NonParallelizable]
		public void NoSingleSeatCallReachesFiveMilliseconds(int zones)
		{
			var r = Best(zones);
			Assert.That(r.CallMs, Is.LessThan(5.0), "gate: no single lane-work call of 5 ms or more");

			// The work is bounded by units, not by the map: the whole tick stays in the same range as at 36 zones.
			Assert.That(r.TickMs, Is.LessThan(5.0));
		}
	}
}
