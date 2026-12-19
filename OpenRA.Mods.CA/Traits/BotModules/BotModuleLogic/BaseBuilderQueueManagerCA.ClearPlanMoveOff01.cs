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
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// CLEAR-PLAN-CELLS-01 1b part 2a (USER 12-18: a planned footprint blocked only by OWN friendly units is cleared, never re-planned; Orchestrator rulings 12-19, items 1-3 and 5).
	// A held plan cell keeps its place: the search does not move on, the own units on it are ordered off, and the wait is bounded by clear_plan.wait_ticks. A timed-out cell
	// takes the next-best cell. Allied units (part 2b) keep today's path. Row clear_plan_move_off_01; off = the planner as it was.
	partial class BaseBuilderQueueManagerCA
	{
		// Fixed performance budgets (not learned): Move orders per tick, reachability checks per off-cell search, the search radius around the unit, the lease length.
		public const int ClearPlanOrdersPerTick = 4;
		public const int ClearPlanPathChecks = 8;
		public const int ClearPlanRing = 6;
		public const int ClearPlanLeaseTicks = 60;

		// The learned wait is clamped to these bounds (the safety floor and the ceiling).
		public const int ClearPlanWaitMin = 30;
		public const int ClearPlanWaitMax = 900;

		AblationLatch ablateClearPlan;
		CPos? clearPlanCell;
		int clearPlanSince;
		readonly HashSet<CPos> clearPlanExpired = new HashSet<CPos>();
		static readonly CVec[] ClearPlanOffOffsets = (from y in Enumerable.Range(-ClearPlanRing, 2 * ClearPlanRing + 1)
			from x in Enumerable.Range(-ClearPlanRing, 2 * ClearPlanRing + 1)
			orderby x * x + y * y, y, x
			select new CVec(x, y)).ToArray();

		readonly CVec[] clearPlanOffOffsets = ClearPlanOffOffsets;
		readonly HashSet<CPos> clearPlanKeepOut = new HashSet<CPos>();
		int clearPlanOrderTick = -1;
		int clearPlanOrders;
		// The bot that ticks this manager: set at the top of Tick and read by the Move order path. ClearPlanHold refuses while it is null (before the first Tick).
		IBot clearPlanBot;
		// Set around the crawl probe's search (CrawlProbe): a probe has no side effects, so the hold refuses (today's path) while this is set.
		bool clearPlanProbing;

		bool ClearPlanOn => baseBuilder.ClearPlanMoveOffArmed && !ablateClearPlan.Off(player, AblationIds.ClearPlanMoveOff01);

		// The placement attempt ended in a legal cell: the wait and the timed-out cells start afresh for the next attempt.
		void ClearPlanReset()
		{
			clearPlanCell = null;
			clearPlanExpired.Clear();
		}

		// Asked by the crawl search for a cell it refuses on a dynamic refusal. True = hold the cell (the plan stays on it, the search does not move on); false = today's path.
		bool ClearPlanHold(CPos cell, IEnumerable<CPos> footprint)
		{
			if (!ClearPlanOn || clearPlanBot == null || clearPlanProbing || clearPlanExpired.Contains(cell))
				return false;

			var tiles = footprint.ToList();
			var blockers = PlanCellOccupant.BlockersAt(world, tiles);
			if (!PlanCellOccupant.OnlyOwnMovable(player, blockers))
				return false;

			var tick = world.WorldTick;
			if (clearPlanCell != cell)
			{
				clearPlanCell = cell;
				clearPlanSince = tick;
			}

			var wait = Math.Clamp(baseBuilder.Info.ClearPlanWaitTicks, ClearPlanWaitMin, ClearPlanWaitMax);
			if (tick - clearPlanSince >= wait)
			{
				// the bound is spent: this cell is given up for the attempt and the search takes the next-best cell (no endless hold)
				clearPlanExpired.Add(cell);
				clearPlanCell = null;
				ClearPlanLog("timeout", cell, blockers.Count);
				return false;
			}

			ClearPlanMoveOff(cell, tiles, blockers);
			return true;
		}

		// One Move per idle unit that still stands on the footprint. Each unit is claimed first (the M2-e door, purpose Mission); a refused claim is skipped.
		void ClearPlanMoveOff(CPos cell, List<CPos> tiles, List<Actor> blockers)
		{
			if (clearPlanOrderTick != world.WorldTick)
			{
				clearPlanOrderTick = world.WorldTick;
				clearPlanOrders = 0;
			}

			var keepOut = clearPlanKeepOut;
			keepOut.Clear();
			foreach (var t in tiles)
				for (var dy = -1; dy <= 1; dy++)
					for (var dx = -1; dx <= 1; dx++)
						keepOut.Add(new CPos(t.X + dx, t.Y + dy));

			var planned = baseBuilder.RefineryLawProvider()?.CrawlPlannedFootprintCells;
			var leases = BotUnitLeases.Of(player);
			foreach (var unit in blockers)
			{
				if (clearPlanOrders >= ClearPlanOrdersPerTick)
					break;

				if (unit.IsDead || !unit.IsInWorld || !unit.IsIdle || !tiles.Contains(unit.Location))
					continue;

				var mobile = unit.TraitOrDefault<Mobile>();
				if (mobile == null)
					continue;

				var off = ClearPlanOffCell(unit, mobile, keepOut, planned);
				if (off == null || !BotUnitLeases.TryClaim(leases, unit, nameof(BaseBuilderQueueManagerCA), BotLeasePurpose.Mission, ClearPlanLeaseTicks))
				{
					ClearPlanLog("refused", cell, blockers.Count);
					continue;
				}

				clearPlanBot.QueueOrder(new Order("Move", unit, Target.FromCell(world, off.Value), false));
				clearPlanOrders++;
				ClearPlanLog("move_off", cell, blockers.Count);
			}
		}

		// The nearest free, passable, reachable cell outside the held margin and planned crawl footprints. Ties break by row, then column (deterministic).
		// The reachability check is bounded by ClearPlanPathChecks per search.
		CPos? ClearPlanOffCell(Actor unit, Mobile mobile, HashSet<CPos> keepOut, IReadOnlySet<CPos> planned)
		{
			var from = unit.Location;
			var influence = world.WorldActor.TraitOrDefault<BuildingInfluence>();
			var checks = 0;
			foreach (var offset in clearPlanOffOffsets)
			{
				var c = new CPos(from.X + offset.X, from.Y + offset.Y);
				if (!world.Map.Contains(c) || keepOut.Contains(c) || planned?.Contains(c) == true)
					continue;

				if (!mobile.CanEnterCell(c) || world.ActorMap.GetActorsAt(c).Any() || (influence != null && influence.GetBuildingsAt(c).Any()))
					continue;

				if (checks++ >= ClearPlanPathChecks)
					break;

				if (mobile.PathFinder.PathExistsForLocomotor(mobile.Locomotor, from, c))
					return c;
			}

			return null;
		}

		// DEV rows only (the decision log is off in release): move_off issued, refused, or the wait timed out. Read-only; no decision reads it.
		void ClearPlanLog(string decision, CPos cell, int blockers)
		{
#if CAMEO_DEV_LOGGING
			var hub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub?.Decisions.Enabled != true)
				return;

			hub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, CrawlDecisionLog.Module)
				.Str("decision", "clear_plan_" + decision)
				.Str("owner", player.InternalName)
				.Int("cell_x", cell.X)
				.Int("cell_y", cell.Y)
				.Int("blockers", blockers));
#endif
		}
	}
}
