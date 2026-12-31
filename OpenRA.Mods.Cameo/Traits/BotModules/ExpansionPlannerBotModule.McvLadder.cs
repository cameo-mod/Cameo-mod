#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

// M2-d commit 3b (M2D_MCV_SINGLE_ISSUER_COMMIT_PLAN_01 section 3b; DESIGN_02 section 1, Orchestrator rulings; Fable conditions M3, M4, W1):
// the never-wander ladder. While the registry switch McvSingleIssuer is on and the planned site (rung 1) fails, the armed ask answers:
//   rung 2: the nearest safe legal resource field (FieldSite + thinned Via), from the existing scores;
//   rung 3: deploy in place (DeployHere on the own cell) when that cell is legal and outside every visible threat zone;
//   rung 4: the spiral's cell (DeployHere on it), searched in the planner's own tick, never inside the ask;
//   a spiral that has not ended: Deferred (cause cell_budget, a compute bound); a spiral that covered the map with no cell: NoLegalSite (K3).
// M3: no answer here is Retreat (a retreating MCV has no open plan and cannot be revoked); rungs 3 and 4 deploy instead.
// M4: DeployHere is judged when the manager orders it, not on arrival. A cell that turns illegal on the way ends as an idle MCV with an Abandoned
// receipt; the 600-tick fail check (DEV row mcv_noorder) keeps counting through it.
// The ladder orders nothing: the manager is the only issuer. Off = no state is ever filled and the tick returns at its first line.
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule
	{
		// Per-MCV ladder state (search, end-of-ladder flag, fail clock). Empty while the switch is off.
		readonly Dictionary<uint, McvLadderTrack> mcvLadder = new();
		readonly List<uint> mcvLadderScratch = new();

		// The visible threat zones the ladder judges cells against (McvSafe zones + visible armed enemies at their weapon range), built at most once a tick.
		readonly List<McvThreatZone> mcvLadderZones = new();
		int mcvLadderZonesTick = -1;
		IBotPlacementVeto[] mcvLadderVetoes;

		// The spiral step's subject for the tick (set only around the step) and its two cached tests, so the per-tick path allocates no delegate.
		Actor mcvLadderSubject;
		(ActorInfo Info, BuildingInfo Building, CVec Offset) mcvLadderProfile;
		int mcvLadderNow;
		Func<CPos, bool> mcvLadderOnMap;
		Func<CPos, bool> mcvLadderCellTest;

		/// <summary>
		/// The ladder's answer when rung 1 failed on an armed ask. One cell judged per rung, never a search: rung 2 reuses the scores and at most
		/// McvLadderCA.FieldRouteTries routes, rung 3 judges the own cell, rung 4 re-judges the spiral's found cell. A yard (no Mobile) stays NoOpinion.
		/// </summary>
		BotMcvPlan McvLadderAnswer(Actor mcv)
		{
			if (mcv == null || mcv.IsDead || !mcv.Info.HasTraitInfo<MobileInfo>() || DeployProfile(mcv) is not { } profile)
				return default;

			var id = mcv.ActorID;
			var now = world.WorldTick;
			var track = McvLadderTrackOf(id);

			// Rung 2: the nearest safe legal field.
			if (McvLadderField(mcv, now, out var fieldSite, out var via))
			{
				track.Ask(true, false);
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): M2D ladder MCV {id} at {mcv.Location}: rung 2, nearest safe field {fieldSite} with {via.Length} waypoints, tick {now}");
#endif
				return BotMcvPlan.FieldSite(fieldSite, via);
			}

			var zones = McvLadderZones(now);

			// Rung 4's found cell is judged again (one cell): one that turned illegal or unsafe makes the next planner tick search again.
			if (track.FoundCell is CPos found && !McvLadderCellOk(mcv, found, profile, zones, now, true))
				track.FoundStale();

			// Rung 3: the own cell, legal and outside every visible threat zone.
			var own = McvLadderCellOk(mcv, mcv.Location, profile, zones, now, false);
			var rung = track.Ask(false, own);
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): M2D ladder MCV {id} at {mcv.Location}: {rung}"
					+ (rung == McvLadderRung.CellBudget ? $", cause {McvLadderCA.CauseCellBudget} (spiral {track.Spiral?.Next ?? 0}/{track.Spiral?.Total ?? 0})" : string.Empty)
					+ (rung == McvLadderRung.SpiralCell ? $", cell {track.FoundCell}" : string.Empty) + $", tick {now}");
