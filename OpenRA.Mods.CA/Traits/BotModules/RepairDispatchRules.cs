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

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	// REPAIR-USE-01 (B_04): the pure rules RepairDispatch is built on. No engine types, so each rule is tested without actors.

	public static class RepairEta
	{
		public const int Never = int.MaxValue / 2;

		// Ticks to cover a distance (world units) at a speed (world units per tick). A unit that cannot move never arrives.
		public static int Ticks(int distance, int speed)
		{
			if (speed <= 0)
				return Never;

			return distance <= 0 ? 0 : (int)Math.Min(Never, ((long)distance + speed - 1) / speed);
		}
	}

	// Why a unit leaves the queue. None = it stays.
	public enum RepairRelease { None, Repaired, Gone, Preempted, Hit, Stale, Rejoin, Stalled }

	public enum RepairExitAction { Release, Stop, MoveAway, Reroute }

	public static class RepairExitRule
	{
		// What happens to a unit that left the ledger. A unit that was hit always moves: it is never stopped.
		// None means the depot was lost while the unit was queued, so it is routed again.
		public static RepairExitAction For(RepairRelease reason, bool hit)
		{
			switch (reason)
			{
				case RepairRelease.Repaired:
				case RepairRelease.Gone:
				case RepairRelease.Preempted:
					return RepairExitAction.Release;
				case RepairRelease.Hit:
					return RepairExitAction.MoveAway;
				case RepairRelease.None:
					return hit ? RepairExitAction.MoveAway : RepairExitAction.Reroute;
				default:
					return hit ? RepairExitAction.MoveAway : RepairExitAction.Stop;
			}
		}

		public static RepairUnitState StateOf(RepairRelease reason)
		{
			switch (reason)
			{
				case RepairRelease.None:
					return RepairUnitState.Active;
				case RepairRelease.Repaired:
					return RepairUnitState.Repaired;
				case RepairRelease.Gone:
					return RepairUnitState.Gone;
				default:
					return RepairUnitState.Cancelled;
			}
		}

		// A hit unit goes on to the depot only when the depot serves and the unit is still outside its waiting area. Otherwise home.
		public static bool TowardDepot(bool depotUsable, int gapToDepot) => depotUsable && gapToDepot > RepairWaitSpot.LastRing;
	}

	// The order a unit gets at its depot follows the trait: "RepairNear" for RepairableNear, "Repair" for Repairable and aircraft.
	public static class RepairOrderRule
	{
		public static string NameFor(bool nearBuilding) => nearBuilding ? "RepairNear" : "Repair";
	}

	// A depot serves a unit while it is present, alive, in the world and allied to the unit's owner.
	public static class RepairDepotRule
	{
		public static bool Usable(bool present, bool dead, bool inWorld, bool allied) => present && !dead && inWorld && allied;
	}

	// On the pad = inside the engine's resupply distance (Repairable.ResolveOrder: 512 world units).
	public static class RepairPad
	{
		public const long Radius = 512;

		public static bool OnPad(long horizontalDistanceSquared) => horizontalDistanceSquared <= Radius * Radius;
	}

	// A pad holder that has not come closer for StallTicks gives the pad to the next unit. Fixed safety timer (settled).
	public static class RepairStall
	{
		public const int StallTicks = 150;

		public static bool Stalled(int lastProgressTick, int tick) => tick - lastProgressTick >= StallTicks;
	}

	// repair.squad_away_percent: the share of a squad that may be away for repair at once, at least one unit.
	// squadSize counts the units in the squad plus the ones already away.
	public static class RepairSquadShare
	{
		public static int Allowed(int squadSize, int percent) => Math.Max(1, (int)((long)squadSize * percent / 100));

		public static int Left(int inSquad, int away, int percent) => Math.Max(0, Allowed(inSquad + away, percent) - away);
	}

	// repair.squad_health_percent: a squad gives a member up only at or below this percent of its max health.
	public static class RepairThreshold
	{
		public static bool Reached(int hp, int maxHp, int percent) => maxHp > 0 && hp * 100L <= (long)maxHp * percent;
	}

	// Takes one unit out of its ledger at once, holder or waiter. The others stay as they are, and a second call finds nothing.
	// It is one pass over stored values (RepairDepotLedger.Step); no pad limit applies here and no cooldown is given.
	public static class RepairLedgerExit
	{
		public static bool Take(RepairDepotLedger ledger, uint unit, int tick)
		{
			if (!ledger.Contains(unit))
				return false;

			ledger.Step(tick, int.MaxValue, 0, e => e.UnitId == unit ? RepairUnitState.Cancelled : RepairUnitState.Active);
			return true;
		}
	}

	// A per-tick budget: Take succeeds while the tick has units left, and it refills on the next tick.
	public sealed class RepairTickBudget
	{
		readonly int perTick;
		int budgetTick = int.MinValue;
		int left;

		public RepairTickBudget(int perTick)
		{
			this.perTick = perTick;
		}

		public bool Has(int tick) => tick != budgetTick ? perTick > 0 : left > 0;

		public bool Take(int tick)
		{
			if (!Has(tick))
				return false;

			if (tick != budgetTick)
			{
				budgetTick = tick;
				left = perTick;
			}

			left--;
			return true;
		}
	}

	// Units that wait for one piece of work, in order. A lost depot hands its whole list over as one batch, so the hand-over
	// itself costs the same for 5 units and for 500; the units are then worked off one by one inside the tick budget.
	public sealed class RepairBacklog
	{
		readonly Queue<List<uint>> batches = new();
		readonly HashSet<uint> once = new();
		int next;

		public int Count { get; private set; }

		public void Add(uint unit) => AddBatch([unit]);

		// Adds a unit that is not already waiting here through AddOnce.
		public void AddOnce(uint unit)
		{
			if (once.Add(unit))
				Add(unit);
		}

		public void AddBatch(List<uint> units)
		{
			if (units.Count == 0)
				return;

			batches.Enqueue(units);
			Count += units.Count;
		}

		// Works while the budget lasts. The budget is paid before a unit is taken out, so a unit is never taken and then dropped.
		public int Run(RepairTickBudget budget, int tick, Action<uint> act)
		{
			var done = 0;
			while (Count > 0 && budget.Take(tick))
			{
				var batch = batches.Peek();
				var unit = batch[next++];
				Count--;
				if (next == batch.Count)
				{
					batches.Dequeue();
					next = 0;
				}

				once.Remove(unit);
				act(unit);
				done++;
			}

			return done;
		}
	}

	// The cells a depot covers (inclusive corners).
	public readonly record struct RepairRect(int Left, int Top, int Right, int Bottom)
	{
		// Chebyshev distance from a cell to the rectangle; 0 = inside.
		public int Gap(int x, int y) =>
			Math.Max(Math.Max(Math.Max(Left - x, x - Right), Math.Max(Top - y, y - Bottom)), 0);
	}

	// The places where a waiter may stand, as a numbered list for any depot size. Nothing is stored: number -> cell is arithmetic,
	// so a search can stop at any number and go on from it later.
	// Kept clear: the ring of cells next to the depot, and every cell in line with it (the four straight ways in and out). The
	// places are therefore the four corner areas, rings FirstRing to LastRing. The two corners nearest to home come first.
	public static class RepairWaitSpot
	{
		public const int FirstRing = 2;
		public const int LastRing = 13;

		// Ring d has 2d - 1 cells per corner, so rings 2 to 13 have 13 * 13 - 1.
		public const int PerCorner = LastRing * LastRing - 1;
		public const int Count = 4 * PerCorner;

		public static (int X, int Y) CellAt(RepairRect depot, int homeX, int homeY, int number)
		{
			var pair = number / (2 * PerCorner);
			var inPair = number % (2 * PerCorner);
			var corner = Corner(depot, homeX, homeY, 2 * pair + inPair % 2);

			var step = inPair / 2;
			var ring = FirstRing;
			while (step >= 2 * ring - 1)
			{
				step -= 2 * ring - 1;
				ring++;
			}

			// The ring's cells in one corner: first down its side, then along its end.
			var dx = step < ring ? ring : step - ring + 1;
			var dy = step < ring ? step + 1 : ring;
			return (
				(corner & 1) == 0 ? depot.Left - dx : depot.Right + dx,
				(corner & 2) == 0 ? depot.Top - dy : depot.Bottom + dy);
		}

		// The corner (bit 0 = right, bit 1 = bottom) at this place in the order nearest-to-home first; ties: the lower corner number.
		static int Corner(RepairRect depot, int homeX, int homeY, int place)
		{
			for (var corner = 0; corner < 4; corner++)
			{
				var mine = Distance(depot, homeX, homeY, corner);
				var before = 0;
				for (var other = 0; other < 4; other++)
				{
					var theirs = Distance(depot, homeX, homeY, other);
					if (theirs < mine || (theirs == mine && other < corner))
						before++;
				}

				if (before == place)
					return corner;
			}

			return place;
		}

		static long Distance(RepairRect depot, int homeX, int homeY, int corner)
		{
			long dx = ((corner & 1) == 0 ? depot.Left : depot.Right) - homeX;
			long dy = ((corner & 2) == 0 ? depot.Top : depot.Bottom) - homeY;
			return dx * dx + dy * dy;
		}
	}
}
