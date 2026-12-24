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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string PursuitRisk = "tp_pursuit_risk_02";
	}

	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("Require an observed, safe outbound and return corridor before extending a ground focus attack.")]
		public readonly bool TargetPrioPursuitRisk = false;
	}

	// Only the shared route owner may certify a chase. Charge the FOCUS world grant before lookup.
	// No search here. A missing grant, deferred quote or absent provider means unknown.
	public interface IBotPursuitQuote
	{
		bool TryReadWithWorldGrant(Actor own, CPos observedDestination, int tick, int horizon, out PursuitEvidence evidence);
	}

	public readonly record struct PursuitEvidence(int Tick, bool Complete, bool ReturnSafe, bool StaticThreat, bool MobileThreat)
	{
		public bool Safe(int now) => Tick == now && Complete && ReturnSafe && !StaticThreat && !MobileThreat;
	}

	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablatePursuit;
		IBotPursuitQuote pursuitQuote;
		bool pursuitBound;

		bool GuardPursuit => Info.TargetPrioPursuitRisk && TpLethalOn && CyclingOn &&
			!ablatePursuit.Off(Player, AblationIds.PursuitRisk);

		// A refused planner grant cannot renew an old out-of-range chase.
		bool StillStationary(Actor shooter, Actor target)
		{
			var distance = (target.CenterPosition - shooter.CenterPosition).HorizontalLength;
			foreach (var arm in ShooterOf(shooter).Arms)
				if (!arm.IsTraitDisabled && !arm.IsTraitPaused && arm.Weapon.IsValidAgainst(target, shooter)
					&& distance <= arm.MaxRange().Length && (arm.Weapon.MinRange == WDist.Zero || distance > arm.Weapon.MinRange.Length))
					return true;

			return false;
		}

		bool SafePursuit(Actor shooter, Actor target, int horizon, CyclingVisit visit)
		{
			if (visit == null || !visit.Fresh(target.ActorID, horizon))
				return false;

			if (!pursuitBound)
			{
				pursuitQuote = Player.PlayerActor.TraitsImplementing<IBotPursuitQuote>().FirstOrDefault();
				pursuitBound = true;
			}

			var tick = World.WorldTick;
			return pursuitQuote != null && pursuitQuote.TryReadWithWorldGrant(shooter, target.Location, tick, horizon, out var proof)
				&& proof.Safe(tick);
		}

#if CAMEO_DEV_LOGGING
		readonly record struct PursuitOrigin(int Squad, int Plan, int Tick, uint Target, int Rank, int Horizon, int Distance);
		internal void PursuitIssue(TargetPrioSquadState st, Actor member, Actor target, TargetPrioAssignReason pass)
		{
			if (!st.GuardPursuit || !DecisionLogOn)
				return;

			var s = ShooterOf(member);
			var secondary = pass == TargetPrioAssignReason.Secondary;
			s.Origin = new PursuitOrigin(st.Seq, st.LedgerPlan, World.WorldTick, target.ActorID, secondary ? 270 : 61,
				secondary ? st.SecondaryWindow : st.PrimaryWindow, (target.CenterPosition - member.CenterPosition).HorizontalLength);
			PursuitRow(member, s.Origin, "staged", -1);
		}

		void PursuitRow(Actor shooter, PursuitOrigin origin, string phase, int fire)
		{
			if (origin.Rank == 0 || !DecisionLogOn)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
				.Str("topic", "tp_pursuit").Int("seat", DecisionSeat).Int("squad", origin.Squad)
				.Int("plan", origin.Plan).Int("staged", origin.Tick).Long("shooter", shooter.ActorID)
				.Long("target", origin.Target).Int("rank", origin.Rank).Int("horizon", origin.Horizon)
				.Int("distance", origin.Distance).Str("phase", phase).Int("fire", fire));
		}
#endif
	}
}
