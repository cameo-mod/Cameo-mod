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
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// GARRISON-ALL (USER 12-09 via the Orchestrator: garrison all civilian buildings, the strategically most valuable first, eventually every one, cover as much area as possible,
	// learn to assert map control). Design: pending/GARRISON_ALL_DESIGN_02.md. Owner: Sonnet. This file = slice 1, the value order (row gc_all_01).
	public partial class GarrisonContestBotModuleInfo
	{
		[Desc("GARRISON-ALL (release switch; the DEV row is gc_all_01): neutral garrisonables are claimed in order of one learned value = flank + middle + tech nearness + coverage gain,",
			"and the claim cap is GarrisonAllMaxClaims, so eventually every house is garrisoned. Nothing is removed from the candidate list. Off = the order of GarrisonFlank / nearest-first as before.")]
		public readonly bool GarrisonAll = false;

		[Desc("GARRISON-ALL prior, learned (ga.w_flank): weight of the crawl-axis flank part (0 without a crawl target). Range 0-1000.")]
		public readonly int GarrisonAllWeightFlank = 400;

		[Desc("GARRISON-ALL prior, learned (ga.w_middle): weight of closeness to the midpoint between the own start and the nearest enemy start. Range 0-1000.")]
		public readonly int GarrisonAllWeightMiddle = 200;

		[Desc("GARRISON-ALL prior, learned (ga.w_tech): weight of closeness to a tech building. Range 0-1000.")]
		public readonly int GarrisonAllWeightTech = 150;

		[Desc("GARRISON-ALL prior, learned (ga.w_cover): weight of the coverage gain (the part of the house's circle no own building or claim reaches yet). Range 0-1000.")]
		public readonly int GarrisonAllWeightCover = 250;

		[Desc("GARRISON-ALL prior, learned (ga.cover_radius_cells): radius of the coverage circle of a garrisoned house. Range 4-16.")]
		public readonly int GarrisonAllCoverRadiusCells = 9;

		[Desc("GARRISON-ALL prior, learned (ga.tech_reach_cells): distance from a tech building at which the tech part falls to 0. Range 6-40.")]
		public readonly int GarrisonAllTechReachCells = 20;

		[Desc("GARRISON-ALL prior, learned (ga.max_claims): claims at once while the row is on (replaces MaxConcurrentClaims). Range 1-12.")]
		public readonly int GarrisonAllMaxClaims = 6;
	}

	public partial class GarrisonContestBotModule
	{
		const string AllWeightFlankKnob = "ga.w_flank";
		const string AllWeightMiddleKnob = "ga.w_middle";
		const string AllWeightTechKnob = "ga.w_tech";
		const string AllWeightCoverKnob = "ga.w_cover";
		const string AllCoverRadiusKnob = "ga.cover_radius_cells";
		const string AllTechReachKnob = "ga.tech_reach_cells";
		const string AllMaxClaimsKnob = "ga.max_claims";
		const int CoverCap = 256;

		AblationLatch ablateAll; // GARRISON-ALL row gc_all_01 (DEV provider only; release = on)
		readonly int[] coverX = new int[CoverCap];
		readonly int[] coverY = new int[CoverCap];
		// The covers within 2 x radius of one candidate (the only ones that can reach any of its lattice points): a scratch list, reused, so the lattice never scans every cover.
		readonly int[] nearX = new int[CoverCap];
		readonly int[] nearY = new int[CoverCap];
		int scanAllCandidates;
		int scanAllCovers;
		readonly List<CPos> techCells = new();
		HashSet<string> techTypes;

		bool AllOn => Info.GarrisonAll && !ablateAll.Off(player, AblationIds.GarrisonAll);

		// F3 (S12 row C5): with GARRISON-ALL on there is no global spare-infantry floor: the claim takes what is capable (one infantry and one useful house is a claim). Row off: the old floor.
		int SpareFloor() => AllOn ? 0 : Info.MinimumSpareInfantry;

		int AllKnob(string key, int prior, int min, int max)
		{
			FlankSearchProviders();
			return FlankKnob(key, prior, min, max);
		}

		// Claims at once: the learned GarrisonAll cap while the row is on, else MaxConcurrentClaims as before.
		int MaxClaims() => AllOn ? AllKnob(AllMaxClaimsKnob, Info.GarrisonAllMaxClaims, 1, 12) : Info.MaxConcurrentClaims;

		// Tech building types: the capture priority list the engineer / capture modules already carry (ai.yaml), no second list.
		HashSet<string> TechTypes()
		{
			if (techTypes != null)
				return techTypes;

			techTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var infos = player.PlayerActor.Info;
			foreach (var e in infos.TraitInfos<EngineerBotModuleInfo>())
				techTypes.UnionWith(e.PriorityCapturableActorTypes);

			if (techTypes.Count == 0)
				foreach (var c in infos.TraitInfos<CaptureManagerBotModuleCAInfo>())
					techTypes.UnionWith(c.PriorityCapturableActorTypes);

			return techTypes;
		}

		// The remembered or seen tech buildings of the seat (frozen records: tech locations are always visible to a human, USER 12-09); no enemy state is read.
		void CollectTech(CPos anchor)
		{
			techCells.Clear();
			var types = TechTypes();
			var layer = player.FrozenActorLayer;
			if (types.Count == 0 || layer == null)
				return;

			foreach (var fa in layer.FrozenActorsInCircle(world, world.Map.CenterOfCell(anchor), WDist.FromCells(Info.ContestRadiusCells), false))
				if (fa.Info != null && types.Contains(fa.Info.Name) && fa.Owner != null && fa.Owner.RelationshipWith(player) != PlayerRelationship.Ally && fa.Owner != player)
					techCells.Add(world.Map.CellContaining(fa.CenterPosition));
		}

		// Own buildings (garrisoned civilian houses are own buildings after the owner change) and the claims in flight: what already covers ground.
		int CollectCovers()
		{
			var n = 0;
			foreach (var b in world.ActorsHavingTrait<Building>())
			{
				if (b.Owner != player || !b.IsInWorld || b.IsDead)
					continue;

				if (n >= CoverCap)
					break;

				coverX[n] = b.Location.X;
				coverY[n] = b.Location.Y;
				n++;
			}

			foreach (var cell in claimCells.Values)
			{
				if (n >= CoverCap)
					break;

				coverX[n] = cell.X;
				coverY[n] = cell.Y;
				n++;
			}

			return n;
		}

		// The midpoint between the own start and the nearest enemy start (lobby facts, as the stalemate and retreat modules use them) and half the distance between them.
		bool Middle(out CPos mid, out int halfSpan)
		{
			mid = default;
			halfSpan = 0;
			var own = player.HomeLocation;
			var best = long.MaxValue;
			var found = false;
			foreach (var p in world.Players)
			{
				if (p.NonCombatant || p.WinState == WinState.Lost || player.RelationshipWith(p) != PlayerRelationship.Enemy)
					continue;

				var d = (p.HomeLocation - own).LengthSquared;
				if (d < best)
				{
					best = d;
					mid = new CPos((own.X + p.HomeLocation.X) / 2, (own.Y + p.HomeLocation.Y) / 2);
					found = true;
				}
			}

			if (found)
				halfSpan = GarrisonFlankRules.ISqrt(best) / 2;

			return found;
		}

		// Row off: nothing is scored and the caller keeps the flank / nearest-first order. Row on: every candidate gets its four parts and the learned-weight value.
		bool ScoreAll(List<ContestCandidate> list, CPos anchor)
		{
			if (!AllOn || list.Count == 0)
				return false;

			var wFlank = AllKnob(AllWeightFlankKnob, Info.GarrisonAllWeightFlank, 0, 1000);
			var wMiddle = AllKnob(AllWeightMiddleKnob, Info.GarrisonAllWeightMiddle, 0, 1000);
			var wTech = AllKnob(AllWeightTechKnob, Info.GarrisonAllWeightTech, 0, 1000);
			var wCover = AllKnob(AllWeightCoverKnob, Info.GarrisonAllWeightCover, 0, 1000);
			var radius = AllKnob(AllCoverRadiusKnob, Info.GarrisonAllCoverRadiusCells, 4, 16);
			var techReach = AllKnob(AllTechReachKnob, Info.GarrisonAllTechReachCells, 6, 40);
			var covers = CollectCovers();
			CollectTech(anchor);
			var hasMiddle = Middle(out var mid, out var midHalf);
			foreach (var c in list)
			{
				c.PmFlank = GarrisonAllRules.FlankPermille(c.FlankScore, c.MaxWeight);
			scanAllCandidates = list.Count;
			scanAllCovers = covers;
				c.PmMiddle = hasMiddle ? GarrisonAllRules.Triangular(GarrisonFlankRules.ISqrt((c.Cell - mid).LengthSquared), midHalf) : 0;
				var nearestTech = int.MaxValue;
				foreach (var t in techCells)
					nearestTech = Math.Min(nearestTech, GarrisonFlankRules.ISqrt((c.Cell - t).LengthSquared));

				c.PmTech = nearestTech == int.MaxValue ? 0 : GarrisonAllRules.Triangular(nearestTech, techReach);
				// F2: only the covers within 2 x radius on both axes can reach a lattice point (every point is within radius of the cell), so the result is the same as over all covers.
				var near = 0;
				for (var k = 0; k < covers; k++)
				{
					if (Math.Abs(coverX[k] - c.Cell.X) > 2 * radius || Math.Abs(coverY[k] - c.Cell.Y) > 2 * radius)
						continue;

					nearX[near] = coverX[k];
					nearY[near] = coverY[k];
					near++;
				}

				c.PmCover = GarrisonAllRules.CoverageGain(c.Cell.X, c.Cell.Y, radius, nearX, nearY, near);
				c.AllValue = GarrisonAllRules.Value(wFlank, c.PmFlank, wMiddle, c.PmMiddle, wTech, c.PmTech, wCover, c.PmCover);
			}

			return true;
		}
	}
}
