#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

// M2-d commit 3a (M2D_MCV_SINGLE_ISSUER_COMMIT_PLAN_01 section 3a; Fable conditions C1, C3, C4, M1, M2): the planner as a pure answer provider.
// While the registry switch McvSingleIssuer is on the planner orders no MCV: it answers the manager with a typed plan (FieldSite plus the thinned
// waypoints as Via), holds the MCV's unit lease under the manager's name, and takes a plan back through McvPlanRevoked when the en-route guard aborts.
// Off = the interface's default adapter and none of the state below is ever filled.
// M2-d 3b: no site on an armed ask goes to the never-wander ladder (ExpansionPlannerBotModule.McvLadder.cs, rungs 2-4); it never answers Retreat.
//
// N1 (Fable, owed from 3a): "only the manager moves an MCV" holds with one known exception that does not break it. The order gate's self-ability pass
// (ModularBot Passes, row self_ability_orders, ai.yaml BotUnitLeaseRegistry SelfAbilityOrders) runs before the MCV rule, so DeployBotModule may issue the
// timed self order (GrantTimedConditionOnDeploy, the only armed entry) on any unit that has it, an MCV included. That order has no target and cannot
// move the unit, so the MCV's position and plan stay the manager's alone.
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
		// Per-MCV state of the armed planner (token, open plan, Via, revoke flag). Empty while the switch is off.
		readonly McvIssuerBook mcvIssuer = new();
		readonly List<uint> mcvIssuerScratch = new();
		readonly List<CPos> mcvThreatCells = new();
		int mcvThreatTick = -1;
		int mcvLargestScanTicks = -1;

		// The capture flag: the MCV whose armed ask is running. McvExpansionSite stores the thinned waypoints only for it, and the book release inside
		// that ask leaves the lease alone (the ask holds it). Null outside an armed ask, so the off path never sees it.
		Actor mcvPlanCapture;

		/// <summary>The switch, read through the registry at every use (never cached: the registry is conditional).</summary>
		bool McvSingleIssuerArmed => BotUnitLeases.Of(player)?.McvSingleIssuerOn == true;

		BotMcvPlan IBotMcvExpansionSiteProvider.McvExpansionPlan(Actor mcv)
		{
			// SLAVE-MINER-FIELD-01: without the single issuer a mobile refinery still gets its own field and deploy cell (with it, McvArmedAnswer asks after the lease).
			if (!IsTraitDisabled && !McvSingleIssuerArmed && SlaveMinerOwns(mcv))
				return SlaveMinerAnswer(mcv);

			// Off (or the planner disabled): exactly the interface's default adapter.
			if (IsTraitDisabled || !McvSingleIssuerArmed)
			{
				var s = ((IBotMcvExpansionSiteProvider)this).McvExpansionSite(mcv);
				return s.HasValue ? BotMcvPlan.FieldSite(s.Value) : default;
			}

			// MCV-LEASE-DEFER-01 (report 04 section 2.3): another owner holds the MCV, so the manager's orders would only be refused at the gate.
			// Deferred is the engine's silent kind: no order, no receipt, no other provider asked, no ladder clock; the token-0 entry stays for the sweep.
			if (!EnsureMcvLease(mcv))
				return BotMcvPlan.Deferred();

			return McvArmedAnswer(mcv);
		}

		/// <summary>The armed answer after the lease: the site core with the capture flag set, then FieldSite(site, Via). No site goes to the ladder (3b).</summary>
		BotMcvPlan McvArmedAnswer(Actor mcv)
		{
			if (mcv == null)
				return default;

			// SLAVE-MINER-FIELD-01: a mobile refinery has its own field and deploy cell, never the MCV's far fields or the ladder.
			if (SlaveMinerOwns(mcv))
				return SlaveMinerAnswer(mcv);

			if (YardSiteSelectionApplies(mcv))
				return YardSiteAnswer(mcv);

			return WantsMcvGrace(mcv) ? McvGraceAnswer(mcv) : McvNormalAnswer(mcv);
		}

		BotMcvPlan McvNormalAnswer(Actor mcv)
		{
			var id = mcv.ActorID;
			mcvIssuer.ClearVia(id);

			// 3b: the 600-tick fail clock (DEV row mcv_noorder) runs from the first armed ask without an open plan (a yard is skipped inside).
			McvLadderAsked(mcv);
			var outer = mcvPlanCapture;
			mcvPlanCapture = mcv;
			var site = ((IBotMcvExpansionSiteProvider)this).McvExpansionSite(mcv);
			mcvPlanCapture = outer;
			if (!site.HasValue)
			{
				if (WantsMcvGrace(mcv))
					return default;

				return McvNoSiteAnswer(mcv);
			}

			// Rung 1, the planned site: a rung-4 search from an older position is void.
			McvLadderSiteFound(id);
			return BotMcvPlan.FieldSite(site.Value, mcvIssuer.Via(id));
		}

		/// <summary>
		/// The answer when the planner has no site on an armed ask (rung 1 failed): the never-wander ladder of 3b (rungs 2-4: nearest safe field, own cell,
		/// spiral cell; McvLadderAnswer in ExpansionPlannerBotModule.McvLadder.cs). A yard (no Mobile) stays NoOpinion.
		/// </summary>
		BotMcvPlan McvNoSiteAnswer(Actor mcv) => McvLadderAnswer(mcv);

