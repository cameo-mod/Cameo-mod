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
using System.Collections.Immutable;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule
	{
		const int McvGraceVisits = 2;
		const int McvGraceTicks = 72;
		const int McvGraceLocalRadius = 3;
		const int McvGraceAnnulusChecks = 12;
		const int McvGraceNoCellBackoffTicks = 12;

		sealed class McvGraceAttempt
		{
			public int Token;
			public int Field = -1;
			public CPos? Centre;
			public bool Ordered;
			public BotMcvPlanOutcome? Terminal;
			public int TerminalTick;
			public int RetryAfter;
			public int RecoveryTick = -1;
			public int Deferrals;
			public int FieldVisits;
			public bool LocalMoveProposed;
			public bool LocalMoveIssued;
#if CAMEO_DEV_LOGGING
			public bool LocalBlockedLogged;
#endif
			public readonly HashSet<int> Examined = new();
			public readonly List<McvGraceCandidate> Certified = new();
		}

		readonly record struct McvGraceCandidate(FieldScore Field, CPos Cell, ImmutableArray<CPos> Via, int Length, bool EnemyHalf, bool AllyExcluded);
		Dictionary<uint, McvGraceAttempt> mcvGrace;
		AblationLatch ablateMcvGrace;
		int nextMcvGraceToken;

		bool McvGraceOn => Info.McvGrace01 && !IsTraitDisabled && McvSingleIssuerArmed && !ablateMcvGrace.Off(player, AblationIds.McvGrace01);

		bool WantsMcvGrace(Actor mcv) => McvGraceOn && mcv != null && mcv.Info.HasTraitInfo<MobileInfo>()
			&& RoleOf(mcv.Info) != McvRole.BaseBuilding;

		/// <summary>After the first confirmed failure, allow only the fixed owner-visit and absolute-tick deferrals.</summary>
		public static bool McvGraceMayDefer(int failedAt, int now, int usedVisits) =>
			failedAt >= 0 && now >= failedAt && (long)now - failedAt < McvGraceTicks && usedVisits >= 0 && usedVisits < McvGraceVisits;

		int NewMcvGraceToken()
		{
			nextMcvGraceToken = nextMcvGraceToken == int.MaxValue ? 1 : nextMcvGraceToken + 1;
			return nextMcvGraceToken;
		}

		BotMcvPlan McvGraceAnswer(Actor mcv)
		{
			var id = mcv.ActorID;
			var now = world.WorldTick;
			mcvGrace ??= new();
			if (!mcvGrace.TryGetValue(id, out var state))
				mcvGrace.Add(id, state = new McvGraceAttempt());

			if (state.Terminal is { } terminal)
			{
				state.Terminal = null;
				state.Token = 0;
				state.Ordered = false;
				state.LocalMoveProposed = false;
				if (terminal is BotMcvPlanOutcome.Lost or BotMcvPlanOutcome.Deployed)
					return BotMcvPlan.Deferred();

				if (state.Field >= 0)
				{
					if (terminal == BotMcvPlanOutcome.Revoked)
						LeaseObserved((int)McvLeaseEnd.Abort, id, state.Field, default);

					parkedUntil[state.Field] = now + Info.ParkTicks;
					state.Examined.Add(state.Field);
					state.Certified.RemoveAll(candidate => candidate.Field.Index == state.Field);
				}

				var outer = mcvPlanCapture;
				mcvPlanCapture = mcv;
				try
				{
					ReleaseMcvLease(id);
					ReleaseTeamClaimOnAbort(id);
				}
				finally
				{
					mcvPlanCapture = outer;
				}

				mcvPending.Remove(id);
				state.RecoveryTick = state.RecoveryTick < 0 ? state.TerminalTick : state.RecoveryTick;
			}

			if (state.Token != 0)
				return BotMcvPlan.Deferred();
			if (now < state.RetryAfter && McvGraceMayDefer(state.RecoveryTick, now, state.Deferrals))
			{
				state.Deferrals++;
				return BotMcvPlan.Deferred();
			}

			if (state.RecoveryTick < 0)
			{
				var normal = McvNormalAnswer(mcv);
				if (normal.Kind == BotMcvPlanKind.FieldSite && normal.Cell is CPos centre)
				{
					state.Centre = centre;
					state.Field = mcvLeases.Holds(id) ? mcvLeases.FieldOf(id)
						: LastScores.Where(f => f.Center == centre).Select(f => (int?)f.Index).FirstOrDefault() ?? -1;
					state.Token = NewMcvGraceToken();
					return BotMcvPlan.FieldSiteWithRejection(centre, normal.Via, state.Token);
				}

				state.RecoveryTick = now;
			}

			if (DeployProfile(mcv) is not { } profile || mcv.TraitOrDefault<Mobile>() is not { } mobile)
				return BotMcvPlan.NoLegalSite();

			var zones = McvLadderZones(now);
			if (McvGraceMayDefer(state.RecoveryTick, now, state.FieldVisits) && Info.DriveMcvSite && scoresBuilt)
			{
				state.FieldVisits++;
				var moreFields = McvGraceSearchFields(mcv, mobile, state, profile, zones, now);
				if (moreFields && state.Deferrals < McvGraceVisits && state.FieldVisits < McvGraceVisits)
				{
					state.Deferrals++;
					return BotMcvPlan.Deferred();
				}
			}

			var reserved = state.Certified.Count == 0 ? null : McvReservationCenters(id);
			foreach (var candidate in state.Certified.OrderBy(c => c.EnemyHalf).ThenBy(c => c.AllyExcluded)
				.ThenBy(c => c.Length).ThenBy(c => c.Field.Index).ThenBy(c => c.Cell.X).ThenBy(c => c.Cell.Y))
			{
				if (!LastScores.Any(f => f.Index == candidate.Field.Index && f.Center == candidate.Field.Center)
					|| YardFieldBlocked(mcv, candidate.Field.Center)
					|| TakenByMcvSite(candidate.Field.Center, reserved, McvReservationRadius())
					|| !McvLadderCellOk(mcv, candidate.Cell, profile, zones, now, false)
					|| !McvGraceLegsClear(mcv, candidate.Cell, candidate.Via, zones, now)
					|| !TryPublishLeaseClaim(mcv, candidate.Field.Center))
					continue;

				if (Info.FieldCoverage)
				{
					mcvLeases.Grant(id, candidate.Field.Index, candidate.Field.Center, mcv.Location, now);
					LeaseObserved(0, id, candidate.Field.Index, candidate.Field.Center);
				}

				McvSafeIssue(mcv, candidate.Field.Index, null);
				LastMcvSite = candidate.Field.Center;
				state.Field = candidate.Field.Index;
				state.Centre = candidate.Field.Center;
				state.Token = NewMcvGraceToken();
				return BotMcvPlan.RecoverAtField(candidate.Cell, candidate.Field.Center, candidate.Via, state.Token);
			}

			state.Certified.Clear();
			state.FieldVisits = McvGraceVisits;
			state.Field = -1;
			state.Centre = null;
			(CPos? Cell, ImmutableArray<CPos> Via) local = state.LocalMoveIssued
				? (McvLadderCellOk(mcv, mcv.Location, profile, zones, now, false) ? (CPos?)mcv.Location : null, ImmutableArray<CPos>.Empty)
				: McvGraceLocal(mcv, mobile, profile, zones, now);
			if (local.Cell is not CPos cell)
			{
#if CAMEO_DEV_LOGGING
				if (!state.LocalBlockedLogged)
				{
					state.LocalBlockedLogged = true;
					Log.Write("debug", $"AI ({player.ClientIndex}): mcv_grace actor={id} outcome=local_deploy_blocked crawl_deadline=unavailable tick={now}");
				}
#endif
				return BotMcvPlan.NoLegalSite();
			}

			McvSafeIssue(mcv, -1, null);
			state.LocalMoveProposed = cell != mcv.Location;
			state.Token = NewMcvGraceToken();
			return BotMcvPlan.DeployHere(cell, local.Via, state.Token);
		}

		// The receipt callback records the matching manager outcome. Claim and lease settlement stay with the next owner visit.
		bool CaptureMcvGraceReceipt(uint id, in BotMcvPlan plan, BotMcvPlanOutcome outcome, BotMcvPlanRejection rejection)
		{
			if (plan.Token == 0 || mcvGrace == null || !mcvGrace.TryGetValue(id, out var state) || state.Token != plan.Token || state.Terminal.HasValue)
				return plan.Token != 0 && McvGraceOn;

			if (outcome == BotMcvPlanOutcome.Ordered)
			{
				state.Ordered = true;
				state.LocalMoveIssued |= state.LocalMoveProposed;
			}
			else if (state.Ordered || outcome == BotMcvPlanOutcome.Rejected)
			{
				state.Terminal = outcome;
				state.TerminalTick = world.WorldTick;
				if (rejection == BotMcvPlanRejection.NoDeployCell)
					state.RetryAfter = state.TerminalTick + McvGraceNoCellBackoffTicks;
			}

			return true;
		}

		bool McvGraceSearchFields(Actor mcv, Mobile mobile, McvGraceAttempt state,
			(ActorInfo Info, BuildingInfo Building, CVec Offset) profile, IReadOnlyList<McvThreatZone> zones, int now)
		{
			var safe = McvSafeBegin();
			var expand = ExpandContext();
			var reserved = McvReservationCenters(mcv.ActorID);
			var radius = McvReservationRadius();
			var current = mcv.Location;
			var fields = LastScores
				.Where(f => !state.Examined.Contains(f.Index) && state.Centre != f.Center && !YardFieldBlocked(mcv, f.Center)
					&& (!parkedUntil.TryGetValue(f.Index, out var until) || now >= until)
					&& !TakenByMcvSite(f.Center, reserved, radius) && !McvSafePolicyCA.InZone(f.Center, zones, now))
				.Select(f => (Field: f, EnemyHalf: safe != null && McvSafeCellInEnemyHalf(safe, f.Center, -1),
					AllyExcluded: expand is { AllyExclusion: true } && ExpandFixPolicy.AllyExcluded(f.Center,
						expand.AllyYards, expand.AllyRefineries, expand.ReservationRadius, Info.ClaimRadiusCells)))
				.OrderBy(f => f.EnemyHalf).ThenBy(f => f.AllyExcluded).ThenBy(f => (f.Field.Center - current).LengthSquared)
				.ThenBy(f => f.Field.Index).Take(McvLadderCA.FieldRouteTries + 1).ToArray();
			var annulus = deployAnnulus ??= DeployAnnulusRadii();
			foreach (var option in fields.Take(McvLadderCA.FieldRouteTries))
			{
				var field = option.Field;
				state.Examined.Add(field.Index);
				foreach (var cell in world.Map.FindTilesInAnnulus(field.Center, annulus.Min, annulus.Max).Take(McvGraceAnnulusChecks))
				{
					if (!McvLadderCellOk(mcv, cell, profile, zones, now, false))
						continue;

					if (mobile.PathFinder is not PathFinder finder)
						break;

					OpenRA.Mods.CA.Traits.SafeRouteCA.CountPlain(mcv.Owner);
#if CAMEO_DEV_LOGGING
					var routeStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
					var path = finder.FindPathToTargetCell(mcv, new[] { mobile.ToCell }, cell, BlockedByActor.Immovable, laneBias: false);
#if CAMEO_DEV_LOGGING
					OpenRA.Mods.CA.Traits.SafeRouteCA.RecordSince(mcv.Owner, "mcv_grace", routeStart);
#endif
					if (path == null || path.Count == 0)
						break;

					path.Reverse();
					if (McvSafePolicyCA.PathCrossesZone(path, zones, now))
						break;

					var samples = McvSafePolicyCA.Waypoints(path, BotMcvPlan.MaxPlanVia);
					var passable = McvLegPassable(mcv);
					if (McvViaThin.TryPlanVia(samples, current, cell,
						(a, b) => McvSafePolicyCA.SegmentClear(a, b, zones, now, null, 0, passable), out var via)
						&& McvGraceLegsClear(mcv, cell, via, zones, now))
						state.Certified.Add(new McvGraceCandidate(field, cell, via, path.Count, option.EnemyHalf, option.AllyExcluded));

					break;
				}
			}

			return fields.Length > McvLadderCA.FieldRouteTries;
		}

		static bool McvGraceLegsClear(Actor mcv, CPos cell, ImmutableArray<CPos> via, IReadOnlyList<McvThreatZone> zones, int now)
		{
			var source = mcv.Location;
			if (mcv.TraitOrDefault<Mobile>() is not { } mobile)
				return false;

			bool Passable(CPos target) => mobile.CanEnterCell(target, mcv, BlockedByActor.Immovable);
			foreach (var waypoint in via)
			{
				if (!McvSafePolicyCA.SegmentClear(source, waypoint, zones, now, null, 0, Passable))
					return false;
				source = waypoint;
			}

			return McvSafePolicyCA.SegmentClear(source, cell, zones, now, null, 0, Passable);
		}

		(CPos? Cell, ImmutableArray<CPos> Via) McvGraceLocal(Actor mcv, Mobile mobile,
			(ActorInfo Info, BuildingInfo Building, CVec Offset) profile, IReadOnlyList<McvThreatZone> zones, int now)
		{
			var origin = mcv.Location;
			if (McvLadderCellOk(mcv, origin, profile, zones, now, false))
				return (origin, ImmutableArray<CPos>.Empty);

			var parents = new Dictionary<CPos, CPos> { [origin] = origin };
			var wave = new List<CPos> { origin };
			var next = new List<CPos>();
			for (var depth = 1; depth <= BotMcvPlan.MaxPlanVia + 1 && wave.Count > 0; depth++)
			{
				foreach (var source in wave)
					foreach (var direction in CVec.Directions)
					{
						var cell = source + direction;
						if ((cell - origin).LengthSquared > McvGraceLocalRadius * McvGraceLocalRadius
							|| parents.ContainsKey(cell) || !world.Map.Contains(cell) || McvSafePolicyCA.InZone(cell, zones, now)
							|| mobile.Locomotor.MovementCostToEnterCell(mcv, source, cell, BlockedByActor.Immovable, mcv, true)
								== PathGraph.MovementCostForUnreachableCell)
							continue;

						parents.Add(cell, source);
						next.Add(cell);
					}

				foreach (var cell in next.OrderBy(c => c.X).ThenBy(c => c.Y))
				{
					if (!McvLadderCellOk(mcv, cell, profile, zones, now, false))
						continue;

					var waypoints = new List<CPos>();
					for (var step = parents[cell]; step != origin; step = parents[step])
						waypoints.Add(step);
					waypoints.Reverse();
					return (cell, waypoints.ToImmutableArray());
				}

				wave.Clear();
				(wave, next) = (next, wave);
			}

			return (null, ImmutableArray<CPos>.Empty);
		}
	}
}