#endif
			switch (rung)
			{
				case McvLadderRung.OwnCell:
					return BotMcvPlan.DeployHere(mcv.Location);
				case McvLadderRung.SpiralCell:
					return BotMcvPlan.DeployHere(track.FoundCell.Value);
				case McvLadderRung.NoCellAnywhere:
					return BotMcvPlan.NoLegalSite();
				default:
					return BotMcvPlan.Deferred();
			}
		}

		/// <summary>
		/// Rung 2: from the existing scores, the fields that are not parked, not reserved for another MCV, outside every visible threat zone and reachable
		/// for the MCV's locomotor. M2-d 3c (Fable 3b review F1): with MCV-SAFE on they run in two tiers, the own side first (fields not in the enemy half,
		/// the same half test as rung 1) and the enemy half only when the own-side tier handed out nothing (McvLadderCA.SelectByTier); with MCV-SAFE off
		/// there is one tier, as before. Per tier the McvLadderCA.FieldRouteTries nearest by straight line are routed (the McvSafe route, requireSafe, when
		/// MCV-SAFE is on) and the shortest path whose thinned Via has at most BotMcvPlan.MaxPlanVia points (K1, never truncated) and whose deploy annulus
		/// holds a legal cell is handed out. N1: a field an ally's yard or refinery takes (ExpandFixPolicy.AllyExcluded) is not dropped but ordered behind
		/// the others of its tier, for the straight-line picks and for the hand-out. Needs DriveMcvSite and scored fields.
		/// </summary>
		bool McvLadderField(Actor mcv, int now, out CPos site, out ImmutableArray<CPos> via)
		{
			site = default;
			via = ImmutableArray<CPos>.Empty;
			if (!Info.DriveMcvSite || !scoresBuilt || LastScores.Count == 0)
				return false;

			var locomotor = mcv.TraitOrDefault<Mobile>()?.Locomotor;
			var zones = McvLadderZones(now);
			var reserved = McvReservationCenters(mcv.ActorID);
			var radius = McvReservationRadius();
			var safe = McvSafeBegin();
			var expand = ExpandContext();
			var tries = McvLadderCA.FieldRouteTries;
			var fields = new List<FieldScore>();
			var candidates = new List<McvLadderCandidate>();
			foreach (var f in LastScores)
			{
				if ((parkedUntil.TryGetValue(f.Index, out var until) && now < until) || YardFieldBlocked(mcv, f.Center))
					continue;

				if (McvSafePolicyCA.InZone(f.Center, zones, now) || TakenByMcvSite(f.Center, reserved, radius))
					continue;

				if (pathFinder != null && locomotor != null && !pathFinder.PathMightExistForLocomotorBlockedByImmovable(locomotor, mcv.Location, f.Center))
					continue;

				// F1: the enemy half is the lower tier (MCV-SAFE on only; McvSafeSiteInEnemyHalf's test, called on the bare cell with index -1 so rung 2 writes
				// no MS-6 "refused" once-log: here the field is ordered later, not refused). N1: an ally's yard or refinery orders the field behind the others.
				var enemyHalf = safe != null && McvSafeCellInEnemyHalf(safe, f.Center, -1);
				var allyExcluded = expand is { AllyExclusion: true }
					&& ExpandFixPolicy.AllyExcluded(f.Center, expand.AllyYards, expand.AllyRefineries, expand.ReservationRadius, Info.ClaimRadiusCells);
				fields.Add(f);
				candidates.Add(new McvLadderCandidate((f.Center - mcv.Location).LengthSquared, enemyHalf, allyExcluded));
			}

			if (fields.Count == 0)
				return false;

			var handedVia = ImmutableArray<CPos>.Empty;

			// One tier's picks (candidate indices, best first): route each, then hand out by McvLadderCA.NextHandOut (no ally exclusion first, then the
			// shortest path); a field the hand-out refuses (parked by the streak, an ally's claim) gives way to the next. Returns the candidate index or -1.
			int HandOutTier(int[] picks, int n)
			{
				var ok = new bool[n];
				var ally = new bool[n];
				var cells = new int[n];
				var routes = new List<CPos>[n];
				var vias = new ImmutableArray<CPos>[n];
				for (var i = 0; i < n; i++)
				{
					vias[i] = ImmutableArray<CPos>.Empty;
					ally[i] = candidates[picks[i]].AllyExcluded;
					var center = fields[picks[i]].Center;
					ok[i] = McvLadderRoute(safe, mcv, center, out routes[i], out cells[i])
						&& (safe == null || McvPlanVia(safe, mcv, center, routes[i], out vias[i]))
						&& ScalingDeployCellExists(mcv, center);
				}

				while (true)
				{
					var best = McvLadderCA.NextHandOut(ok, ally, cells, n);
					if (best < 0)
						return -1;

					ok[best] = false;
					if (!McvLadderHandOut(mcv, fields[picks[best]], safe, routes[best], vias[best], now))
						continue;

					handedVia = vias[best];
					return picks[best];
				}
			}

			// F1: the own-side tier first; the enemy-half tier only when it handed out nothing (one tier with MCV-SAFE off).
			var handed = McvLadderCA.SelectByTier(candidates, safe != null, tries, HandOutTier);
			if (handed < 0)
				return false;

			site = fields[handed].Center;
			via = handedVia;
			return true;
		}

		/// <summary>
		/// Rung 2's route: the engine's pathfinder from the MCV (zone-costed, the McvSafe route, when MCV-SAFE is on). False with no path, or when the
		/// path re-enters an McvSafe zone after leaving it (requireSafe). The path length in cells orders the candidates; the sampled waypoints (MCV-SAFE
		/// only) are thinned into the Via by the caller.
		/// </summary>
		bool McvLadderRoute(McvSafeContext safe, Actor mcv, CPos site, out List<CPos> waypoints, out int pathCells)
		{
			waypoints = null;
			pathCells = int.MaxValue;
			var mobile = mcv.TraitOrDefault<Mobile>();
			if (mobile?.PathFinder is not PathFinder pf)
				return false;

			Func<CPos, int> cost = null;
			if (safe != null)
			{
				var perCell = safe.P(nameof(SquadManagerBotModuleCAInfo.AggTeamMcvPathCostPerCell));
				cost = c => McvSafePolicyCA.PathCost(c, safe.Zones, safe.Now, perCell);
			}

#if CAMEO_DEV_LOGGING
			var routeStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			var path = pf.FindPathToTargetCell(mcv, new[] { mobile.ToCell }, site, BlockedByActor.Immovable, cost, laneBias: false);
#if CAMEO_DEV_LOGGING
			OpenRA.Mods.CA.Traits.SafeRouteCA.RecordSince(mcv.Owner, "mcv_ladder", routeStart);
#endif
			if (path == null || path.Count == 0)
				return false;

			path.Reverse();
			if (safe != null && McvSafePolicyCA.PathCrossesZone(path, safe.Zones, safe.Now))
				return false;

			pathCells = path.Count;
			if (safe != null)
				waypoints = McvSafePolicyCA.Waypoints(path, safe.P(nameof(SquadManagerBotModuleCAInfo.AggTeamMcvWaypoints)));

			return true;
		}

		/// <summary>
		/// Rung 2's hand-out, the same bookkeeping as the planned site's (the candidate record, the hand-out streak and its park, the published claim, the
		/// field lease, the MCV-SAFE track, the deploy-fail note). No order: McvSafeIssue queues none while the switch is on. False = refused.
		/// </summary>
		bool McvLadderHandOut(Actor mcv, FieldScore s, McvSafeContext safe, List<CPos> route, ImmutableArray<CPos> via, int tick, CPos? deployCell = null)
		{
			// M2-d 3c (Fable 3b review N5): the same order as rung 1's planned-site loop (McvExpansionSite): RecordMcvSiteCandidate, then TrackMcvHandout (the
			// streak advances and may park the field), then TryPublishLeaseClaim, which can still refuse. A refused claim therefore leaves the streak
			// advanced, exactly as in rung 1, so both rungs park a field after the same number of hand-outs.
			RecordMcvSiteCandidate(mcv, s, tick);
			(mcvHandout, var park) = TrackMcvHandout(mcvHandout, s.Index, Info.McvMaxSiteHandouts);
			if (park)
			{
				parkedUntil[s.Index] = tick + Info.ParkTicks;
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): M2D ladder rung 2 parked field {s.Index} at {s.Center} for {Info.ParkTicks} ticks: handed to an idle MCV more than {Info.McvMaxSiteHandouts} times in a row, tick {tick}");
#endif
				return false;
			}

			if (!TryPublishLeaseClaim(mcv, s.Center))
				return false;

			if (Info.FieldCoverage)
			{
				mcvLeases.Grant(mcv.ActorID, s.Index, s.Center, mcv.Location, tick);
				LeaseObserved(0, mcv.ActorID, s.Index, s.Center);
			}

			if (safe != null)
				McvSafeIssue(mcv, s.Index, route);

			mcvIssuer.SetVia(mcv.ActorID, via);
			if (McvDeployFailParkOn && safe != null)
				NoteMcvHandout(mcv, McvHandoutKind.Field, s.Index, deployCell ?? s.Center, tick);

			LastMcvSite = s.Center;
			return true;
		}

		/// <summary>
		/// Rungs 3 and 4: the MCV can found its yard standing on <paramref name="cell"/>. The cell is on the map and outside every visible threat zone,
		/// reachable for the MCV's locomotor (<paramref name="reach"/>; the own cell needs no reach test), and the yard is placeable at cell + the Transforms
		/// offset: world.CanPlaceBuilding with the MCV ignored, then every IBotPlacementVeto. That is exactly the engine manager's CanDeployAt, which judges a
		/// DeployHere plan, so a cell this accepts is not rejected as IllegalCell at the order. No base-proximity rule applies to a Transforms deploy (the
		/// engine's Transforms.CanDeploy and CanDeployAt test none), so IsCloseEnoughToBase is not read.
		/// </summary>
		bool McvLadderCellOk(Actor mcv, CPos cell, (ActorInfo Info, BuildingInfo Building, CVec Offset) profile, IReadOnlyList<McvThreatZone> zones, int now, bool reach)
		{
			if (!world.Map.Contains(cell) || McvSafePolicyCA.InZone(cell, zones, now))
				return false;

			if (reach && cell != mcv.Location && pathFinder != null)
			{
				var locomotor = mcv.TraitOrDefault<Mobile>()?.Locomotor;
				if (locomotor != null && !pathFinder.PathMightExistForLocomotorBlockedByImmovable(locomotor, mcv.Location, cell))
					return false;
			}

			var topLeft = cell + profile.Offset;
			if (!world.CanPlaceBuilding(topLeft, profile.Info, profile.Building, mcv))
				return false;

			mcvLadderVetoes ??= player.PlayerActor.TraitsImplementing<IBotPlacementVeto>().ToArray();
			foreach (var veto in mcvLadderVetoes)
				if (veto.VetoesPlacement(player, topLeft, profile.Info))
					return false;

			return true;
		}

		/// <summary>The spiral step's cell test for the tick's subject (rung 4: reach, threat zones, placement).</summary>
		bool McvLadderSpiralCellOk(CPos cell) =>
			mcvLadderSubject != null && McvLadderCellOk(mcvLadderSubject, cell, mcvLadderProfile, McvLadderZones(mcvLadderNow), mcvLadderNow, true);

		/// <summary>
		/// Fog-honest threat zones for rungs 2-4: the McvSafe zones when MCV-SAFE is on (remembered defences and producers, visible artillery, unexplored
		/// enemy starts, loss zones), plus every visible armed enemy (harvesters left out, as the abort guard does) at its weapon range. Once a tick.
		/// </summary>
		IReadOnlyList<McvThreatZone> McvLadderZones(int now)
		{
			if (mcvLadderZonesTick == now)
				return mcvLadderZones;

			mcvLadderZonesTick = now;
			mcvLadderZones.Clear();
			if (self != null)
			{
				foreach (var policy in self.TraitsImplementing<IBotMcvSafetyPolicy>())
				{
					if (!policy.McvSafeEnabled)
						continue;

					mcvLadderZones.AddRange(McvZones(policy, now));
					break;
				}
			}

			visibleZoneStart = mcvLadderZones.Count;
			foreach (var a in world.ActorsHavingTrait<AttackBase>())
			{
				if (a.IsDead || !a.IsInWorld || a.Owner == null || a.Info.HasTraitInfo<HarvesterInfo>()
					|| player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy || !a.CanBeViewedByPlayer(player))
					continue;

				if (SquadManagerBotModuleCA.DisguiseFools(a, player.PlayerActor))
					continue;

				var range = McvWeaponRangeCells(a.Info);
				if (range > 0)
					mcvLadderZones.Add(new McvThreatZone(world.Map.CellContaining(a.CenterPosition), range, -1));
			}

			return mcvLadderZones;
		}

		McvLadderTrack McvLadderTrackOf(uint id)
		{
			if (!mcvLadder.TryGetValue(id, out var track))
				mcvLadder[id] = track = new McvLadderTrack();

			return track;
		}

		/// <summary>An armed ask (McvArmedAnswer): the fail clock starts unless it runs or a plan is open. A yard has no ladder state.</summary>
		void McvLadderAsked(Actor mcv)
		{
			if (mcv.Info.HasTraitInfo<MobileInfo>())
				McvLadderTrackOf(mcv.ActorID).Asked(world.WorldTick);
		}

		/// <summary>Rung 1 answered: a search from an older position is void.</summary>
		void McvLadderSiteFound(uint id)
		{
			if (mcvLadder.TryGetValue(id, out var track))
				track.Reset();
		}

		/// <summary>A receipt (armed only): the fail clock follows it (M4: Abandoned counts); Deployed or Lost drop the MCV's ladder state.</summary>
		void McvLadderReceipt(uint id, BotMcvPlanOutcome outcome)
		{
			if (mcvLadder.TryGetValue(id, out var track) && track.Receipt(outcome, world.WorldTick))
				mcvLadder.Remove(id);
		}

		/// <summary>
		/// The planner's tick (BotTickVisit, after McvIssuerSweep): the danger trigger (an MCV the en-route guard flagged for a revoke) wants a search before
		/// the manager asks again; every wanted search begins at the MCV's cell; the running searches step, in MCV id order, sharing at most
		/// McvLadderCellBudget cells a tick (cursor-resumed); a gone MCV's state ends. The DEV rows: mcv_no_cell_anywhere (once per MCV) and mcv_noorder.
		/// Off: both books are empty and this returns at once.
		/// </summary>
		void McvLadderTick()
		{
			if (mcvLadder.Count == 0 && mcvIssuer.Count == 0)
				return;

			// The danger trigger: the abort flagged the MCV (P2); its search starts now, not at the manager's next ask.
			if (mcvIssuer.Count > 0)
			{
				mcvIssuer.CopyIds(mcvLadderScratch);
				foreach (var id in mcvLadderScratch)
					if (mcvIssuer.Flagged(id) && mcvGrace?.ContainsKey(id) != true)
						McvLadderTrackOf(id).Want();
			}

			if (mcvLadder.Count == 0)
				return;

			var now = world.WorldTick;
			mcvLadderScratch.Clear();
			mcvLadderScratch.AddRange(mcvLadder.Keys);
			mcvLadderScratch.Sort();
			var budget = McvLadderCA.StepBudget(Info.McvLadderCellBudget);
			foreach (var id in mcvLadderScratch)
			{
				if (mcvGrace?.ContainsKey(id) == true)
				{
					mcvLadder.Remove(id);
					continue;
				}

				var track = mcvLadder[id];
				var mcv = world.GetActorById(id);
				if (mcv == null || mcv.IsDead || mcv.Owner != player || !mcv.Info.HasTraitInfo<MobileInfo>() || DeployProfile(mcv) is not { } profile)
				{
					mcvLadder.Remove(id);
					continue;
				}

				// Inside a transport: the search waits until the MCV stands on the map again.
				if (!mcv.IsInWorld)
					continue;

				// N3 (Fable 3b review): after a full search found no cell, the re-scan waits one full scan time (ceil(cells / budget) planner ticks).
				if (track.StartWanted && track.MayBegin(now, Info.McvLadderCellBudget))
				{
					var all = world.Map.AllCells;
					track.Begin(mcv.Location, McvLadderCA.SpiralCells(McvLadderCA.CoverRadius(mcv.Location, all.TopLeft, all.BottomRight)));
				}

				if (budget > 0 && track.Scanning)
				{
					if (mcvLadderOnMap == null)
						mcvLadderOnMap = cell => world.Map.Contains(cell);

					if (mcvLadderCellTest == null)
						mcvLadderCellTest = McvLadderSpiralCellOk;

					mcvLadderSubject = mcv;
					mcvLadderProfile = profile;
					mcvLadderNow = now;
					budget -= track.Spiral.Step(budget, mcvLadderOnMap, mcvLadderCellTest);
					mcvLadderSubject = null;
					track.AfterStep(now);
				}

#if CAMEO_DEV_LOGGING
				if (track.TakeNoCellRow())
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): mcv_no_cell_anywhere mcv={id} type={mcv.Info.Name} at={mcv.Location} scanned={track.Spiral?.Scanned ?? 0} spiral={track.Spiral?.Total ?? 0} tick={now}");

				if (track.NoOrderRowDue(now, out var since))
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): mcv_noorder mcv={id} type={mcv.Info.Name} at={mcv.Location} since={since} ticks={now - since} abandoned={track.Abandoned} status={track.Status} tick={now}");
#endif
			}

			mcvLadderScratch.Clear();
		}
	}
}
