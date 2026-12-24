#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// ARMY-ONE-ISSUER-01 B1 (row sq_rank_enforce; design 02 705f1711, Fable review C1/N1-N3): the release-present unit -> duty map and the take rule (DutyTakeRule).
	// The DEV ledger (DutyLedger.cs) stays DEV-only and write-only; this map is written next to every ledger hook (and at the guard lend, N2) in every build, so a
	// decision is identical in DEV and release. Row off: nothing here writes, reads or allocates (every entry point returns at once), so every take is as before.
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateSqRankEnforce;

		// unit -> (the hold, the squad container that listed the unit when the claim was written; null = the pool or none). The container is the membership book's
		// (Members), so "the squad no longer lists the unit" is one Contains.
		readonly Dictionary<uint, (DutyHold Hold, object Squad)> dutyMap = new();

		// The units the guard lent to an order (N1: the sweep sends those of a closed order back to the guard). Small: one lend per order.
		readonly List<uint> dutyLent = new();
		readonly List<uint> dutyPruneScratch = new();
		readonly Dictionary<long, int> dutyRefuseLogged = new();
		int dutyMapPruneNext;
		int dutyClaimTtl = -1;

		/// <summary>B1: the takes this seat refused (all three kinds).</summary>
		public int DutyRefusals { get; private set; }

		/// <summary>B1 (row sq_rank_enforce): no dependency in code. Without a team order there is no lend, so a solo bot keeps only the site 7 and breaker rules.</summary>
		internal bool SqRankEnforceOn => Info.SqRankEnforce && !ablateSqRankEnforce.Off(Player, AblationIds.SqRankEnforce);

		// ---- the map writes (one per ledger hook; single-unit overloads so a release build allocates nothing per unit) ----

		bool DutyMapClaim(ArmyDuty duty, int seq, bool core, Actor unit)
		{
			if (unit == null || !DutyMayTakeFireResponse(unit, duty, core, seq, nameof(DutyMapClaim)))
				return false;

			if (duty != ArmyDuty.FireResponse && DetachFireMember(unit))
				dutyMap.Remove(unit.ActorID);

			if (SqRankEnforceOn)
			{
				Members.TryGet(unit, out var squad);
				dutyMap[unit.ActorID] = (new DutyHold(duty, seq, core, World.WorldTick), squad);
			}

			return true;
		}

		void DutyMapClaim(ArmyDuty duty, int seq, bool core, UnitWposWrapper unit) => DutyMapClaim(duty, seq, core, unit.Actor);

		void DutyMapClaim(ArmyDuty duty, int seq, bool core, IEnumerable<UnitWposWrapper> units)
		{
			if (!SqRankEnforceOn)
				return;

			foreach (var u in units)
				DutyMapClaim(duty, seq, core, u.Actor);
		}

		/// <summary>Back to the idle pool (R7): a hand-back, never a take.</summary>
		void DutyMapToPool(Actor unit)
		{
			if (unit == null)
				return;

			if (DetachFireMember(unit))
				dutyMap.Remove(unit.ActorID);

			if (SqRankEnforceOn)
				dutyMap[unit.ActorID] = (new DutyHold(ArmyDuty.Idle, DutyHold.NoSeq, false, World.WorldTick), null);
		}

		void DutyMapToPool(UnitWposWrapper unit) => DutyMapToPool(unit.Actor);

		void DutyMapToPool(IEnumerable<UnitWposWrapper> units)
		{
			if (!SqRankEnforceOn)
				return;

			foreach (var u in units)
				DutyMapToPool(u.Actor);
		}

		/// <summary>The unit left its duty and holds none (released, handed to another module).</summary>
		void DutyMapRelease(Actor unit)
		{
			if (unit != null && SqRankEnforceOn)
				dutyMap.Remove(unit.ActorID);
		}

		void DutyMapRelease(UnitWposWrapper unit) => DutyMapRelease(unit.Actor);

		/// <summary>N2: the guard lends a unit to order <paramref name="seq"/> (ArmyGuardLendTo): it holds GuardLend for that order until the order's claim takes it.</summary>
		void DutyMapLend(int seq, Actor unit)
		{
			if (unit == null || !SqRankEnforceOn)
				return;

			dutyMap[unit.ActorID] = (new DutyHold(ArmyDuty.GuardLend, seq, false, World.WorldTick), null);
			if (!dutyLent.Contains(unit.ActorID))
				dutyLent.Add(unit.ActorID);
		}

		// ---- the judge ----

		bool DutyOrderLive(int seq) => seq != DutyHold.NoSeq && teamLeadTeam?.Order is { } o && o.Seq == seq && !o.Cancelled;

		/// <summary>B1: the learned TTL of a claim with no order and no known squad, read once per game (registry sq.duty_claim_ttl_ticks, rank 103; the Info value is the prior).</summary>
		int DutyClaimTtl() => dutyClaimTtl >= 0 ? dutyClaimTtl
			: dutyClaimTtl = DutyTakeRule.ClampTtl(TeamLeadRaiderKnob(DutyTakeRule.TtlKnob, Info.SqDutyClaimTtlTicks, DutyTakeRule.TtlFloor, DutyTakeRule.TtlMax));

		/// <summary>N1: the claim no longer stands (its order closed, its squad no longer lists the unit, or the TTL ran out). Shared by the B1 judge and the B2 view.</summary>
		bool DutyStale(Actor unit, (DutyHold Hold, object Squad) entry) =>
			DutyTakeRule.Stale(entry.Hold, DutyOrderLive(entry.Hold.Seq), entry.Squad != null, entry.Squad is ISquadMemberContainer<Actor> held && Members.Contains(unit, held),
				World.WorldTick, DutyClaimTtl());

		/// <summary>
		/// B1: may this claim take the unit from its current holder? True when the row is off, the unit has no map entry, or DutyTakeRule allows it. A refusal leaves the unit
		/// where it is, is counted and writes one rate-limited decision row (topic duty_refuse).
		/// </summary>
		bool DutyMayTake(DutyTakeSite site, ArmyDuty claimant, bool claimantCore, int claimantSeq, Actor unit, string caller)
		{
			if (!DutyMayTakeFireResponse(unit, claimant, claimantCore, claimantSeq, caller))
				return false;

			if (unit == null || !SqRankEnforceOn || !dutyMap.TryGetValue(unit.ActorID, out var entry))
				return true;

			var hold = entry.Hold;
			var why = DutyTakeRule.Refuse(site, claimant, claimantCore, claimantSeq, hold, DutyStale(unit, entry));
			if (why == null)
				return true;

			DutyRefusals++;
			DutyRefuseRow(site, claimant, claimantSeq, hold, why, unit, caller);
			return false;
		}

		bool DutyMayTakeFireResponse(Actor unit, ArmyDuty claimant, bool core, int seq, string caller)
		{
			if (!FireTakeBlocks(unit, claimant, core))
				return true;

			DutyRefusals++;
			if (dutyMap.TryGetValue(unit.ActorID, out var entry))
				DutyRefuseRow(DutyTakeSite.Pool, claimant, seq, entry.Hold, "fire_response", unit, caller);

			return false;
		}

		void DutyRefuseRow(DutyTakeSite site, ArmyDuty claimant, int claimantSeq, DutyHold hold, string why, Actor unit, string caller)
		{
			if (!DecisionLogOn)
				return;

			// Rate limit: one row per (site, unit) per 250 ticks.
			var now = World.WorldTick;
			var key = ((long)site << 32) | unit.ActorID;
			if (dutyRefuseLogged.TryGetValue(key, out var last) && now - last < 250)
				return;

			if (dutyRefuseLogged.Count >= 512)
				dutyRefuseLogged.Clear();

			dutyRefuseLogged[key] = now;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "duty_refuse")
				.Str("reason", why)
				.Str("site", site.ToString())
				.Str("claimant", claimant.ToString())
				.Int("claimant_seq", claimantSeq)
				.Str("holder", hold.Duty.ToString())
				.Int("holder_seq", hold.Seq)
				.Long("unit", unit.ActorID)
				.Str("caller", caller)
				.Int("refusals", DutyRefusals));
		}

		/// <summary>
		/// B1 (Fable F1): the pool units an attack wave for <paramref name="waveOrder"/> may not take (only a guard lend can be refused at a pool site), taken out of the pool
		/// so the wave never sees them; the caller puts them back after the wave is formed. Null when there is nothing to keep (row off or no lend: no walk, no allocation).
		/// </summary>
		List<UnitWposWrapper> DutyWaveKeep(TeamLeadOrder waveOrder)
		{
			// Every GuardLend entry is in dutyLent (written together, dropped together), so no lend = nothing a pool site can refuse.
			if ((!SqRankEnforceOn || dutyLent.Count == 0) && fireResponses.Count == 0)
				return null;

			var duty = WaveDuty(waveOrder);
			var seq = waveOrder?.Seq ?? DutyHold.NoSeq;
			List<UnitWposWrapper> keep = null;
			for (var i = unitsHangingAroundTheBase.Count - 1; i >= 0; i--)
			{
				var u = unitsHangingAroundTheBase[i];
				if (DutyMayTake(DutyTakeSite.Pool, duty, false, seq, u.Actor, nameof(CreateAttackForce)))
					continue;

				(keep ??= new List<UnitWposWrapper>()).Add(u);
				unitsHangingAroundTheBase.RemoveAt(i);
			}

			keep?.Reverse();
			return keep;
		}

		// ---- N1: a lend whose order closed goes back to the guard; dead units leave the map ----

		/// <summary>
		/// Once per bot tick, before the breaker and the team pass: every guard-lent unit whose order is no longer live and that still sits in the pool goes back into the home
		/// guard (OwnBaseDefend), not to a free-for-all (Fable N1). With no valid guard it is an ordinary pool unit (Idle). Every 750 ticks the entries of dead units are dropped.
		/// </summary>
		void DutyMapSweep()
		{
			if (!SqRankEnforceOn)
				return;

			if (dutyLent.Count > 0)
				DutyReturnClosedLends();

			var now = World.WorldTick;
			if (now < dutyMapPruneNext)
				return;

			dutyMapPruneNext = now + 750;
			dutyPruneScratch.Clear();
			foreach (var id in dutyMap.Keys)
				if (World.GetActorById(id) is not { IsInWorld: true, IsDead: false })
					dutyPruneScratch.Add(id);

			foreach (var id in dutyPruneScratch)
				dutyMap.Remove(id);
		}

		void DutyReturnClosedLends()
		{
			SquadCA guard = null;
			var moved = 0;
			for (var i = dutyLent.Count - 1; i >= 0; i--)
			{
				var id = dutyLent[i];
				if (!dutyMap.TryGetValue(id, out var entry) || entry.Hold.Duty != ArmyDuty.GuardLend)
				{
					// Its order claimed it (or it was released): no longer a lend.
					dutyLent.RemoveAt(i);
					continue;
				}

				if (DutyOrderLive(entry.Hold.Seq))
					continue;

				dutyLent.RemoveAt(i);
				// One pool search per closed lend; a guard lends once per order, so the list is a handful of units (Fable S2).
				var at = unitsHangingAroundTheBase.FindIndex(u => u.Actor != null && u.Actor.ActorID == id);
				if (at < 0 || unitsHangingAroundTheBase[at].Actor.IsDead || !unitsHangingAroundTheBase[at].Actor.IsInWorld)
				{
					// Not in the pool any more (moved without a claim, or dead): the lend holds nothing.
					dutyMap.Remove(id);
					continue;
				}

				var u = unitsHangingAroundTheBase[at];
				// Fable S1: the same guard ArmyGuardPick lends from, never the M13 response or intent squad.
				guard ??= GetSquadOfType(SquadCAType.Protection);
				if (guard == null || !guard.IsValid || ReferenceEquals(guard, m13ResponseSquad) || ReferenceEquals(guard, m13IntentSquad))
				{
					DutyMapToPool(u.Actor);
					continue;
				}

				unitsHangingAroundTheBase.RemoveAt(at);
				guard.Units.Add(u);
				LedgerClaim(ArmyDuty.OwnBaseDefend, nameof(DutyReturnClosedLends), "lend_closed_to_guard", new[] { u.Actor });
				DutyMapClaim(ArmyDuty.OwnBaseDefend, DutyHold.NoSeq, false, u.Actor);
				moved++;
			}

			if (moved == 0)
				return;

			foreach (var n in notifyIdleBaseUnits)
				n.UpdatedIdleBaseUnits(unitsHangingAroundTheBase);

			if (DiagnosticWriter != null)
				DiagnosticTeamEvent("duty_lend_return", "units=" + moved + " guard=" + guard.Units.Count);
		}
	}
}
