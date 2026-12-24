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
// SLAVE-MINER-SPREAD-01 (row slave_miner_spread_01; USER: more miners next to the resources, nearest field first): a field takes one miner for every
// SlaveMinerCellsPerMiner resource cells. It is full, not "served", when that many refineries stand at it or miners head for it. A held goal keeps the
// number it was chosen with, so a field that shrinks or regrows does not move a driving miner to and fro. Off = one refinery fills a field, as above.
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

			/// <summary>SLAVE-MINER-SPREAD-01: the refineries a field of this many resource cells takes.</summary>
			public static int Capacity(int cells, int cellsPerMiner) => Math.Max(1, (cells + Math.Max(1, cellsPerMiner) - 1) / Math.Max(1, cellsPerMiner));

			/// <summary>SLAVE-MINER-SPREAD-01: true while the footprint at cell shares no cell with the taken ones.</summary>
			public static bool Clear(IReadOnlyList<CVec> footprint, CPos cell, IReadOnlySet<CPos> taken)
			{
				for (var i = 0; i < footprint.Count; i++)
					if (taken.Contains(cell + footprint[i]))
						return false;

				return true;
			}

			/// <summary>The field to take: the lowest tier that has a reachable field; in it the shortest travel among the first `probes` reachable fields in straight-line order.
			/// travel answers null for a field the miner cannot use; after `calls` calls the search ends. -1 = none.</summary>
			public static int Nearest(IReadOnlyList<(int Tier, int StraightSquared)> fields, Func<int, int?> travel, int probes, int calls)
			{
				var scan = new FieldScan(fields, probes, calls);
				while (scan.Step(travel))
				{
				}

				return scan.Best;
			}

			/// <summary>SLAVE-MINER-SEARCH-LIMIT-01: the choice of Nearest, one candidate field at a time.</summary>
			public sealed class FieldScan
			{
				readonly IReadOnlyList<(int Tier, int StraightSquared)> fields;
				readonly int[] order;
				readonly int probes;
				int calls;
				int next;
				int reached;
				int bestTravel = int.MaxValue;

				public FieldScan(IReadOnlyList<(int Tier, int StraightSquared)> fields, int probes, int calls)
				{
					this.fields = fields;
					this.probes = probes;
					this.calls = calls;
					order = Enumerable.Range(0, fields.Count).OrderBy(k => fields[k].Tier).ThenBy(k => fields[k].StraightSquared).ThenBy(k => k).ToArray();
				}

				public int Best { get; private set; } = -1;

				public bool Done => next >= order.Length || calls <= 0 || (Best >= 0 && (fields[order[next]].Tier > fields[Best].Tier || reached >= probes));

				/// <summary>Asks travel for at most one field. False = the search has ended and Best holds its answer.</summary>
				public bool Step(Func<int, int?> travel)
				{
					if (Done)
						return false;

					var i = order[next++];
					calls--;
					if (travel(i) is int t)
					{
						reached++;
						if (t < bestTravel)
						{
							Best = i;
							bestTravel = t;
						}
					}

					return !Done;
				}
			}

			/// <summary>SLAVE-MINER-SEARCH-LIMIT-01: one miner waiting for its search.</summary>
			public readonly record struct Waiting(uint Id, bool Deployed, string Reason, int Since);

			/// <summary>SLAVE-MINER-SEARCH-LIMIT-01: first come, first served. A miner that asks again keeps its place.</summary>
			public sealed class MinerQueue
			{
				readonly List<Waiting> waiting = new();

				public int Count => waiting.Count;

				public bool Add(uint id, bool deployed, string reason, int tick)
				{
					foreach (var w in waiting)
						if (w.Id == id)
							return false;

					waiting.Add(new Waiting(id, deployed, reason, tick));
					return true;
				}

				public bool TryPeek(out Waiting first)
				{
					first = waiting.Count > 0 ? waiting[0] : default;
					return waiting.Count > 0;
				}

				public void Pop()
				{
					if (waiting.Count > 0)
						waiting.RemoveAt(0);
				}

				public void Clear() => waiting.Clear();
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
			public int Capacity;
			public CVec[] Footprint;
		}

		readonly Dictionary<uint, MinerGoal> minerGoals = new();
		readonly Dictionary<uint, int> minerRetryAt = new();
		readonly Dictionary<int, int> minerBlockedUntil = new();
		readonly HashSet<uint> minerSeenDeployed = new();

		// SLAVE-MINER-SEARCH-LIMIT-01: one candidate field of one miner per player per module visit, the longest waiting miner first.
		readonly SlaveMinerSite.MinerQueue minerQueue = new();
		readonly RaidRoute.SearchBudget minerSearchBudget = new();
		readonly HashSet<uint> minerFieldReady = new();
		MinerSearch minerSearch;

		/// <summary>The search of the queue's first miner, held between ticks.</summary>
		sealed class MinerSearch
		{
			public uint Id;
			public bool Deployed;
			public string Reason;
			public int Since;
			public int Started;
			public ActorInfo Into;
			public BuildingInfo Building;
			public CVec Offset;
			public CVec[] Footprint;
			public List<(int Field, CPos Centre, int Tier, int StraightSquared, int Capacity)> Fields;
			public readonly Dictionary<int, (CPos Cell, int Travel)> Cells = new();
			public SlaveMinerSite.FieldScan Scan;
			public int Looked;
		}

		IBotPlacementVeto[] minerVetoes;
		int minerNextCheckTick;
		AblationLatch ablateSlaveMiner; // ABLATE-01 hook slave_miner_field_01 (DEV provider only; release = on): off = the MCV rules drive the miner, as before
		AblationLatch ablateSlaveMinerSpread; // ABLATE-01 hook slave_miner_spread_01: off = one refinery fills a field

		bool SlaveMinerOn => Info.SlaveMinerField && !ablateSlaveMiner.Off(player, AblationIds.SlaveMinerField01);

		bool SlaveMinerSpreadOn => Info.SlaveMinerSpread && !ablateSlaveMinerSpread.Off(player, AblationIds.SlaveMinerSpread01);

		int SlaveMinerCapacity(int cells) => SlaveMinerSpreadOn
			? SlaveMinerSite.Capacity(cells, RefineryLearn.Resolve(RefineryKnobs, "slave_miner.cells_per_miner", Info.SlaveMinerCellsPerMiner, 10, 200))
			: 1;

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

			if (goal == null)
			{
				// SLAVE-MINER-SEARCH-LIMIT-01: the ask never searches. The miner joins the queue (or keeps its place in it); the module visit searches for the
				// miner that waits longest, and a later ask finds the goal.
				if (!(minerRetryAt.TryGetValue(id, out var retry) && tick < retry))
					minerQueue.Add(id, false, reason, tick);

				// With no field and an armed enemy in view, leave for the base at once instead of standing beside it; the search goes on.
				if (safe != null && baseCenter.HasValue && McvNearestVisibleThreatCells(mcv, safe.P(nameof(SquadManagerBotModuleCAInfo.AggTeamMcvAbortThreatCells))) >= 0)
					return BotMcvPlan.Retreat(baseCenter.Value);

				return BotMcvPlan.Deferred();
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
			// SLAVE-MINER-SPREAD-01: miners share a field, so another one's failed try (minerBlockedUntil) must not end this goal; only a park does.
			// A miner that blocks a field drops its own goal in the same step.
			if ((SlaveMinerSpreadOn ? MinerFieldParked(goal.Field) : MinerFieldBlocked(goal.Field)) || (safe != null && McvSafePolicyCA.InZone(goal.Centre, safe.Zones, safe.Now)))
				return "unsafe";

			if (MinerOre(goal.Centre, Info.SlaveMinerSiteRadiusCells).Count == 0)
				return "empty";

			if (MinerFieldServed(goal.Centre, goal.Capacity, mcv.ActorID))
				return "served";

			if (mcv.IsIdle && ++goal.Asks > Info.McvMaxSiteHandouts)
			{
				minerBlockedUntil[goal.Field] = world.WorldTick + Info.ParkTicks;
				return "stuck";
			}

			return null;
		}

		bool MinerFieldParked(int field) => parkedUntil.TryGetValue(field, out var parked) && world.WorldTick < parked;

		bool MinerFieldBlocked(int field) => MinerFieldParked(field) || (minerBlockedUntil.TryGetValue(field, out var blocked) && world.WorldTick < blocked);

		/// <summary>True when `capacity` refineries are at the field: those of this player or an ally within ClaimRadiusCells (a deployed miner is one) and
		/// the other own miners already on the way there. SLAVE-MINER-SPREAD-01 also counts a refinery within the deploy search square, where the next miner stands.</summary>
		bool MinerFieldServed(CPos centre, int capacity, uint except)
		{
			var limit = Info.ClaimRadiusCells * Info.ClaimRadiusCells;
			var square = SlaveMinerSpreadOn ? Info.SlaveMinerSiteRadiusCells : -1;
			var count = 0;
			foreach (var a in world.ActorsHavingTrait<Refinery>())
				if (a.ActorID != except && !a.IsDead && a.IsInWorld && player.IsAlliedWith(a.Owner) && CountsAsFieldRefinery(a.Info)
					&& ((a.Location - centre).LengthSquared <= limit || Math.Max(Math.Abs(a.Location.X - centre.X), Math.Abs(a.Location.Y - centre.Y)) <= square)
					&& ++count >= capacity)
					return true;

			foreach (var other in minerGoals)
				if (other.Key != except && (other.Value.Centre - centre).LengthSquared <= limit && world.GetActorById(other.Key) is { IsDead: false, IsInWorld: true }
					&& ++count >= capacity)
					return true;

			return false;
		}

		/// <summary>The fields a miner may take now: resources left, not blocked, outside every enemy zone, no remembered threat, not full.
		/// Tier 0 = own half of the map, 1 = enemy half.</summary>
		List<(int Field, CPos Centre, int Tier, int StraightSquared, int Capacity)> MinerFields(CPos from, uint except, McvSafeContext safe)
		{
			var fields = new List<(int, CPos, int, int, int)>();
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
					|| threatProviders.MergedThreatAt(centre) > 0)
					continue;

				var capacity = SlaveMinerCapacity(cells);
				if (MinerFieldServed(centre, capacity, except))
					continue;

				fields.Add((i, centre, safe != null && McvSafeCellInEnemyHalf(safe, centre, -1) ? 1 : 0, (centre - from).LengthSquared, capacity));
			}

			return fields;
		}

		/// <summary>SLAVE-MINER-SEARCH-LIMIT-01: one candidate field, for the miner that has waited longest. One deploy-cell ranking and at most one path
		/// search per player and module visit, however many miners there are. A finished search writes the goal (mobile) or marks the miner ready to pack
		/// (deployed); a search that found nothing keeps its miner out of the queue for SlaveMinerCheckTicks.</summary>
		void SlaveMinerSearchStep(int tick)
		{
			// A miner that is gone, or has nothing to search with, drops out without costing the others a tick.
			Actor miner;
			while (true)
			{
				if (!minerQueue.TryPeek(out var first))
					return;

				miner = world.GetActorById(first.Id);
				if (miner is { IsDead: false, IsInWorld: true } && miner.Owner == player
					&& (minerSearch != null || (minerSearch = MinerSearchBegins(miner, first, tick)) != null))
					break;

				minerQueue.Pop();
				minerSearch = null;
			}

			if (!minerSearchBudget.Take(tick, 1))
				return;

			var search = minerSearch;
			if (search.Scan.Step(i => MinerCandidate(miner, search, i)))
				return;

			minerQueue.Pop();
			minerSearch = null;
			var pick = search.Scan.Best;
			RecordMinerSearch(search, pick >= 0, tick);
			if (pick < 0)
			{
				minerRetryAt[search.Id] = tick + Math.Max(1, Info.SlaveMinerCheckTicks);
				if (!search.Deployed)
					RecordMinerGoal(miner, -1, miner.Location, -1, -1, "none", tick);

				return;
			}

			if (search.Deployed)
			{
				// Look at once: the look packs this miner up if it still has nothing in reach.
				minerFieldReady.Add(search.Id);
				minerNextCheckTick = tick;
				return;
			}

			var fields = search.Fields;
			var goal = new MinerGoal
			{
				Field = fields[pick].Field,
				Centre = fields[pick].Centre,
				Cell = search.Cells[pick].Cell,
				Asks = 0, // The next ask is the first that hands the goal out.
				Capacity = fields[pick].Capacity,
				Footprint = search.Footprint,
			};
			minerGoals[search.Id] = goal;
			minerRetryAt.Remove(search.Id);
			RecordMinerGoal(miner, goal.Field, goal.Cell, search.Cells[pick].Travel, goal.Capacity, search.Reason, tick);
		}

		/// <summary>The state of a new search, or null when this miner needs none. The fields are listed once, here.</summary>
		MinerSearch MinerSearchBegins(Actor miner, SlaveMinerSite.Waiting waiting, int tick)
		{
			var search = new MinerSearch
			{
				Id = waiting.Id,
				Deployed = waiting.Deployed,
				Reason = waiting.Reason,
				Since = waiting.Since,
				Started = tick,
			};

			if (waiting.Deployed)
			{
				if (MinerPackedForm(miner.Info)?.TraitInfos<TransformsInfo>().FirstOrDefault() is not { } transforms)
					return null;

				search.Into = world.Map.Rules.Actors[transforms.IntoActor];
				search.Building = search.Into.TraitInfos<BuildingInfo>().FirstOrDefault();
				search.Offset = transforms.Offset;
			}
			else
			{
				if (minerGoals.ContainsKey(waiting.Id) || miner.TraitOrDefault<Mobile>() == null || DeployProfile(miner) is not { } profile)
					return null;

				(search.Into, search.Building, search.Offset) = profile;
			}

			if (search.Building == null)
				return null;

			search.Footprint = MinerFootprint(search.Building, search.Offset);
			search.Fields = MinerFields(miner.Location, miner.ActorID, McvSafeBegin());

			// Deployed: the first field with a cell is enough. Mobile (FIELD-ORDER-VALUE-01 may replace the order used here): the nearest by path length.
			search.Scan = new SlaveMinerSite.FieldScan(search.Fields.Select(f => (f.Tier, f.StraightSquared)).ToList(),
				search.Deployed ? 1 : SlaveMinerPathProbes, SlaveMinerFieldCalls);
			return search;
		}

		/// <summary>One candidate field: null when it has no deploy cell (or, mobile, no path), else its travel.</summary>
		int? MinerCandidate(Actor miner, MinerSearch search, int i)
		{
			search.Looked++;
			var mobile = search.Deployed ? null : miner.Trait<Mobile>();
			var found = MinerDeployCell(search.Into, search.Building, search.Offset, search.Footprint, search.Fields[i].Centre, miner.Location,
				mobile?.Locomotor, search.Deployed ? null : miner);
			if (search.Deployed)
				return found == null ? null : 0;

			if (found is not CPos cell)
			{
				minerBlockedUntil[search.Fields[i].Field] = world.WorldTick + Info.ParkTicks;
				return null;
			}

			var length = (cell - miner.Location).Length;
			if (cell != mobile.ToCell && mobile.PathFinder is PathFinder paths)
			{
				OpenRA.Mods.CA.Traits.SafeRouteCA.CountPlain(miner.Owner);
#if CAMEO_DEV_LOGGING
				var routeStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
				var path = paths.FindPathToTargetCell(miner, new[] { mobile.ToCell }, cell, BlockedByActor.Immovable, laneBias: false);
#if CAMEO_DEV_LOGGING
				OpenRA.Mods.CA.Traits.SafeRouteCA.RecordSince(miner.Owner, "slave_miner", routeStart);
#endif
				if (path == null || path.Count == 0)
					return null;

				length = path.Count;
			}

			search.Cells[i] = (cell, length);
			return length;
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
			var taken = new HashSet<CPos>();
			if (SlaveMinerSpreadOn)
				foreach (var other in minerGoals)
					if (other.Key != ignore?.ActorID && world.GetActorById(other.Key) is { IsDead: false, IsInWorld: true })
						foreach (var tile in other.Value.Footprint)
							taken.Add(other.Value.Cell + tile);

			foreach (var site in SlaveMinerSite.Rank(centre, radius, reach, ore, footprint, from))
			{
				if (!SlaveMinerSite.Clear(footprint, site.Cell, taken) || !MinerCellLegal(site.Cell, into, building, offset, ignore))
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
			if (!SlaveMinerOn || threatProviders == null)
			{
				minerQueue.Clear();
				minerSearch = null;
				return;
			}

			SlaveMinerSearchStep(tick);
			if (tick < minerNextCheckTick)
				return;

			minerNextCheckTick = tick + Math.Max(1, Info.SlaveMinerCheckTicks);
			foreach (var id in minerGoals.Keys.ToList())
				if (world.GetActorById(id) is not { IsDead: false, IsInWorld: true })
					minerGoals.Remove(id);

			minerFieldReady.RemoveWhere(id => world.GetActorById(id) is not { IsDead: false, IsInWorld: true });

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

				if (inReach > 0)
					minerFieldReady.Remove(miner.ActorID);

				if (inReach > 0 || packed || !MinerFieldWaits(miner, vehicle))
					continue;

				bot.QueueOrder(new Order("DeployTransform", miner, false));
				packed = true;
				RecordMinerMove(miner.ActorID, miner.Location, miner.Location, "empty", tick);
			}
		}

		/// <summary>True once, after a search found a field with a deploy cell for this deployed miner. Otherwise the miner joins the queue.</summary>
		bool MinerFieldWaits(Actor miner, ActorInfo vehicle)
		{
			if (minerFieldReady.Remove(miner.ActorID))
				return true;

			if (vehicle != null && !(minerRetryAt.TryGetValue(miner.ActorID, out var retry) && world.WorldTick < retry))
				minerQueue.Add(miner.ActorID, true, "empty", world.WorldTick);

			return false;
		}

		/// <summary>SLAVE-MINER-SEARCH-LIMIT-01 DEV row, one per finished search: candidates looked at, ticks used, ticks waited, miners still waiting.</summary>
		void RecordMinerSearch(MinerSearch search, bool found, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "miner_search")
				.Str("reason", search.Deployed ? "deployed" : "mobile")
				.Long("mcv_id", search.Id)
				.Int("looked", search.Looked)
				.Int("ticks", tick - search.Started + 1)
				.Int("waited", search.Started - search.Since)
				.Int("waiting", minerQueue.Count)
				.Int("found", found ? 1 : 0));
		}

		void RecordMinerGoal(Actor mcv, int field, CPos cell, int travel, int capacity, string reason, int tick)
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
				.Int("capacity", capacity)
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
