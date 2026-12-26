#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class EngineerBotModuleInfo
	{
		[Desc("ENGINEER-SEARCH-COST-01 (row engineer_search_cost_01): three shortcuts with the same answers. A capture route search that would only repeat",
			"the over-budget search of the same engineer in the same tick is not run again; the danger of a cell is summed over the enemies that count for",
			"this engineer, listed once per tick; the drop scan's threat test skips threats too far away to reach any sample. False = as before.")]
		public readonly bool SearchCost = false;
	}

	/// <summary>
	/// ENGINEER-SEARCH-COST-01, pure and testable without a world. The safe-route search has no heuristic: from one source it spreads in the order of the
	/// path cost, and the target matters only through its goal cells and its free approach zone. An over-budget search therefore ends the same way for
	/// every other target whose goal cells and approach zone change nothing on the cells it priced. Valid for one engineer, one source and one tick.
	/// </summary>
	public sealed class EngineerFloodMemo
	{
		readonly List<(CPos Cell, int Cost)> priced = [];
		int tick = -1;
		uint capturer;
		CPos origin;
		CPos target;
		int approachCells;
		int limit;
		bool overran;

		/// <summary>Starts the record of a real search. <paramref name="approach"/> is the radius of the free approach zone, negative = no such zone.</summary>
		public void Begin(int now, uint capturerId, CPos from, CPos to, int approach, int cellLimit)
		{
			priced.Clear();
			overran = false;
			tick = now;
			capturer = capturerId;
			origin = from;
			target = to;
			approachCells = approach;
			limit = cellLimit;
		}

		/// <summary>One cell priced for the first time in the running search.</summary>
		public void Note(CPos cell, int cost) => priced.Add((cell, cost));

		/// <summary>Only an over-budget search is kept: a found route or an exhausted map says something about its own target.</summary>
		public void End(bool overBudget)
		{
			overran = overBudget;
			if (!overBudget)
				priced.Clear();
		}

		/// <summary>True = a search to this target would price the same cells at the same cost, meet no goal cell and end over budget too.</summary>
		public bool Repeats(int now, uint capturerId, CPos from, CPos to, int approach, int cellLimit, HashSet<CPos> goals)
		{
			if (!overran || now != tick || capturerId != capturer || from != origin || approach != approachCells || cellLimit != limit || goals.Contains(from))
				return false;

			foreach (var (cell, cost) in priced)
			{
				if (goals.Contains(cell))
					return false;

				// In the new zone the cell is free, so its recorded cost must be 0. In the old zone only, it was free and its danger was never read.
				if (approach >= 0)
				{
					if (EngineerBotModule.InApproach(cell, to, approach))
					{
						if (cost != 0)
							return false;
					}
					else if (EngineerBotModule.InApproach(cell, target, approach))
						return false;
				}
			}

			return true;
		}
	}

	public partial class EngineerBotModule
	{
		bool SearchCostOn => Info.SearchCost;

		readonly EngineerFloodMemo floodMemo = new();

		// The armed enemies that count for one engineer, taken from the per-tick list: own and allied units are left out once, not at every cell.
		readonly EngineerDangerIndex<(Actor Unit, OpenRA.Player Judged)> dangerCounted = new();
		int dangerCountedTick = -1;
		uint dangerCountedBy;

		static readonly Func<(Actor Unit, OpenRA.Player Judged), Actor, bool> DangerListed = static (_, _) => true;

		EngineerDangerIndex<(Actor Unit, OpenRA.Player Judged)> DangerCountedNow(Actor capturer)
		{
			if (dangerCountedTick == world.WorldTick && dangerCountedBy == capturer.ActorID)
				return dangerCounted;

			dangerCountedTick = world.WorldTick;
			dangerCountedBy = capturer.ActorID;
			dangerCounted.Reset(Info.EnemyAvoidanceRadius.Length);
			DangerIndexNow().CopyTo(dangerCounted, capturer, DangerCounts);
			return dangerCounted;
		}

		// The drop scan's prefilter: the same answer as Assess(...).ThreatValue == 0 with no route samples.
		bool DropThreatFree(Actor target)
		{
			var free = AreaMemory.ThreatFree(target.Location, AvoidanceCells);
#if CAMEO_DEV_LOGGING
			DropThreatParityDev(target, free);
#endif
			return free;
		}

#if CAMEO_DEV_LOGGING
		int floodSaved;
		int floodChecks;
		int floodMismatches;
		int dropThreatAsked;
		int dropThreatChecks;
		int dropThreatMismatches;

		/// <summary>DEV only, never an input: every 16th search left out is run after all, outside the module's clock, and must end over budget.</summary>
		void FloodParityDev(Actor capturer, Mobile mobile, CPos origin, HashSet<CPos> ring, Func<CPos, int> cost, int limit, Actor target)
		{
			if (floodSaved++ % 16 != 0)
				return;

			using var check = OpenRA.Mods.CA.DevCheckClock.Check();
			var result = new SafeRouteCA().RunSearch(new SafeRouteCA.Request(world.WorldTick, "flood_check", 0, null, limit, cost,
				priced => mobile.PathFinder.FindPathToTargetCellByPredicate(capturer, [origin], ring.Contains, BlockedByActor.Stationary, priced),
				CountDistinct: true));

			floodChecks++;
			var bad = result.Status != SafeRouteCA.Status.Overrun;
			if (bad)
				floodMismatches++;

			if (((bad && floodMismatches <= 50) || floodChecks == 1 || floodChecks % 32 == 0) && CameoTelemetry.Enabled(world))
				Log.Write("debug", $"ENG-FLOOD-REPEAT-01 seat={player.InternalName} tick={world.WorldTick} result={(bad ? "MISMATCH" : "ok")} status={result.Status} target_id={target.ActorID} saved={floodSaved} checks={floodChecks} mismatches={floodMismatches}");
		}

		/// <summary>DEV only, never an input: every 32nd threat test is answered by the full area check as well.</summary>
		void DropThreatParityDev(Actor target, bool free)
		{
			if (dropThreatAsked++ % 32 != 0)
				return;

			using var check = OpenRA.Mods.CA.DevCheckClock.Check();
			var full = AreaMemory.Assess(target.Location, AvoidanceCells, [], null, world.WorldTick, Info.DropFreshTicks).ThreatValue == 0;
			dropThreatChecks++;
			var bad = full != free;
			if (bad)
				dropThreatMismatches++;

			if (((bad && dropThreatMismatches <= 50) || dropThreatChecks == 1 || dropThreatChecks % 64 == 0) && CameoTelemetry.Enabled(world))
				Log.Write("debug", $"ENG-DROP-THREAT-01 seat={player.InternalName} tick={world.WorldTick} result={(bad ? "MISMATCH" : "ok")} free={free} full={full} target_id={target.ActorID} asked={dropThreatAsked} checks={dropThreatChecks} mismatches={dropThreatMismatches}");
		}
#endif
	}
}
