#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using OpenRA.Mods.CA.Traits.BotModules;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ARMY-ONE-ISSUER-01 B1 (row sq_rank_enforce; design 02 705f1711 + Fable review C1/N1-N3): where a squad-manager claim takes its units from, as far as the rank rule cares.
	/// Pool = the idle pool (unitsHangingAroundTheBase); OwnSquadPick = site 7 (ArbiterProtectOwn own_squad_pick, a squad unit for the own-base defence);
	/// Breaker = site 4 (the stalemate breaker's pool entries that sit in a squad). Same-owner relabels (pincer split, guerrilla release-then-claim) are never judged.
	/// </summary>
	public enum DutyTakeSite : byte { Pool, OwnSquadPick, Breaker, Repair }

	/// <summary>
	/// B1: what the release-present duty map holds for one unit: the duty, the team order Seq it serves (TeamPush / PincerArm / AllIn, and the order a guard lend went to;
	/// -1 = none), whether the claim was the active defence of a core under attack (R1), and the claim tick.
	/// </summary>
	public readonly record struct DutyHold(ArmyDuty Duty, int Seq, bool Core, int Since)
	{
		public const int NoSeq = -1;
	}

	/// <summary>
	/// B1 (row sq_rank_enforce): the take rule of design 02 section 1.2 as narrowed by Fable's condition C1. Pure and engine-free. A take is refused in exactly three cases:
	/// (1) site 7 picks a unit held by the ally defence (R2) and the own-base claim is not the R1 core defence;
	/// (2) the stalemate breaker (site 4) takes a unit held by a defender (effective rank 4 or better: own base, ally defence, a guard lend); it may take from every rank 5-7 holder,
	///     as today: its own stalemate verdict is the evidence the push is stuck (C1), so no second stall test;
	/// (3) a guard-lent unit is claimed by anything but its own open order (lend hand-over) or a defender (a draft-back, rank 2-3, which outranks the lend). A lend whose order closed
	///     goes back to the guard (N1): until the sweep has moved it, only a defender may take it.
	/// SQUAD-FIRE-01 adds a fourth, before all others: a unit in an active fire response (rank 4) is taken only by a defence of rank 1-3 or by the response itself.
	/// Apart from that one an all-in claim is never refused (F3). A pool take of an idle or unheld unit is always allowed. Everything else is today's behaviour.
	/// </summary>
	public static class DutyTakeRule
	{
		/// <summary>The learned TTL of a claim with no order and no known squad (registry sq.duty_claim_ttl_ticks, rank 103; N2/N3 of the design review): prior, safety floor, max.</summary>
		public const string TtlKnob = "sq.duty_claim_ttl_ticks";
		public const int TtlPrior = 1500;
		public const int TtlFloor = 250;
		public const int TtlMax = 6000;

		public static int ClampTtl(int ticks) => Math.Clamp(ticks, TtlFloor, TtlMax);

		/// <summary>
		/// Null = the take is allowed; otherwise the refusal reason of the duty_refuse row. <paramref name="claimantSeq"/> is the order Seq of a team claim (-1 = none),
		/// <paramref name="holderStale"/> says the holder's claim no longer stands (see <see cref="Stale"/>).
		/// </summary>
		public static string Refuse(DutyTakeSite site, ArmyDuty claimant, bool claimantCore, int claimantSeq, DutyHold holder, bool holderStale)
		{
			if (holder.Duty == ArmyDuty.FireResponse && !holderStale)
				return SquadFireRulesCA.RankBlocks(claimant, claimantCore) ? "fire_response" : null;

			// F3: apart from a fire response (above) an all-in is never refused here (its own ledger row sq_all_in_ledger comes later).
			if (claimant == ArmyDuty.AllIn)
				return null;

			if (holder.Duty == ArmyDuty.None || holder.Duty == ArmyDuty.Idle)
				return null;

			// (3) a guard lend: the order it went to takes it, a defender may draft it back, nobody else.
			if (holder.Duty == ArmyDuty.GuardLend)
			{
				if (!holderStale && claimantSeq != DutyHold.NoSeq && claimantSeq == holder.Seq && (claimant == ArmyDuty.TeamPush || claimant == ArmyDuty.PincerArm))
					return null;

				if (DutyArbiter.EffectiveRank(claimant, claimantCore) < ArmyDutyLedger.Rank(ArmyDuty.GuardLend))
					return null;

				return holderStale ? "lend_closed" : "lent_to_order";
			}

			// Any other stale claim (its order closed, its squad no longer lists the unit, or its TTL ran out) holds nothing.
			if (holderStale)
				return null;

			switch (site)
			{
				case DutyTakeSite.OwnSquadPick:
					// (1) the own-base defence takes from a squad unless that squad defends an ally; the R1 core defence takes it all the same.
					return holder.Duty == ArmyDuty.AllyDefend && !claimantCore ? "ally_defend" : null;

				case DutyTakeSite.Breaker:
					// (2) C1: the breaker takes from rank 5-7 holders, never from a defender.
					return DutyArbiter.EffectiveRank(holder.Duty, holder.Core) <= ArmyDutyLedger.Rank(ArmyDuty.GuardLend) ? "defender" : null;

				case DutyTakeSite.Repair:
					// (4) REPAIR-USE-01: a repair take never takes a defender (own base, ally defence, the core defence). A guard lend and a fire responder are
					// refused above: a responder goes to repair only when its own response gives it up. The claimant is ArmyDuty.Idle: repair has no rank of its own.
					return DutyArbiter.EffectiveRank(holder.Duty, holder.Core) <= ArmyDutyLedger.Rank(ArmyDuty.OwnBaseDefend) ? "defender" : null;

				default:
					return null;
			}
		}

		/// <summary>
		/// N1 stale test, cheap inputs only: a team or lend claim (Seq set) is stale once its order is no longer the live order with that Seq; a squad claim once its squad no
		/// longer lists the unit; a claim with neither (no Seq, no known squad) once it is older than the learned TTL. Activities are never scanned.
		/// </summary>
		public static bool Stale(DutyHold holder, bool orderLive, bool squadKnown, bool squadStillLists, int now, int ttlTicks)
		{
			if (holder.Seq != DutyHold.NoSeq)
				return !orderLive;

			if (squadKnown)
				return !squadStillLists;

			return now - holder.Since > ClampTtl(ttlTicks);
		}
	}
}
