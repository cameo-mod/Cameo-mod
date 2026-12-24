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
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string FireRejoin = "squad_fire_rejoin_01";
	}

	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("After a marching squad steps out of unseen fire, let its surviving members regroup before advancing.")]
		public readonly bool SquadFireRejoin = false;

		[Desc("Maximum ticks before the arrived members return to normal march or regroup.")]
		public readonly int SquadFireRejoinWaitTicks = 250;
	}

	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateFireRejoin;

		void BeginRejoin(FireResponse response, CPos cell)
		{
			if (!Info.SquadFireRejoin || response.March == null || !SquadFireUnseenOn ||
				response.Unseen.Step is not (UnseenStep.Avoid or UnseenStep.Join) ||
				!ReferenceEquals(response.Squad?.FuzzyStateMachine?.CurrentState, response.March) ||
				response.March.Rejoining || ablateFireRejoin.Off(Player, AblationIds.FireRejoin))
				return;

			response.March.BeginRejoin(response.Squad, cell, response.HitTick,
				FireKnob("squad_fire.rejoin_wait_ticks", Info.SquadFireRejoinWaitTicks, 0, 750));
		}

		internal bool RejoinAlarm => CoreUnderAttackNow || StalemateUrgency?.StalemateHomeThreat == true;

		internal bool RejoinFireOwned(Actor a) => FireUnitsOwn(a);

		internal int RejoinValue(Actor a) => UnitValue(a);

		internal bool RejoinReady(int units, long value)
		{
			if (!WaveMinActive)
				return true;

			var bars = WaveMinBars();
			return units >= bars.Units && value >= bars.Value;
		}

#if CAMEO_DEV_LOGGING
		internal void LogRejoin(int hit, RejoinExit exit, int arrived, int eligible)
		{
			if (DecisionLogOn && decisionHub?.Decisions.Enabled == true)
				decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
					.Int("seat", DecisionSeat).Str("topic", "squad_fire").Str("decision", "return")
					.Int("hit_tick", hit).Str("reason", exit.ToString()).Int("arrived", arrived)
					.Int("eligible", eligible).Int("rejoined", exit == RejoinExit.Resume ? 1 : 0));
		}
#endif
	}

	public enum RejoinExit { Wait, Resume, Expired, BelowMinimum, Home, Replaced, Disbanded, StateLeft, StandOff, Unreachable }

	public struct FireRejoinClock
	{
		public bool Active { get; private set; }
		public long Deadline { get; private set; }

		public void Begin(int now, int wait)
		{
			if (Active)
				return;

			Active = true;
			Deadline = (long)now + Math.Clamp(wait, 0, 750);
		}

		public RejoinExit Decide(int now, int arrived, int eligible, bool enough)
		{
			if (eligible == 0)
				return RejoinExit.Disbanded;
			if (!enough)
				return RejoinExit.BelowMinimum;
			if (arrived == eligible)
				return RejoinExit.Resume;

			return now >= Deadline ? RejoinExit.Expired : RejoinExit.Wait;
		}

		public bool End(RejoinExit reason)
		{
			if (!Active || reason == RejoinExit.Wait)
				return false;

			this = default;
			return true;
		}
	}
}