#if CAMEO_DEV_LOGGING
		// LOG_GAPS_FIELDS_01: what the decision rows add for TG2 rows 5, 7 and 8. Read only.
		string devPlanKind;
		string devPlanOutcome;
		string devPlanAction;

		// The seat's last receipt, and the last Via, DeployHere or Retreat the manager ordered, or a revoke. A refused plan is no action.
		void DescribePlanReceipt(in BotMcvPlan plan, BotMcvPlanOutcome outcome)
		{
			devPlanKind = plan.Kind.ToString();
			devPlanOutcome = outcome.ToString();
			if (outcome == BotMcvPlanOutcome.Revoked)
				devPlanAction = "revoke";
			else if (outcome != BotMcvPlanOutcome.Ordered)
				return;
			else if (plan.Kind == BotMcvPlanKind.DeployHere || plan.Kind == BotMcvPlanKind.Retreat)
				devPlanAction = devPlanKind;
			else if (!plan.Via.IsDefaultOrEmpty)
				devPlanAction = "Via";
		}

		// True when this MCV holds a plain team claim, which an abort releases (the test of ReleaseTeamClaimOnAbort).
		bool DescribeClaimDrop(uint actorId) => expansionMcvSites.TryGetValue(actorId, out var site)
			&& ExpansionClaims.Claims.TryGetValue((player, site), out var claim) && !claim.Lease && claim.ActorId == actorId;

		// The half a site lies in, by the team-claim test, without the bases at the new yard (they would make its own site "own"). Null without a safety policy or another base.
		string DescribeSiteHalf(CPos site, CPos yardCell)
		{
			var policy = self?.TraitsImplementing<IBotMcvSafetyPolicy>().FirstOrDefault(t => t.McvSafeEnabled);
			if (policy == null)
				return null;

			var ctx = new McvSafeContext(policy, world.WorldTick, Array.Empty<McvThreatZone>(), 0);
			McvSafeCellInEnemyHalf(ctx, site, -1); // fills ctx.EnemyStarts and ctx.OwnBases
			// The deploy order may have set the base centre to the MCV's cell, a step off the yard's: drop everything within 4 cells of the yard.
			ctx.OwnBases.RemoveAll(c => (c - yardCell).LengthSquared <= 16);
			if (ctx.OwnBases.Count == 0)
				return null;

			return McvSafePolicyCA.NearerToEnemyStart(site, ctx.EnemyStarts, ctx.OwnBases) ? "enemy" : "own";
		}
