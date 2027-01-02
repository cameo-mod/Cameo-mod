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
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public readonly record struct YardArrivalFailures(int Failures, int BlockedUntil, int NextStrike)
	{
		public bool Blocked(int tick) => tick < BlockedUntil || tick < NextStrike;

		public YardArrivalFailures Failed(int tick)
		{
			if (Blocked(tick) || tick < NextStrike)
				return this;

			var failures = BlockedUntil != 0 ? 1 : Failures + 1;
			return failures < 3 ? new(failures, 0, tick + 250) : new(0, tick + 1500, tick + 250);
		}
	}

	public static class YardSiteSafeCA
	{
		public static bool SameFieldArrival(CPos planned, CPos actual, CPos? expectedField, CPos? actualField) =>
			planned == actual || (expectedField.HasValue && expectedField == actualField);

		public static bool Covered(long ownGround, long seenThreat) => ownGround >= seenThreat;
	}

	public partial class ExpansionPlannerBotModule : IBotYardSiteSafetyProvider
	{
		readonly Dictionary<uint, Dictionary<CPos, YardArrivalFailures>> yardArrivalFailures = [];
		readonly Dictionary<CPos, (long Own, long Seen)> yardCoverAt = [];
		static readonly BitSet<TargetableType> YardGroundTypes = new("Ground");
		AblationLatch ablateYardBinding;
		int yardCoverTick = -1;

		bool YardBindingOn => Info.YardSiteSafe01A && !IsTraitDisabled && !ablateYardBinding.Off(player, AblationIds.YardSiteSafe01A);

		bool YardUsesArrivalStrikes(Actor mcv) => YardBindingOn && ownYardCells.Count > 0 && RoleOf(mcv.Info) == McvRole.Expansion;

		bool IBotYardSiteSafetyProvider.BoundsYardDeployment(Actor mcv) => YardUsesArrivalStrikes(mcv);
		bool IBotYardSiteSafetyProvider.YardFieldBlocked(Actor mcv, CPos field) => YardFieldBlocked(mcv, field);

		bool YardFieldBlocked(Actor mcv, CPos field) =>
			YardBindingOn && yardArrivalFailures.TryGetValue(mcv.ActorID, out var fields)
				&& fields.TryGetValue(field, out var failure) && failure.Blocked(world.WorldTick);

		void IBotYardSiteSafetyProvider.NoteYardArrivalFailure(Actor mcv, CPos field)
		{
			if (!yardArrivalFailures.TryGetValue(mcv.ActorID, out var fields))
				yardArrivalFailures.Add(mcv.ActorID, fields = []);

			fields[field] = fields.GetValueOrDefault(field).Failed(world.WorldTick);
			mcvHandout = (-1, 0);
			mcvLeases.Release(mcv.ActorID);
			ReleaseLeaseClaim(mcv.ActorID);
			ReleaseTeamClaimOnAbort(mcv.ActorID);
			mcvPending.Remove(mcv.ActorID);
		}

		CPos? YardServingField(CPos cell)
		{
			var annulus = deployAnnulus ??= DeployAnnulusRadii();
			var best = annulus.Max * annulus.Max + 1;
			CPos? center = null;
			foreach (var f in LastScores)
			{
				var distance = (f.Center - cell).LengthSquared;
				if (distance < best)
				{
					best = distance;
					center = f.Center;
				}
			}

			return center;
		}

		bool IBotYardSiteSafetyProvider.YardArrivalAllowed(Actor mcv, CPos planned, CPos? field, CPos actual, out bool covered)
		{
			covered = false;
			if (!YardSiteSafeCA.SameFieldArrival(planned, actual, field, planned == actual ? null : YardServingField(actual)))
				return false;

			var (own, seen) = YardCover(actual);
			covered = YardSiteSafeCA.Covered(own, seen);
			return !McvSafePolicyCA.InZone(actual, McvLadderZones(world.WorldTick), world.WorldTick)
				&& (!YardSiteSelectionOn || YardSelectionAllowsArrival(mcv, actual, own, seen));
		}

		(long Own, long Seen) YardCover(CPos cell)
		{
			if (yardCoverTick != world.WorldTick)
			{
				yardCoverTick = world.WorldTick;
				yardCoverAt.Clear();
			}

			if (yardCoverAt.TryGetValue(cell, out var cached))
				return cached;

			var safety = self.TraitsImplementing<IBotMcvSafetyPolicy>().FirstOrDefault(t => t.McvSafeEnabled);
			var radius = safety?.McvSafeParam(nameof(SquadManagerBotModuleCAInfo.AggTeamMcvAbortThreatCells)) ?? Info.ReachCells;
			long own = 0, seen = 0;
			foreach (var a in world.FindActorsInCircle(world.Map.CenterOfCell(cell), WDist.FromCells(Math.Max(1, radius))))
			{
				if (a.IsDead || !a.IsInWorld || !a.Info.HasTraitInfo<AttackBaseInfo>())
					continue;

				if (SquadManagerBotModuleCA.DisguiseFools(a, player.PlayerActor))
					continue;

				if (a.Owner == player)
				{
					if (a.Info.HasTraitInfo<MobileInfo>() && !a.Info.HasTraitInfo<AircraftInfo>() && YardHitsGround(a.Info))
						own += Math.Max(1, a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0);
				}
				else if (player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy && a.CanBeViewedByPlayer(player) && YardHitsGround(a.Info))
					seen += Math.Max(1, a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0);
			}

			cached = (own, seen);
			yardCoverAt[cell] = cached;
			return cached;
		}

		static bool YardHitsGround(ActorInfo actor) =>
			actor.TraitInfos<ArmamentInfo>().Any(a => a.WeaponInfo?.IsValidTarget(YardGroundTypes) == true);

		bool IBotYardSiteSafetyProvider.YardDamageCovered(Actor mcv)
		{
			var (own, seen) = YardCover(mcv.Location);
			return YardSiteSafeCA.Covered(own, seen);
		}

		bool IBotYardSiteSafetyProvider.YardAtHome(Actor mcv)
		{
			var radius = Info.ReachCells;
			return ownYardCells.Any(c => (c - mcv.Location).LengthSquared <= radius * radius);
		}

		bool IBotYardSiteSafetyProvider.YardHomeThreatened(Actor mcv) => YardCover(mcv.Location).Seen > 0;

		bool IBotYardSiteSafetyProvider.TryYardHomeExit(Actor mcv, out CPos cell, out ImmutableArray<CPos> via)
		{
#if CAMEO_DEV_LOGGING
			using var timing = new SafeRouteCA.Observation(player, "mcv_yard_home_exit");
#endif
			cell = mcv.Location;
			via = ImmutableArray<CPos>.Empty;
			if (DeployProfile(mcv) is not { } profile || ownYardCells.Count == 0)
				return false;

			var safe = McvSafeBegin();
			var mobile = mcv.TraitOrDefault<Mobile>();
			var zones = Array.Empty<McvThreatZone>();
			var now = world.WorldTick;
			var canStay = McvLadderCellOk(mcv, cell, profile, zones, now, false);
			var best = canStay ? YardCover(cell).Seen : long.MaxValue;
			var yard = ownYardCells.OrderBy(c => (c - mcv.Location).LengthSquared).First();
			foreach (var candidate in world.Map.FindTilesInAnnulus(yard, 2, Math.Max(2, Info.ReachCells)).Take(32))
			{
				if (safe == null || mobile == null || pathFinder == null || candidate == mcv.Location
					|| !McvLadderCellOk(mcv, candidate, profile, safe.Zones, now, true))
					continue;

				var seen = YardCover(candidate).Seen;
				if (seen < best)
				{
					best = seen;
					cell = candidate;
				}
			}

			if (cell == mcv.Location)
				return canStay;

			if (safe != null && mobile != null && TryYardSafetyVia(mcv, mobile, safe, cell, out via))
				return true;

			cell = mcv.Location;
			return canStay;
		}

		bool IBotYardSiteSafetyProvider.TryYardRetreat(Actor mcv, out CPos home, out ImmutableArray<CPos> via)
		{
			home = default;
			via = ImmutableArray<CPos>.Empty;
			var safe = McvSafeBegin();
			var mobile = mcv.TraitOrDefault<Mobile>();
			if (safe == null || mobile == null || pathFinder == null || ownYardCells.Count == 0)
				return false;

			var yard = ownYardCells.OrderBy(c => (c - mcv.Location).LengthSquared).First();
			foreach (var cell in world.Map.FindTilesInAnnulus(yard, 2, Math.Max(2, Info.ReachCells)).Take(32))
			{
				if (cell == mcv.Location || !mobile.CanEnterCell(cell, null, BlockedByActor.Immovable)
					|| McvSafePolicyCA.InZone(cell, safe.Zones, safe.Now)
					|| !pathFinder.PathMightExistForLocomotorBlockedByImmovable(mobile.Locomotor, mcv.Location, cell))
					continue;

				if (!TryYardSafetyVia(mcv, mobile, safe, cell, out via, retreat: true))
					return false;

				home = cell;
				return true;
			}

			return false;
		}

		void IBotYardSiteSafetyProvider.NoteYardDeployment(Actor mcv, int serial, string phase, string issuer, CPos planned, CPos actual,
			CPos? field, string route, string cover)
		{
#if CAMEO_DEV_LOGGING
			var hub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub?.Decisions.Enabled != true)
				return;

			hub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "mcv_expansion")
				.Str("decision", "yard_site_safe").Int("seat", Array.IndexOf(world.Players, player)).Long("mcv_id", mcv.ActorID)
				.Int("plan", serial).Str("phase", phase).Str("issuer", issuer)
				.Int("planned_x", planned.X).Int("planned_y", planned.Y).Int("actual_x", actual.X).Int("actual_y", actual.Y)
				.Int("field_x", field?.X ?? -1).Int("field_y", field?.Y ?? -1).Str("route", route).Str("cover", cover));
#endif
		}
	}
}
