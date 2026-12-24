#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("Scope generic protection release and retasking to the current guard's asset and contact.")]
		public readonly bool GuardReleaseScope = false;
	}

	public static partial class AblationIds
	{
		public const string GuardReleaseScope01 = "guard_release_scope_01";
	}

	public partial class SquadManagerBotModuleCA
	{
		SquadCA releaseScopeGuard;
		Actor releaseScopeVictim;
		CPos releaseScopeCell;
		BotProtectionRequest? releaseScopeRequest;
		int releaseScopeNextCheck;
		AblationLatch ablateGuardReleaseScope;

		bool GuardReleaseScopeOn => Info.GuardReleaseScope && !ablateGuardReleaseScope.Off(Player, AblationIds.GuardReleaseScope01);

		bool HasGuardReleaseScope(SquadCA guard) => guard != null && guard.IsValid && ReferenceEquals(releaseScopeGuard, guard);

		internal bool GuardReleaseScopeApplies(SquadCA guard) => GuardReleaseScopeOn && Info.ProtectionIdleDissolveTicks > 0
			&& HasGuardReleaseScope(guard) && !ReferenceEquals(guard, m13ResponseSquad) && !guard.M13Response
			&& allyDefendOpen == null && allyAssistOpen == null;

		CPos GuardReleaseAsset => releaseScopeVictim is { IsInWorld: true, IsDead: false }
			&& (releaseScopeVictim.Owner == Player || releaseScopeVictim.CanBeViewedByPlayer(Player)) ? releaseScopeVictim.Location : releaseScopeCell;

		void BindGuardReleaseScope(SquadCA guard, CPos cell, Actor victim = null, BotProtectionRequest? request = null)
		{
			if (!GuardReleaseScopeOn || guard == null || ReferenceEquals(guard, m13ResponseSquad) || guard.M13Response)
				return;

			var sameGuard = ReferenceEquals(releaseScopeGuard, guard);
			var sameAsset = sameGuard && (victim != null && ReferenceEquals(releaseScopeVictim, victim)
				|| victim == null && releaseScopeVictim == null && releaseScopeCell == cell
				|| request is { } next && releaseScopeRequest is { } old && old.Episode.IsKnown && old.Episode == next.Episode);
			if (!sameAsset)
			{
				protectionQuietSinceTick = -1;
				releaseScopeNextCheck = World.WorldTick;
			}

			releaseScopeGuard = guard;
			releaseScopeCell = cell;
			releaseScopeVictim = victim;
			releaseScopeRequest = request;
		}

		bool GuardScopedEscortLive => releaseScopeRequest is { } escort && escort.ExpiresTick > World.WorldTick;

		bool GuardScopedMayRetask(SquadCA guard)
		{
			if (protectionQuietSinceTick < 0 || GuardScopedEscortLive || guard.IsTargetValid && guard.IsTargetVisible)
				return false;

			var leader = guard.Units[0].Actor;
			return FindClosestEnemy(leader, WDist.FromCells(Info.ProtectionScanRadius)) == null
				&& GuardReleaseBlocker(guard, GuardReleaseAsset, quiet: true) == null;
		}

		bool GuardScopedPrepositionThreat(BotPredictedThreat threat, SquadCA guard, ref bool? mayRetask)
		{
			if (GuardScopedEscortLive || !GuardScopedThreatMatches(threat, threat.Target))
				return false;

			return threat.Target == GuardReleaseAsset || (mayRetask ??= GuardScopedMayRetask(guard)) == true;
		}

		void NoteGuardReleasePreposition(SquadCA guard, BotPredictedThreat? threat, BotProtectionRequest? request)
		{
			if (request is { } protection)
				BindGuardReleaseScope(guard, protection.Location, request: protection);
			else if (threat is { } attack && (!HasGuardReleaseScope(guard) || attack.Target != GuardReleaseAsset))
			{
				if (guard.ProtectAnchor.HasValue)
				{
					guard.ProtectAnchor = attack.Target;
					guard.ProtectAnchorIsField = false;
				}

				BindGuardReleaseScope(guard, attack.Target);
			}
		}

		void NoteGuardReleaseHit(SquadCA guard, Actor victim, bool replace)
		{
			if (!GuardReleaseScopeOn || guard == null || allyDefendOpen != null || allyAssistOpen != null || victim == null || victim.OccupiesSpace == null || !victim.IsInWorld
				|| victim.Owner != Player && !victim.CanBeViewedByPlayer(Player))
				return;

			if (HasGuardReleaseScope(guard))
			{
				if (ReferenceEquals(releaseScopeVictim, victim) || victim.Location == GuardReleaseAsset)
					protectionQuietSinceTick = -1;

				if (!replace || releaseScopeRequest is { } escort && escort.ExpiresTick > World.WorldTick)
					return;
			}

			BindGuardReleaseScope(guard, victim.Location, victim);
		}

		void ClearGuardReleaseScope()
		{
			releaseScopeGuard = null;
			releaseScopeVictim = null;
			releaseScopeRequest = null;
			releaseScopeNextCheck = 0;
			protectionQuietSinceTick = -1;
		}

		public static bool GuardReleaseThreatMatches(BotPredictedThreat threat, CPos asset, int maxEta, int minValue, int now, int maxAge) =>
			threat.Target == asset && threat.EtaTicks <= maxEta && threat.Value >= minValue
				&& threat.PredictedAtTick <= now && (long)now - threat.PredictedAtTick <= maxAge;

		bool GuardScopedThreatMatches(BotPredictedThreat threat, CPos asset) =>
			GuardReleaseThreatMatches(threat, asset, Info.PrepositionMaxEtaTicks, Info.PrepositionMinThreatValue,
				World.WorldTick, Info.ProtectionIdleDissolveTicks);

		public static bool GuardReleaseRequestMatches(CPos asset, BotProtectionRequest? bound, BotProtectionRequest candidate) =>
			bound is { } old && old.Episode.IsKnown ? candidate.Episode == old.Episode : candidate.Location == asset;

		BotProtectionRequest? SelectGuardScopedRequest(SquadCA guard)
		{
			if (!GuardReleaseScopeApplies(guard))
				return SelectProtectionRequest();

			if (!Info.UseProtectionRequests || protectionRequestProviders is not { Length: > 0 })
				return null;

			var asset = GuardReleaseAsset;
			return SelectProtectionRequest(protectionRequestProviders.SelectMany(p => p.ProtectionRequests ?? [])
				.Where(r => GuardReleaseRequestMatches(asset, releaseScopeRequest, r)), World.WorldTick, Info.PrepositionMinThreatValue);
		}

		internal bool ShouldReleaseScopedDefenders(SquadCA guard, bool rallyHeld, bool quiet)
		{
			// GUARD-FAR-ASSET-01: an asset that is lost or no longer ours ends the guard at once.
			if (AttackNetAssetLost(guard))
			{
				GuardReleaseScopeRow(guard, GuardReleaseAsset, "asset_lost", true, rallyHeld, 0);
				return true;
			}

			if (!quiet)
				protectionQuietSinceTick = -1;

			var now = World.WorldTick;
			if (now < releaseScopeNextCheck)
				return false;

			releaseScopeNextCheck = now + System.Math.Max(1, Info.ProtectInterval);

			var asset = GuardReleaseAsset;
			var blocker = GuardReleaseBlocker(guard, asset, quiet);
			if (blocker != null)
			{
				protectionQuietSinceTick = -1;
				GuardReleaseScopeRow(guard, asset, blocker, false, rallyHeld, 0);
				return false;
			}

			if (protectionQuietSinceTick < 0)
				protectionQuietSinceTick = now;

			var quietTicks = now - protectionQuietSinceTick;
			var release = quietTicks >= Info.ProtectionIdleDissolveTicks;
			GuardReleaseScopeRow(guard, asset, release ? "none" : "quiet_window", release, rallyHeld, quietTicks);
			return release;
		}

		string GuardReleaseBlocker(SquadCA guard, CPos asset, bool quiet)
		{
			if (CoreUnderAttackNow)
				return "core_emergency";

			if (!quiet)
				return "guard_contact";

			if (GuardScopedEscortLive)
				return "escort_lease";

			if (SelectGuardScopedRequest(guard).HasValue)
				return "asset_request";

			foreach (var actor in World.FindActorsInCircle(World.Map.CenterOfCell(asset), WDist.FromCells(Info.DefendAllyAttackerScanCells)))
				if (IsValidEnemyUnit(actor) && IsNotHiddenUnit(actor) && actor.Info.HasTraitInfo<AttackBaseInfo>())
					return "seen_near_asset";

			if (Info.PrepositionDefence && threatPredictionProviders != null)
				foreach (var provider in threatPredictionProviders)
					foreach (var prediction in provider.PredictedThreats)
						if (GuardScopedThreatMatches(prediction, asset))
							return "asset_prediction";

			return null;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void GuardReleaseScopeRow(SquadCA guard, CPos asset, string blocker, bool released, bool rallyHeld, int quietTicks)
		{
#if CAMEO_DEV_LOGGING
			if (!DecisionLogOn)
				return;

			long held = 0;
			foreach (var unit in guard.Units)
				held += UnitValue(unit.Actor);

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", World.WorldTick, ModuleId).Int("seat", DecisionSeat)
				.Str("topic", "guard_release_scope").Str("decision", released ? "release" : "hold")
				.Str("blocker", blocker).Str("guard", guard.Type.ToString()).Long("guard_leader", guard.Units[0].Actor.ActorID)
				.Int("ax", asset.X).Int("ay", asset.Y).Long("asset_actor", releaseScopeVictim?.ActorID ?? 0)
				.Long("held_value", held).Int("quiet_ticks", quietTicks).Bool("rally_held", rallyHeld));
#endif
		}
	}
}