#endif

		void IBotMcvExpansionSiteProvider.McvPlanReceipt(Actor mcv, in BotMcvPlan plan, BotMcvPlanOutcome outcome, BotMcvPlanRejection rejection, Actor yard)
		{
			// Off, or a yard: nothing, as the interface's default.
			if (mcv == null || !mcv.Info.HasTraitInfo<MobileInfo>() || !McvSingleIssuerArmed)
				return;

			var id = mcv.ActorID;
#if CAMEO_DEV_LOGGING
			DescribePlanReceipt(plan, outcome);
#endif

			if (YardSiteSelectionOn)
				YardSelectionReceipt(id, plan, outcome);

			McvRouteCommitReceipt(id, plan, outcome); // MCV-ROUTE-COMMIT-01: the idle clock of the hand-out starts at the order
			if (CaptureMcvGraceReceipt(id, plan, outcome, rejection))
				return;

			// 3b: the ladder's fail clock follows the receipts (Abandoned and Rejected count, M4); Deployed and Lost drop its state.
			McvLadderReceipt(id, outcome);
			if (!mcvIssuer.Receipt(id, plan, outcome))
				return;

			// C4: deployed or gone. The lease parts (an order still queued drains under it) and the MCV's state ends. The book entry ends in the
			// replan's holder-gone sweep, which also hands the field to the new yard.
			EndMcvIssuerLease(id, mcv);
			mcvIssuer.Drop(id);
		}

		bool IBotMcvExpansionSiteProvider.McvPlanRevoked(Actor mcv)
		{
			// P2: true at most once per abort of the en-route guard (the flag is set only while the switch is on; off = never, as the default).
			if (mcv == null || mcvIssuer.Count == 0 || !mcvIssuer.TakeRevoke(mcv.ActorID))
				return false;

			// C4: the manager's Stop that follows a true answer drains under the lease, so take it first (the abort ended the book entry and parted it).
			// MCV-LEASE-DEFER-01 (Sonnet F1): a refused claim does not revoke. Another owner holds the MCV, so a Stop would only be refused at the gate,
			// and the armed answer below would count a ladder clock and a hand-out for a plan nobody can run; the manager's plan closes as Abandoned later.
			if (!EnsureMcvLease(mcv))
				return false;

			if (McvGraceOn && mcvGrace != null && mcvGrace.TryGetValue(mcv.ActorID, out var grace) && grace.Ordered)
				return grace.Terminal == null;

			// An actual safety abort invalidates a proved yard route. Replan at the next idle ask.
			if (YardSiteSelectionApplies(mcv))
				return true; // The revoke receipt resumes the same waiting clock.

			// M2: revoke only when the next answer differs from the open plan; the same plan would only stop and restart the MCV.
			// Fable 3a review point (a), known and kept: this runs a full armed answer, so TrackMcvHandout counts one extra hand-out per abort (rung 1, and
			// rung 2's hand-out in 3b). A new field therefore starts at hand-out 2 after an abort; with McvMaxSiteHandouts = 3 it parks one ask sooner.
			var open = mcvIssuer.Open(mcv.ActorID);
			var next = McvArmedAnswer(mcv);
			var revoke = McvIssuerLease.Differs(open, next);
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): M2D revoke MCV {mcv.ActorID}: open {open?.Kind} {open?.Cell}, next {next.Kind} {next.Cell}: {(revoke ? "revoked" : "kept, same answer")} at tick {world.WorldTick}");
#endif
			return revoke;
		}

		/// <summary>
		/// C1/C3: the MCV's unit lease, held under the manager's name (ExpansionMcvLease.IssuerOwner) so the manager's orders get Allow from the ordinary
		/// verdict. Taken or renewed on every armed ask; a renewal keeps token and revision, so an order already queued is not stale. Tokens are not saved:
		/// after a load the first armed ask takes the lease back. A refused claim (another owner holds the MCV) keeps the entry with token 0 for the sweep.
		/// False only for that refused claim; a yard, a dead actor or a missing registry has nothing to hold and answers true (MCV-LEASE-DEFER-01).
		/// </summary>
		bool EnsureMcvLease(Actor mcv)
		{
			if (mcv == null || mcv.IsDead || !mcv.Info.HasTraitInfo<MobileInfo>())
				return true;

			var leases = BotUnitLeases.Of(player);
			if (leases == null)
				return true;

			var id = mcv.ActorID;
			var held = ExpansionMcvLease.Acquire(leases, mcv, McvIssuerLeaseTicks(), mcvIssuer.Token(id), out var token);
			mcvIssuer.Hold(id, held ? token : 0);
			return held;
		}

		/// <summary>C1/C4: ends the lease the planner holds for this MCV, by its token, as a parting lease (the last queued order still drains under it).</summary>
		void EndMcvIssuerLease(uint id, Actor mcv = null)
		{
			var token = mcvIssuer.ForgetToken(id);
			if (token == 0)
				return;

			mcv ??= world.GetActorById(id);
			if (mcv != null)
				ExpansionMcvLease.Part(BotUnitLeases.Of(player), mcv, token, McvIssuerLease.PartingTicks);
		}

		/// <summary>
		/// M1 and C1 (lease to book), every planner tick while any MCV has an entry (never while the switch is off). A gone MCV's state ends whatever the
		/// last receipt said (a yard can stand after Revoked with no Deployed receipt); its book entry ends in the replan's holder-gone sweep as before.
		/// A live MCV whose lease another owner or purpose took gives its field reservation up.
		/// </summary>
		void McvIssuerSweep()
		{
			if (mcvIssuer.Count == 0)
				return;

			var leases = BotUnitLeases.Of(player);
			mcvIssuer.CopyIds(mcvIssuerScratch);
			foreach (var id in mcvIssuerScratch)
			{
				var mcv = world.GetActorById(id);
				if (mcv == null || mcv.IsDead || mcv.Owner != player)
				{
					if (mcvGrace?.Remove(id) == true)
						mcvPending.Remove(id);

					EndMcvIssuerLease(id, mcv);
					mcvIssuer.Drop(id);
					continue;
				}

				if (!McvIssuerLease.Lost(leases?.LeaseOf(mcv)))
					continue;

				if (mcvGrace?.Remove(id) == true)
					mcvPending.Remove(id);

				mcvIssuer.ForgetToken(id);
				if (mcvLeases.Holds(id))
				{
					LeaseObserved((int)McvLeaseEnd.LeaseLost, id, mcvLeases.FieldOf(id), default);
					ReleaseMcvLease(id);
				}
			}

			mcvIssuerScratch.Clear();
		}

		/// <summary>C3: the lease length, 4 x the guard interval, never shorter than the manager's largest scan interval + the drain (McvIssuerLease.Ticks).</summary>
		int McvIssuerLeaseTicks()
		{
			var policy = player.PlayerActor.TraitsImplementing<IBotMcvSafetyPolicy>().FirstOrDefault(t => t.McvSafeEnabled);
			var guard = policy?.McvSafeParam(nameof(SquadManagerBotModuleCAInfo.AggTeamMcvGuardIntervalTicks)) ?? 0;
			if (mcvLargestScanTicks < 0)
			{
				// The manager's own yaml value, read once (rules do not change in a match); not cached until a manager is found.
				var scan = 0;
				foreach (var manager in player.PlayerActor.TraitsImplementing<McvExpansionManagerBotModule>())
					scan = Math.Max(scan, manager.Info.ScanForNewMcvInterval);

				if (scan > 0)
					mcvLargestScanTicks = McvIssuerLease.LargestScanTicks(scan);
			}

			return McvIssuerLease.Ticks(guard, Math.Max(0, mcvLargestScanTicks));
		}

		/// <summary>
		/// K1 (armed ask only): the plan's Via from the safe route, thinned with the MS-1 leg test (zones plus visible armed enemies along the straight leg,
		/// McvSafePolicyCA.SegmentClear) and never cut short. False = more than BotMcvPlan.MaxPlanVia waypoints remain: the field is not reachable on this ask.
		/// W1 (Fable, 3a review, binding before arming): a leg with a cell the MCV's locomotor cannot enter (terrain only: cliff, water) is not safe either,
		/// so the waypoint that bends around it stays. Rung 1 and rung 2 (3b) both thin through here.
		/// </summary>
		bool McvPlanVia(McvSafeContext ctx, Actor mcv, CPos site, List<CPos> route, out ImmutableArray<CPos> via, CPos? coveredEndpoint = null, bool allowEscape = false)
		{
			via = ImmutableArray<CPos>.Empty;
			if (route == null || route.Count == 0)
				return true;

			var threatCells = ctx.P(nameof(SquadManagerBotModuleCAInfo.AggTeamMcvAbortThreatCells));
			var threats = McvVisibleThreats(ctx.Now);
			// A checked, escorted endpoint can be contested. Exclude only its local enemy
			// cluster from waypoint thinning, while preserving all hard threat zones.
			if (coveredEndpoint is CPos covered)
			{
				var radiusSquared = (long)threatCells * threatCells;
				threats = threats.Where(t => (t - covered).LengthSquared > radiusSquared).ToList();
			}

			var passable = McvLegPassable(mcv);
			if (allowEscape)
				return McvViaThin.TryPlanVia(route, mcv.Location, site,
					(a, b) => McvSafePolicyCA.SegmentClear(a, b, ctx.Zones, ctx.Now, threats, threatCells, passable, allowEscape: true), out via);

			return McvViaThin.TryPlanVia(route, mcv.Location, site,
				(a, b) => McvSafePolicyCA.SegmentClear(a, b, ctx.Zones, ctx.Now, threats, threatCells, passable), out via);
		}

		/// <summary>W1: the MCV's terrain test for a leg cell (the locomotor's cell cost, actors ignored; off the map = not passable). Null without a locomotor.</summary>
		static Func<CPos, bool> McvLegPassable(Actor mcv)
		{
			var locomotor = mcv.TraitOrDefault<Mobile>()?.Locomotor;
			if (locomotor == null)
				return null;

			return cell => locomotor.MovementCostForCell(cell) != OpenRA.Mods.Common.Pathfinder.PathGraph.MovementCostForUnreachableCell;
		}

		/// <summary>The cells of the visible armed enemies (the abort guard's threat set, fog-honest), gathered at most once per tick and only for an armed ask with a route.</summary>
		List<CPos> McvVisibleThreats(int now)
		{
			if (mcvThreatTick == now)
				return mcvThreatCells;

			mcvThreatTick = now;
			mcvThreatCells.Clear();
			foreach (var a in world.ActorsHavingTrait<AttackBase>())
			{
				if (a.IsDead || !a.IsInWorld || a.Owner == null || a.Info.HasTraitInfo<HarvesterInfo>()
					|| player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy || !a.CanBeViewedByPlayer(player))
					continue;

				if (SquadManagerBotModuleCA.DisguiseFools(a, player.PlayerActor))
					continue;

				mcvThreatCells.Add(a.Location);
			}

			return mcvThreatCells;
		}
	}
}
