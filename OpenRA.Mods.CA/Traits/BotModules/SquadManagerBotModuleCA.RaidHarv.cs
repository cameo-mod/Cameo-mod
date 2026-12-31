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
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>The outcome of planning an explored-only raid route: a usable route (waypoints, ETA) or a hold with its reason and the scout aim that asks the scout module to look where the explored lane ends.</summary>
	internal sealed class RaidRoutePlan
	{
		public bool Ok;
		public string Hold = "";
		public int EtaTicks;
		public List<CPos> Waypoints = new();
		public List<CPos> ScoutAim = new();

		/// <summary>The cells the risk gate reads for this plan: the waypoints, and with raid_path_threat on also the 4-cell samples of the whole route (RaidHarvRun re-gates the package on these).</summary>
		public List<CPos> GateCells = new();

		/// <summary>RAID-PATH-THREAT-01 PERF-06: the per-tick search budget was spent; no search ran, so this is neither a hold nor an incident. The caller retries on the next tick.</summary>
		public bool Deferred;
#if CAMEO_DEV_LOGGING
		/// <summary>DEV only (raid.waypoint_spacing): the whole explored lane the waypoints were cut from, start first (every waypoint is a cell of it).</summary>
		public List<CPos> Lane = new();
#endif
	}

	/// <summary>The target a raid pick resolved to: an observed economy actor this bot sees NOW (id, cell, value), or a remembered one with the tick it was last seen.</summary>
	internal readonly record struct RaidCandidate(uint TargetId, CPos Cell, int Value, int SeenTick = 0);

	internal enum RaidSharedTargetStatus { Missing, Unseen, Gone, Visible }

	/// <summary>Matches a live actor's economy kind to the kind recorded by the observation provider.</summary>
	internal static class RaidHarvObservation
	{
		internal static bool Matches(bool observedHarvester, bool observedRefinery, bool actualHarvester, bool actualRefinery) =>
			(observedHarvester && actualHarvester) || (observedRefinery && actualRefinery);
	}

	// RAID-HARV-01 P2a (row raid_harv; design 01, design 02, deltas 01 and 02): the squad manager's side of the native harvester raid, WITHOUT call sites (P2b hooks the pick and the orders). Fog honesty is structural here:
	//  - every actor id the raid dereferences goes through RaidTargetResolve (alive, in the world, an enemy, CanBeViewedByPlayer) and that is the ONLY GetActorById of the raid files;
	//  - the enemy economy is read through the IBotObservedEnemyProvider seam (visible-only harvester sightings, refineries from a valid Hidden/Shrouded-free snapshot), never by enumerating the world's actors;
	//  - the route is SELECTED by the engine pathfinder with a cost that excludes every unexplored cell and terrain-only blocking (BlockedByActor.None), so no hidden blocker or unexplored cell chooses or scores it; no explored lane = hold
	//    and the scout is asked (IBotScoutInterestProvider) about the unexplored edge nearest the target;
	//  - with an active ally only a valid team-leader joint assignment launches (RaidHarvGroup.Decide); the leader alone approves a proposal and never dereferences the proposed id.
	public partial class SquadManagerBotModuleCA : IBotScoutInterestProvider
	{
		AblationLatch ablateRaidHarv;
		IBotObservedEnemyProvider[] raidObservedProviders;
		IRaidKeyValues raidKeys;
		IPathFinder raidPathFinder;
		readonly RaidIncidents raidIncidents = new();
		AblationLatch ablateRaidPathThreat;
		IBotLearnedKnobs raidPathKnobs;
		bool raidPathKnobsSearched;
		readonly Dictionary<long, int> raidThreatBlocks = new();
		int raidThreatBlocksTick = -1;
		public const string RaidPathThreatKnob = "raid.path_threat_k";
		const int RaidThreatBlockShift = 2;

		// PERF-06 (a fixed perf budget, not behaviour): at most this many engine path searches per tick across all raid squads of a seat. The plans of an evaluation that ran into the cap
		// are kept for RaidPlanMemoTicks so the next tick only searches the squads that were deferred.
		const int RaidSearchesPerTick = 3;
		const int RaidPlanMemoTicks = 16;
		readonly RaidRoute.SearchBudget raidSearchBudget = new();
		readonly Dictionary<SquadCA, (int Tick, CPos Cell, int Ceiling, RaidRoutePlan Plan)> raidPlanMemo = new();
		int raidSquadCursor;
		List<CPos> raidScoutCells = new();
		int raidScoutTick = -1;

		/// <summary>raid_harv: the Info switch (off in code, classic and every block until the A/B passes) and the DEV row.</summary>
		internal bool RaidHarvOn => Info.RaidHarvEnabled && !ablateRaidHarv.Off(Player, AblationIds.RaidHarv);

		/// <summary>RAID-PATH-THREAT-01: the route search reads the remembered threat and the whole route is risk-gated (Info switch and the DEV row).</summary>
		internal bool RaidPathThreatOn => Info.RaidPathThreat && !ablateRaidPathThreat.Off(Player, AblationIds.RaidPathThreat);

		/// <summary>RAID-PATH-THREAT-01: the learned k in thousandths (prior Info.RaidPathThreatKMilli, bounds 0..4000, non-negative). Read through IBotLearnedKnobs; no provider = the prior.</summary>
		internal int RaidPathThreatK()
		{
			if (!raidPathKnobsSearched)
			{
				raidPathKnobsSearched = true;
				raidPathKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			}

			return RefineryLearn.Resolve(raidPathKnobs, RaidPathThreatKnob, Info.RaidPathThreatKMilli, 0, 4000);
		}

		// The merged remembered threat read once per 4 x 4 cell block per tick (the first cell the search brings to the block): the memory is region-sized, so the search does not call
		// the providers for every expanded cell (PERF RULE). Deterministic: the engine search visits cells in a fixed order. Cleared when the tick changes.
		int RaidPathThreatAt(CPos cell)
		{
			var tick = World.WorldTick;
			if (raidThreatBlocksTick != tick)
			{
				raidThreatBlocks.Clear();
				raidThreatBlocksTick = tick;
			}

			var key = ((long)(cell.X >> RaidThreatBlockShift) << 32) ^ (uint)(cell.Y >> RaidThreatBlockShift);
			if (!raidThreatBlocks.TryGetValue(key, out var threat))
				raidThreatBlocks[key] = threat = Math.Max(0, threatProviders.MergedThreatAt(cell));

			return threat;
		}

		/// <summary>A raid number of this seat in whole units: P1 reads the yaml priors; the learned snapshot of the shared core replaces the source in P3.</summary>
		internal int RaidValue(RaidKey key) => (raidKeys ??= RaidKeyPriors.FromInfo(Info)).Read(key);

		int RaidSeatKey => (int)Player.PlayerActor.ActorID;

		/// <summary>True when at least one other seat is an active ally (a combatant, not defeated): then only a team-leader joint assignment launches the raid. The predicate is the rally code's, pinned equal.</summary>
		bool RaidHasActiveAllies()
		{
			foreach (var p in World.Players)
				if (RaidHarvGroup.ActiveAlly(p == Player, Player.RelationshipWith(p) == PlayerRelationship.Ally, p.NonCombatant, p.WinState != WinState.Undefined))
					return true;

			return false;
		}

		/// <summary>
		/// Resolves a shared target without using absence from the live actor map as proof that an unseen target is gone. Missing means no shared id;
		/// an absent live actor and a non-visible actor are both Unseen until the existing shared-target expiry. Only visible invalid targets are Gone.
		/// Visibility precedes all live-state, owner and trait reads. This is the only GetActorById in the raid files.
		/// </summary>
		internal RaidSharedTargetStatus RaidSharedTargetResolve(uint id, out Actor visible)
		{
			visible = null;
			if (id == 0)
				return RaidSharedTargetStatus.Missing;

			var actor = World.GetActorById(id);
			if (actor == null)
				return RaidSharedTargetStatus.Unseen;

			// Do not inspect live state, owner or traits until visibility is established.
			if (!actor.CanBeViewedByPlayer(Player))
				return RaidSharedTargetStatus.Unseen;

			if (!actor.IsInWorld || actor.IsDead || actor.Owner == null || Player.RelationshipWith(actor.Owner) != PlayerRelationship.Enemy)
				return RaidSharedTargetStatus.Gone;

			if (DisguiseFools(actor, Player.PlayerActor))
				return RaidSharedTargetStatus.Gone;

			visible = actor;
			return RaidSharedTargetStatus.Visible;
		}

		internal Actor RaidTargetResolve(uint id) =>
			RaidSharedTargetResolve(id, out var actor) == RaidSharedTargetStatus.Visible ? actor : null;

		/// <summary>The enemy economy this bot has observed (harvester sightings, valid refinery snapshots) from every enabled provider; empty without a provider.</summary>
		List<BotObservedEnemy> RaidObservedEconomy()
		{
			raidObservedProviders ??= Player.PlayerActor.TraitsImplementing<IBotObservedEnemyProvider>().ToArray();
			var list = new List<BotObservedEnemy>();
			foreach (var provider in raidObservedProviders)
				if (provider != null && provider.IsTraitEnabled())
					list.AddRange(provider.ObservedEnemyEconomy());

			return list;
		}

		/// <summary>
		/// The raid's target: the nearest observed enemy harvester or refinery this bot sees NOW (resolved through R2; a stale sighting is not a target, it is a recon aim). Ties by actor id. Null = none in view.
		/// </summary>
		internal RaidCandidate? RaidPickCandidate(WPos from)
		{
			RaidCandidate? best = null;
			long bestD = long.MaxValue;
			var economy = RaidObservedEconomy();
			raidPickEconomy = economy;
			foreach (var seen in economy)
			{
				if (!seen.Harvester && !seen.Refinery)
					continue;

				HarvRaidGateRecord();
				var actor = RaidTargetResolve(seen.ActorId);
				HarvRaidWhyRecord(actor, seen);
				if (actor == null || seen.Owner == null || actor.Owner != seen.Owner
					|| !RaidHarvObservation.Matches(seen.Harvester, seen.Refinery,
						actor.Info.HasTraitInfo<HarvesterInfo>(), actor.Info.HasTraitInfo<RefineryInfo>()))
					continue;

				var d = (actor.CenterPosition - from).HorizontalLengthSquared;
				if (d < bestD || (d == bestD && best.HasValue && seen.ActorId < best.Value.TargetId))
				{
					bestD = d;
					best = new RaidCandidate(actor.ActorID, actor.Location, actor.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0);
				}
			}

			return best;
		}

		/// <summary>
		/// The lane aim of a lost target: the nearest observed refinery (valid snapshot, never Hidden or Shrouded) to the most recent harvester sighting. Null without a sighting or a refinery: no lane, no recon aim, the raid holds.
		/// </summary>
		internal CPos? RaidLaneAim() => RaidLaneAim(RaidObservedEconomy());

		/// <summary>The same aim from an economy list the caller has already walked.</summary>
		static CPos? RaidLaneAim(List<BotObservedEnemy> economy)
		{
			BotObservedEnemy? last = null;
			foreach (var seen in economy)
				if (seen.Harvester && (!last.HasValue || seen.LastSeenTick > last.Value.LastSeenTick || (seen.LastSeenTick == last.Value.LastSeenTick && seen.ActorId < last.Value.ActorId)))
					last = seen;

			if (!last.HasValue)
				return null;

			CPos? aim = null;
			uint aimId = 0;
			long bestD = long.MaxValue;
			foreach (var seen in economy)
			{
				if (!seen.Refinery)
					continue;

				long dx = seen.Location.X - last.Value.Location.X;
				long dy = seen.Location.Y - last.Value.Location.Y;
				var d = (dx * dx) + (dy * dy);
				if (d < bestD || (d == bestD && seen.ActorId < aimId))
				{
					bestD = d;
					aim = seen.Location;
					aimId = seen.ActorId;
				}
			}

			return aim;
		}

		/// <summary>
		/// What the package must reach at a cell: the target value x the learned margin or the observed defence x (100 + risk margin), whichever is larger. The observed defence is the merged remembered threat at the cell plus the cost of the
		/// armed enemy actors this player SEES within the learned defence radius (visibility is tested before anything of the actor is read).
		/// </summary>
		internal long RaidRequired(CPos cell, int targetValue)
		{
			var defence = threatProviders.MergedThreatAt(cell);
			var radius = WDist.FromCells(RaidValue(RaidKey.DefenceRadius));
			foreach (var a in World.FindActorsInCircle(World.Map.CenterOfCell(cell), radius))
			{
				if (!a.CanBeViewedByPlayer(Player) || !a.IsInWorld)
					continue;

				if (a.IsDead || a.Owner == null || Player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy || !a.Info.HasTraitInfo<AttackBaseInfo>())
					continue;

				if (DisguiseFools(a, Player.PlayerActor))
					continue;

				defence += a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			}

			return RaidHarvPackage.Required(targetValue, RaidValue(RaidKey.ReqMargin), defence, Info.AttackRiskMargin);
		}

		/// <summary>
		/// Plans the explored-only route of a package to a target cell (design 02 R4). The engine search is given a cost that excludes every unexplored cell and terrain-only blocking; the explored path is cut into waypoints and each waypoint
		/// passes the risk gate (remembered threat and this raid's own incident memory) with the package value. No explored lane, or an unexplored target, or a failing waypoint = a hold with its reason and the scout aim (a flood over explored,
		/// terrain-legal cells nearest the target; no path is ever searched through unknown terrain to find it).
		/// </summary>
		internal RaidRoutePlan RaidPlanRoute(IReadOnlyList<Actor> movers, CPos target, int packageValue)
		{
			var plan = new RaidRoutePlan();
			var mobiles = movers.Select(m => m.TraitOrDefault<Mobile>()).ToList();
			if (mobiles.Count == 0 || mobiles.Any(m => m == null))
			{
				plan.Hold = "no mobile mover";
				return plan;
			}

			var lead = movers[0];
			var leadMobile = mobiles[0];
			var map = World.Map;
			var shroud = Player.Shroud;
			bool Explored(CPos c) => map.Contains(c) && shroud.IsExplored(c);
			bool Legal(CPos c) => map.Contains(c) && leadMobile.Locomotor.MovementCostForCell(c) != PathGraph.MovementCostForUnreachableCell;

			void Aim()
			{
				var flood = RaidRoute.FloodExplored(lead.Location, c => Explored(c) && Legal(c), 400);
				plan.ScoutAim = RaidRoute.ScoutAim(flood, target, Explored, map.Contains, 4);
			}

			if (!Explored(target))
			{
				plan.Hold = "target not explored";
				Aim();
				return plan;
			}

			raidPathFinder ??= World.WorldActor.Trait<IPathFinder>();
			var threatAware = RaidPathThreatOn;
			if (threatAware && !raidSearchBudget.Take(World.WorldTick, RaidSearchesPerTick))
			{
				plan.Deferred = true;
				plan.Hold = "search budget";
				return plan;
			}

			var nowTick = World.WorldTick;
			Func<CPos, int> searchCost;
			if (threatAware)
			{
				var decay = RaidValue(RaidKey.IncidentDecay);
				searchCost = RaidRoute.ThreatAwareCost(Explored, PathGraph.PathCostForInvalidPath, RaidPathThreatAt,
					c => raidIncidents.WeightMilli(c, nowTick, decay, 2), packageValue, RaidPathThreatK());
			}
			else
				searchCost = RaidRoute.ExploredOnlyCost(Explored, PathGraph.PathCostForInvalidPath);

#if CAMEO_DEV_LOGGING
			var routeStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			var path = raidPathFinder.FindPathToTargetCells(lead, lead.Location, new[] { target }, BlockedByActor.None, searchCost);
#if CAMEO_DEV_LOGGING
			OpenRA.Mods.CA.Traits.SafeRouteCA.RecordSince(Player, "raid", routeStart);
#endif
			if (path == null || path.Count == 0)
			{
				plan.Hold = "no explored lane";
				Aim();
				return plan;
			}

			// The engine lists the path target first; the raid walks it start first, without the cell it stands on.
			var travel = new List<CPos>(path.Count);
			for (var i = path.Count - 1; i >= 0; i--)
				if (path[i] != lead.Location)
					travel.Add(path[i]);

			if (!RaidRoute.AllExplored(travel, Explored))
			{
				plan.Hold = "route not explored";
				Aim();
				return plan;
			}

			var now = World.WorldTick;
			var waypoints = RaidRoute.Waypoints(travel, RaidValue(RaidKey.WaypointSpacing));
			foreach (var wp in waypoints)
				if (!PassesRiskGate(wp, packageValue) || raidIncidents.Near(wp, now, RaidValue(RaidKey.IncidentDecay), 2))
				{
					plan.Hold = "risk at waypoint";
					Aim();
					return plan;
				}

			// RAID-PATH-THREAT-01: the whole route, not only the waypoints, passes the risk gate and the incident memory (the RaidLanes 4-cell sampler); the first failing cell holds the raid.
			var gateCells = waypoints;
			if (threatAware)
			{
				var samples = RaidRoute.SampleCells(travel, RaidLaneSampleStep);
				var failing = RaidRoute.FirstFailing(samples, c => PassesRiskGate(c, packageValue) && !raidIncidents.Near(c, now, RaidValue(RaidKey.IncidentDecay), 2));
				if (failing >= 0)
				{
					plan.Hold = "risk on route";
					Aim();
					return plan;
				}

				var wanted = new HashSet<CPos>(waypoints);
				wanted.UnionWith(samples);
				gateCells = travel.Where(wanted.Contains).ToList();
			}

			var eta = RaidRoute.Eta(lead.Location, travel, c => mobiles.Min(m => m.MovementSpeedForCell(c)));
			if (eta == int.MaxValue)
			{
				plan.Hold = "no speed on route";
				return plan;
			}

			plan.Ok = true;
			plan.EtaTicks = eta;
			plan.Waypoints = waypoints;
			plan.GateCells = gateCells;
#if CAMEO_DEV_LOGGING
			plan.Lane = travel;
#endif
			return plan;
		}

		// ---- the team side ------------------------------------------------------------------------------------------------------

		/// <summary>This seat's route-ready offer for ONE target, published only after its own explored-only plan succeeded (replaces its previous offer).</summary>
		void RaidPublishRoute(TeamLeadTeam team, uint targetId, int value, int units, int etaTicks, int now) =>
			team.PublishRaidRoute(new RaidContribution(RaidSeatKey, targetId, value, units, etaTicks, now));

		/// <summary>This seat's proposal of a target to the leader: the id as a name to compare and this seat's own last observation as a hint. A live proposal of another seat is not replaced; a stale one is.</summary>
		void RaidProposeTarget(TeamLeadTeam team, uint targetId, int req, CPos lastSeenCell, int lastSeenTick, int now)
		{
			if (RaidHarvGroup.ProposalFresh(team.RaidProposal, now, Info.TeamLeadHarassTicks) && team.RaidProposal.Value.ProposerSeat != RaidSeatKey)
				return;

			team.RaidProposal = new RaidProposal(RaidSeatKey, targetId, req, lastSeenCell, lastSeenTick, now);
		}

		/// <summary>
		/// The team leader's pass (in the leader's team check): a fresh proposal whose ROUTED value for that id reaches its requirement becomes the joint assignment (the existing HarassTargetId/HarassTick) unless a live shared target exists.
		/// Only the leader writes it, and it never dereferences the proposed id: it compares ids and values; every member resolves the actor through R2 before it reads anything of it.
		/// </summary>
		void RaidLeaderPass(TeamLeadTeam team, int now)
		{
			if (!RaidHarvOn || !teamLeadIsLeader)
				return;

			// An approval belongs to the assignment it created: once that assignment lapsed or another target replaced it, the approval is gone. While it is live and the fresh contributions still reach the approved requirement, the
			// leader keeps the raid alive before it lapses (re-approval); otherwise it lapses and every member releases.
			var live = TeamLeadCA.HarassLive(now, team.HarassTick, Info.TeamLeadHarassTicks) && team.HarassTargetId != 0;
			if (team.RaidApprovedTarget != 0 && (!live || team.HarassTargetId != team.RaidApprovedTarget))
			{
				team.RaidApprovedTarget = 0;
				team.RaidApprovedReq = 0;
			}

			if (RaidHarvGroup.LeaderRefreshes(teamLeadIsLeader, team.RaidApprovedTarget, team.HarassTargetId, live,
				RaidHarvGroup.RoutedValue(team.RaidRoutes(), team.RaidApprovedTarget, now, Info.TeamLeadHarassTicks, Info.HarassMinUnits), team.RaidApprovedReq))
				team.HarassTick = now;

			if (!RaidHarvGroup.ProposalFresh(team.RaidProposal, now, Info.TeamLeadHarassTicks))
			{
				team.RaidProposal = null;
				return;
			}

			var proposal = team.RaidProposal.Value;
			var routed = RaidHarvGroup.RoutedValue(team.RaidRoutes(), proposal.TargetId, now, Info.TeamLeadHarassTicks, Info.HarassMinUnits);
			if (!RaidHarvGroup.LeaderApproves(teamLeadIsLeader, true, routed, proposal.Req))
				return;

			if (!TeamLeadCA.HarassLive(now, team.HarassTick, Info.TeamLeadHarassTicks) || team.HarassTargetId == 0)
			{
				team.HarassTargetId = proposal.TargetId;
				team.HarassTick = now;
				team.RaidApprovedTarget = proposal.TargetId;
				team.RaidApprovedReq = proposal.Req;
			}

			team.RaidProposal = null;
		}

		// ---- the scout request ------------------------------------------------------------------------------------------------------

		/// <summary>Asks the scout module to look at these cells (a request, no vision granted); replaced on every hold, stale after the lost-recon budget.</summary>
		void RaidAskScout(List<CPos> cells, int now)
		{
			raidScoutCells = cells ?? new List<CPos>();
			raidScoutTick = now;
		}

		IReadOnlyList<CPos> IBotScoutInterestProvider.ScoutInterestCells =>
			WithUnseenPlaces(raidScoutTick >= 0 && World.WorldTick - raidScoutTick <= RaidValue(RaidKey.LostRecon) ? raidScoutCells : Array.Empty<CPos>());
	}
}
