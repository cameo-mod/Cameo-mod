#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

// SLAVE-MINER-FIELD-01 (row slave_miner_field_01; USER: more slave miners, next to resources, no wandering; USER MCV rule: one goal, no flip-flop).
// A mobile refinery (a manager McvTypes vehicle that is not a construction MCV and deploys into a refinery: RoleOf = FieldRefinery; no actor name list) does not take the MCV field rules.
// 1. Field: the nearest safe field with resources that no own or allied refinery serves, by path length; the own half of the map first.
// 2. Deploy cell: the legal footprint nearest to the field's resource cells, then the one with the most resource cells in reach. The answer is DeployHere, so the manager
//    deploys on exactly that cell and its construction-yard search (it keeps CRmodeTryMaintainRange = 8 cells from the target) is not used.
// 3. The goal is held until the field is unsafe, empty or served, or the miner cannot deploy on it; the next choice is again the nearest from where the miner then stands.
// 4. A deployed miner with no resource cell in reach packs up when such a field exists.
// Resources are read through FallbackResourceLayer (the team's ore belief while row fog_resource_sites is armed), threat through the team's memory.
// It orders one thing itself: DeployTransform on an own deployed miner (step 4). Off = everything as before.
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule
	{
		/// <summary>The pure rules of SLAVE-MINER-FIELD-01, free of world state.</summary>
		public static class SlaveMinerSite
		{
			/// <summary>One deploy cell: Distance = cells from the footprint to the nearest resource cell (1 = touching), InReach = resource cells within reach of the footprint.</summary>
			public readonly record struct Site(CPos Cell, int Distance, int InReach);

			/// <summary>Cells (the larger of the two axis distances) from the footprint at cell to one resource cell.</summary>
			public static int Gap(IReadOnlyList<CVec> footprint, CPos cell, CPos resource)
			{
				var best = int.MaxValue;
				for (var i = 0; i < footprint.Count; i++)
					best = Math.Min(best, Math.Max(Math.Abs(cell.X + footprint[i].X - resource.X), Math.Abs(cell.Y + footprint[i].Y - resource.Y)));

				return best;
			}

			/// <summary>Every cell within radius of centre whose footprint has a resource cell within reach, best first: nearest to resources, then most in reach,
			/// then nearest to from, then by cell. Legality is the caller's test.</summary>
			public static List<Site> Rank(CPos centre, int radius, int reach, IReadOnlyCollection<CPos> ore, IReadOnlyList<CVec> footprint, CPos from)
			{
				var sites = new List<Site>();
				if (ore.Count == 0 || footprint.Count == 0 || radius < 0 || reach < 1)
					return sites;

				var minX = footprint.Min(f => f.X);
				var maxX = footprint.Max(f => f.X);
				var minY = footprint.Min(f => f.Y);
				var maxY = footprint.Max(f => f.Y);
				var left = centre.X - radius + minX - reach;
				var top = centre.Y - radius + minY - reach;
				var width = 2 * radius + 1 + maxX - minX + 2 * reach;
				var height = 2 * radius + 1 + maxY - minY + 2 * reach;

				// Prefix sums of the resource cells, so every box below costs four reads.
				var stride = width + 1;
				var sum = new int[stride * (height + 1)];
				foreach (var o in ore)
				{
					var x = o.X - left;
					var y = o.Y - top;
					if (x >= 0 && x < width && y >= 0 && y < height)
						sum[(y + 1) * stride + x + 1]++;
				}

				for (var y = 1; y <= height; y++)
					for (var x = 1; x <= width; x++)
						sum[y * stride + x] += sum[y * stride + x - 1] + sum[(y - 1) * stride + x] - sum[(y - 1) * stride + x - 1];

				int Count(int x0, int y0, int x1, int y1) =>
					sum[(y1 + 1) * stride + x1 + 1] - sum[y0 * stride + x1 + 1] - sum[(y1 + 1) * stride + x0] + sum[y0 * stride + x0];

				for (var cy = centre.Y - radius; cy <= centre.Y + radius; cy++)
				{
					for (var cx = centre.X - radius; cx <= centre.X + radius; cx++)
					{
						var inReach = Count(cx + minX - reach - left, cy + minY - reach - top, cx + maxX + reach - left, cy + maxY + reach - top);
						if (inReach == 0)
							continue;

						var distance = -1;
						for (var d = 0; d <= reach && distance < 0; d++)
							foreach (var f in footprint)
								if (Count(cx + f.X - d - left, cy + f.Y - d - top, cx + f.X + d - left, cy + f.Y + d - top) > 0)
								{
									distance = d;
									break;
								}

						if (distance >= 0)
							sites.Add(new Site(new CPos(cx, cy), distance, inReach));
					}
				}

				return sites.OrderBy(s => s.Distance).ThenByDescending(s => s.InReach).ThenBy(s => (s.Cell - from).LengthSquared)
					.ThenBy(s => s.Cell.Y).ThenBy(s => s.Cell.X).ToList();
			}

			/// <summary>The field to take: the lowest tier that has a reachable field; in it the shortest travel among the first `probes` reachable fields in straight-line order.
			/// travel answers null for a field the miner cannot use; after `calls` calls the search ends. -1 = none.</summary>
			public static int Nearest(IReadOnlyList<(int Tier, int StraightSquared)> fields, Func<int, int?> travel, int probes, int calls)
			{
				var best = -1;
				var bestTravel = int.MaxValue;
				var reached = 0;
				foreach (var i in Enumerable.Range(0, fields.Count).OrderBy(k => fields[k].Tier).ThenBy(k => fields[k].StraightSquared).ThenBy(k => k))
				{
					if (calls-- <= 0 || (best >= 0 && (fields[i].Tier > fields[best].Tier || reached >= probes)))
						break;

					if (travel(i) is not int t)
						continue;

					reached++;
					if (t < bestTravel)
					{
						best = i;
						bestTravel = t;
					}
				}

				return best;
			}
		}

		// Budgets, not learned: path searches per field choice, and fields looked at before the choice gives up until the next look.
		const int SlaveMinerPathProbes = 3;
		const int SlaveMinerFieldCalls = 9;

		sealed class MinerGoal
		{
			public int Field;
			public CPos Centre;
			public CPos Cell;
			public int Asks;
		}

		readonly Dictionary<uint, MinerGoal> minerGoals = new();
		readonly Dictionary<uint, int> minerRetryAt = new();
		readonly Dictionary<int, int> minerBlockedUntil = new();
		readonly HashSet<uint> minerSeenDeployed = new();
		IBotPlacementVeto[] minerVetoes;
		int minerNextCheckTick;
		AblationLatch ablateSlaveMiner; // ABLATE-01 hook slave_miner_field_01 (DEV provider only; release = on): off = the MCV rules drive the miner, as before

		bool SlaveMinerOn => Info.SlaveMinerField && !ablateSlaveMiner.Off(player, AblationIds.SlaveMinerField01);

		int SlaveMinerReach => RefineryLearn.Resolve(RefineryKnobs, "slave_miner.reach_cells", Info.SlaveMinerReachCells, 3, 12);

		bool SlaveMinerOwns(Actor mcv) =>
			mcv != null && SlaveMinerOn && resourceMap != null && threatProviders != null && mcv.Info.HasTraitInfo<MobileInfo>() && RoleOf(mcv.Info) == McvRole.FieldRefinery;

		/// <summary>The answer for one mobile refinery: DeployHere on the goal's cell, or nothing (Deferred) while there is no field.</summary>
		BotMcvPlan SlaveMinerAnswer(Actor mcv)
		{
			var mobile = mcv.TraitOrDefault<Mobile>();
			var profile = DeployProfile(mcv);
			if (mobile == null || profile == null)
				return BotMcvPlan.Deferred();

			var (into, building, offset) = profile.Value;
			var footprint = MinerFootprint(building, offset);
			var id = mcv.ActorID;
			var tick = world.WorldTick;
			var safe = McvSafeBegin();
			var reason = "new";

			if (minerGoals.TryGetValue(id, out var goal))
			{
				reason = MinerGoalEnds(mcv, goal, safe);

				// The field stands; only its cell may have become unusable (a building, a unit, the resource grew over it).
				if (reason == null && !MinerCellLegal(goal.Cell, into, building, offset, mcv))
				{
					if (MinerDeployCell(into, building, offset, footprint, goal.Centre, mcv.Location, mobile.Locomotor, mcv) is CPos other)
						goal.Cell = other;
					else
					{
						minerBlockedUntil[goal.Field] = tick + Info.ParkTicks;
						reason = "blocked";
					}
				}

				if (reason != null)
				{
					minerGoals.Remove(id);
					goal = null;
				}
			}

			var travel = -1;
			if (goal == null)
			{
				if ((minerRetryAt.TryGetValue(id, out var retry) && tick < retry) || (goal = ChooseMinerField(mcv, mobile, into, building, offset, footprint, safe, out travel)) == null)
				{
					if (!minerRetryAt.TryGetValue(id, out var next) || tick >= next)
					{
						minerRetryAt[id] = tick + Math.Max(1, Info.SlaveMinerCheckTicks);
						RecordMinerGoal(mcv, -1, mcv.Location, -1, "none", tick);
					}

					// With no field and an armed enemy in view, leave for the base instead of standing beside it.
					if (safe != null && baseCenter.HasValue && McvNearestVisibleThreatCells(mcv, safe.P(nameof(SquadManagerBotModuleCAInfo.AggTeamMcvAbortThreatCells))) >= 0)
						return BotMcvPlan.Retreat(baseCenter.Value);

					return BotMcvPlan.Deferred();
				}

				minerGoals[id] = goal;
				minerRetryAt.Remove(id);
				RecordMinerGoal(mcv, goal.Field, goal.Cell, travel, reason, tick);
			}

			var via = ImmutableArray<CPos>.Empty;
			if (safe != null)
			{
				if (!McvSafeRoute(safe, mcv, goal.Cell, true, out var route) || (McvSingleIssuerArmed && !McvPlanVia(safe, mcv, goal.Cell, route, out via)))
				{
					// No safe route from where the miner stands now: step past this field for one look only, so the next ask tries another and this one comes back.
					minerBlockedUntil[goal.Field] = tick + Math.Max(1, Info.SlaveMinerCheckTicks);
					minerGoals.Remove(id);
					return BotMcvPlan.Deferred();
				}

				// The en-route guard watches the trip; its abort parks goal.Field, which ends the goal at the next ask.
				McvSafeIssue(mcv, goal.Field, route);
			}

			if (mcv.IsIdle)
				RecordMinerMove(mcv.ActorID, mcv.Location, goal.Cell, "goal", tick);

			return BotMcvPlan.DeployHere(goal.Cell, via);
		}

		/// <summary>Why the held goal ends, or null to keep it. An idle miner that was asked more often than McvMaxSiteHandouts without deploying gives the field up.</summary>
		string MinerGoalEnds(Actor mcv, MinerGoal goal, McvSafeContext safe)
		{
			if (MinerFieldBlocked(goal.Field) || (safe != null && McvSafePolicyCA.InZone(goal.Centre, safe.Zones, safe.Now)))
				return "unsafe";

			if (MinerOre(goal.Centre, Info.SlaveMinerSiteRadiusCells).Count == 0)
				return "empty";

			if (MinerFieldServed(goal.Centre, mcv.ActorID))
				return "served";

			if (mcv.IsIdle && ++goal.Asks > Info.McvMaxSiteHandouts)
			{
				minerBlockedUntil[goal.Field] = world.WorldTick + Info.ParkTicks;
				return "stuck";
			}

			return null;
		}

		bool MinerFieldBlocked(int field)
		{
			var tick = world.WorldTick;
			return (parkedUntil.TryGetValue(field, out var parked) && tick < parked) || (minerBlockedUntil.TryGetValue(field, out var blocked) && tick < blocked);
		}

		/// <summary>A refinery of this player or an ally within ClaimRadiusCells (a deployed miner is one), or another own miner already on the way there.</summary>
		bool MinerFieldServed(CPos centre, uint except)
		{
			var limit = Info.ClaimRadiusCells * Info.ClaimRadiusCells;
			foreach (var a in world.ActorsHavingTrait<Refinery>())
				if (a.ActorID != except && !a.IsDead && a.IsInWorld && player.IsAlliedWith(a.Owner) && (a.Location - centre).LengthSquared <= limit)
					return true;

			foreach (var other in minerGoals)
				if (other.Key != except && (other.Value.Centre - centre).LengthSquared <= limit && world.GetActorById(other.Key) is { IsDead: false, IsInWorld: true })
					return true;

			return false;
		}

		/// <summary>The fields a miner may take now: resources left, not blocked, outside every enemy zone, no remembered threat, served by nobody.
		/// Tier 0 = own half of the map, 1 = enemy half.</summary>
		List<(int Field, CPos Centre, int Tier, int StraightSquared)> MinerFields(CPos from, uint except, McvSafeContext safe)
		{
			var fields = new List<(int, CPos, int, int)>();
			for (var i = 0; i < resourceMap.GetIndicesLength(); i++)
			{
				var field = resourceMap.GetIndice(i);
				var cells = field?.ResourceCellsCount ?? 0;
				var centre = field != null ? field.ResourceCellsCenter : default;
				if (field != null && FogResourceViewSeam() is { } seam && seam.TryResourceIndiceView(resourceMap, i, out var seen))
				{
					cells = seen.Cells;
					centre = seen.Centre;
				}

				if (cells <= 0 || MinerFieldBlocked(i) || (safe != null && McvSafePolicyCA.InZone(centre, safe.Zones, safe.Now))
					|| threatProviders.MergedThreatAt(centre) > 0 || MinerFieldServed(centre, except))
					continue;

				fields.Add((i, centre, safe != null && McvSafeCellInEnemyHalf(safe, centre, -1) ? 1 : 0, (centre - from).LengthSquared));
			}

			return fields;
		}

		/// <summary>The one field choice of a mobile refinery (FIELD-ORDER-VALUE-01 may replace the order used here): the nearest usable field by path length.</summary>
		MinerGoal ChooseMinerField(Actor mcv, Mobile mobile, ActorInfo into, BuildingInfo building, CVec offset, CVec[] footprint, McvSafeContext safe, out int travel)
		{
			travel = -1;
			var fields = MinerFields(mcv.Location, mcv.ActorID, safe);
			var cells = new Dictionary<int, (CPos Cell, int Travel)>();
			var pick = SlaveMinerSite.Nearest(fields.Select(f => (f.Tier, f.StraightSquared)).ToList(), i =>
			{
				if (MinerDeployCell(into, building, offset, footprint, fields[i].Centre, mcv.Location, mobile.Locomotor, mcv) is not CPos cell)
				{
					minerBlockedUntil[fields[i].Field] = world.WorldTick + Info.ParkTicks;
					return null;
				}

				var length = (cell - mcv.Location).Length;
				if (cell != mobile.ToCell && mobile.PathFinder is PathFinder paths)
				{
					var path = paths.FindPathToTargetCell(mcv, new[] { mobile.ToCell }, cell, BlockedByActor.Immovable, laneBias: false);
					if (path == null || path.Count == 0)
						return null;

					length = path.Count;
				}

				cells[i] = (cell, length);
				return length;
			}, SlaveMinerPathProbes, SlaveMinerFieldCalls);

			if (pick < 0)
				return null;

			travel = cells[pick].Travel;
			return new MinerGoal { Field = fields[pick].Field, Centre = fields[pick].Centre, Cell = cells[pick].Cell, Asks = 1 };
		}

		List<CPos> MinerOre(CPos centre, int radius)
		{
			var ore = new List<CPos>();
			var layer = FallbackResourceLayer();
			var valuable = resourceMap.Info.ValuableResourceTypes;
			if (layer == null || valuable == null || valuable.Count == 0)
				return ore;

			for (var y = centre.Y - radius; y <= centre.Y + radius; y++)
			{
				for (var x = centre.X - radius; x <= centre.X + radius; x++)
				{
					var cell = new CPos(x, y);
					if (world.Map.Contains(cell) && valuable.Contains(layer.GetResource(cell).Type))
						ore.Add(cell);
				}
			}

			return ore;
		}

		static CVec[] MinerFootprint(BuildingInfo building, CVec offset) => building.Tiles(CPos.Zero + offset).Select(c => c - CPos.Zero).ToArray();

		bool MinerCellLegal(CPos cell, ActorInfo into, BuildingInfo building, CVec offset, Actor ignore)
		{
			if (!world.CanPlaceBuilding(cell + offset, into, building, ignore))
				return false;

			minerVetoes ??= self.TraitsImplementing<IBotPlacementVeto>().ToArray();
			foreach (var veto in minerVetoes)
				if (veto.VetoesPlacement(player, cell + offset, into))
					return false;

			return true;
		}

		/// <summary>The best legal deploy cell of one field, or null. With a locomotor the cell must also be reachable from `from`.</summary>
		CPos? MinerDeployCell(ActorInfo into, BuildingInfo building, CVec offset, CVec[] footprint, CPos centre, CPos from, Locomotor locomotor, Actor ignore)
		{
			var radius = Info.SlaveMinerSiteRadiusCells;
			var reach = SlaveMinerReach;
			var ore = MinerOre(centre, radius + reach + 2);
			foreach (var site in SlaveMinerSite.Rank(centre, radius, reach, ore, footprint, from))
			{
				if (!MinerCellLegal(site.Cell, into, building, offset, ignore))
					continue;

				if (locomotor == null || pathFinder == null || pathFinder.PathMightExistForLocomotorBlockedByImmovable(locomotor, from, site.Cell))
					return site.Cell;
			}

			return null;
		}

		/// <summary>The vehicle a deployed refinery packs into, when that vehicle is a mobile refinery the MCV manager drives and deploys back into it.</summary>
		ActorInfo MinerPackedForm(ActorInfo deployed)
		{
			var into = deployed.TraitInfos<TransformsInfo>().FirstOrDefault()?.IntoActor;
			if (into == null || !world.Map.Rules.Actors.TryGetValue(into, out var vehicle) || !vehicle.HasTraitInfo<MobileInfo>() || RoleOf(vehicle) != McvRole.FieldRefinery)
				return null;

			return vehicle.TraitInfos<TransformsInfo>().FirstOrDefault()?.IntoActor == deployed.Name
				&& self.Info.TraitInfos<McvExpansionManagerBotModuleInfo>().Any(m => m.McvTypes.Contains(vehicle.Name)) ? vehicle : null;
		}

		/// <summary>Every SlaveMinerCheckTicks: a deployed miner with no resource cell in reach packs up when a field with a deploy cell waits (one per look).</summary>
		void SlaveMinerTick(IBot bot)
		{
			var tick = world.WorldTick;
			if (tick < minerNextCheckTick || !SlaveMinerOn || threatProviders == null)
				return;

			minerNextCheckTick = tick + Math.Max(1, Info.SlaveMinerCheckTicks);
			foreach (var id in minerGoals.Keys.ToList())
				if (world.GetActorById(id) is not { IsDead: false, IsInWorld: true })
					minerGoals.Remove(id);

			var packed = false;
			foreach (var miner in world.ActorsHavingTrait<Refinery>().Where(a => a.Owner == player && !a.IsDead && a.IsInWorld).ToList())
			{
				if (MinerPackedForm(miner.Info) is not { } vehicle || miner.Info.TraitInfos<BuildingInfo>().FirstOrDefault() is not { } here)
					continue;

				var reach = SlaveMinerReach;
				var footprint = MinerFootprint(here, CVec.Zero);
				var ore = MinerOre(miner.Location, Math.Max(Info.SlaveMinerSiteRadiusCells, reach + 2));
				var inReach = ore.Count(o => SlaveMinerSite.Gap(footprint, miner.Location, o) <= reach);
				if (minerSeenDeployed.Add(miner.ActorID))
					RecordMinerDeploy(miner, ore.Count == 0 ? -1 : ore.Min(o => SlaveMinerSite.Gap(footprint, miner.Location, o)), inReach, tick);

				if (inReach > 0 || packed || !MinerFieldWaits(miner, vehicle))
					continue;

				bot.QueueOrder(new Order("DeployTransform", miner, false));
				packed = true;
				RecordMinerMove(miner.ActorID, miner.Location, miner.Location, "empty", tick);
			}
		}

		bool MinerFieldWaits(Actor miner, ActorInfo vehicle)
		{
			var transforms = vehicle.TraitInfos<TransformsInfo>().First();
			var into = world.Map.Rules.Actors[transforms.IntoActor];
			if (into.TraitInfos<BuildingInfo>().FirstOrDefault() is not { } building)
				return false;

			var footprint = MinerFootprint(building, transforms.Offset);
			var calls = SlaveMinerFieldCalls;
			foreach (var field in MinerFields(miner.Location, miner.ActorID, McvSafeBegin()).OrderBy(f => f.Tier).ThenBy(f => f.StraightSquared))
			{
				if (calls-- <= 0)
					break;

				if (MinerDeployCell(into, building, transforms.Offset, footprint, field.Centre, miner.Location, null, null) != null)
					return true;
			}

			return false;
		}

		void RecordMinerGoal(Actor mcv, int field, CPos cell, int travel, string reason, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "miner_goal")
				.Str("reason", reason)
				.Long("mcv_id", mcv.ActorID)
				.Int("field", field)
				.Int("travel", travel)
				.Int("cx", cell.X)
				.Int("cy", cell.Y));
		}

		void RecordMinerMove(uint actor, CPos from, CPos to, string reason, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "miner_move")
				.Str("reason", reason)
				.Long("mcv_id", actor)
				.Int("from_x", from.X)
				.Int("from_y", from.Y)
				.Int("cx", to.X)
				.Int("cy", to.Y));
		}

		void RecordMinerDeploy(Actor miner, int gap, int inReach, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "miner_deploy")
				.Long("actor_id", miner.ActorID)
				.Int("cells_to_resource", gap)
				.Int("resource_in_reach", inReach)
				.Int("cx", miner.Location.X)
				.Int("cy", miner.Location.Y));
		}
	}
}
