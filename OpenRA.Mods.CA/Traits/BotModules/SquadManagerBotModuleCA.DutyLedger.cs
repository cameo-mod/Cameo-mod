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
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// CONSOLIDATE-03 P7 phase (a) (design 01 5e100b94 + Opus review): the write-only army duty ledger of this seat, DEV only. Every claim and release of units by a squad-manager duty calls one hook here; the hook records the unit
	// ids, the duty, the caller method and the reason in the ledger and writes one row to army_duty_trace.csv (own file, no header, all seats append): tick,seat,event,duty,caller,detail with event = claim | release | pool |
	// lend | split | heartbeat | counters. [Conditional]: every call and its arguments are removed from a release build, so release adds no state, RNG use or allocation (the ledger field stays null). NOTHING reads the ledger in phase (a): no
	// decision, order or random draw changes. The pool hash in a row is the order-sensitive digest of the idle pool at the moment the hook runs: right AFTER the change for a hook that sits directly behind the pool write it records, and the pool BEFORE the unit's
	// new home for the release row at the top of ReleaseDefenders (its to-pool row follows after the pool write). The heartbeat row carries no hash.
	partial class SquadManagerBotModuleCA
	{
		ArmyDutyLedger dutyLedger;
		int dutyCountersNext = 5000;

		[Conditional("CAMEO_DEV_LOGGING")]
		void LedgerClaim(ArmyDuty duty, string caller, string reason, IEnumerable<UnitWposWrapper> units) => LedgerClaim(duty, caller, reason, units.Select(u => u.Actor));

		[Conditional("CAMEO_DEV_LOGGING")]
		void LedgerClaim(ArmyDuty duty, string caller, string reason, IEnumerable<Actor> units)
		{
#if CAMEO_DEV_LOGGING
			if (!OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(World))
				return;
#endif
			if (!Info.ArmyDutyTrace)
				return;

			dutyLedger ??= new ArmyDutyLedger();
			var kinds = new Dictionary<ArmyDutyLedger.ClaimKind, int>();
			var displaced = new Dictionary<ArmyDuty, int>();
			var ids = new List<uint>();
			var steals = 0;
			var draftBacks = 0;
			foreach (var actor in units)
			{
				if (actor == null)
					continue;

				var result = dutyLedger.Claim(actor.ActorID, duty, World.WorldTick, reason, caller);
				kinds[result.Kind] = kinds.GetValueOrDefault(result.Kind) + 1;
				if (result.Kind != ArmyDutyLedger.ClaimKind.New)
					displaced[result.Previous.Duty] = displaced.GetValueOrDefault(result.Previous.Duty) + 1;

				if (result.Steal)
					steals++;

				if (result.DraftBack)
					draftBacks++;

				ids.Add(actor.ActorID);
			}

			if (ids.Count == 0)
				return;

			DutyWrite("claim", duty.ToString(), caller, ArmyDutyLedger.ClaimDetail(duty, caller, reason, kinds, displaced, steals, draftBacks, ids, DutyPoolHash()));
			DutyCounters();
		}

		// The units leave their duty and hold none (squad dissolved on a death, handed to another module, dropped).
		[Conditional("CAMEO_DEV_LOGGING")]
		void LedgerRelease(string caller, string reason, IEnumerable<UnitWposWrapper> units) => LedgerRelease(caller, reason, units.Select(u => u.Actor));

		[Conditional("CAMEO_DEV_LOGGING")]
		void LedgerRelease(string caller, string reason, IEnumerable<Actor> units)
		{
#if CAMEO_DEV_LOGGING
			if (!OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(World))
				return;
#endif
			if (!Info.ArmyDutyTrace)
				return;

			dutyLedger ??= new ArmyDutyLedger();
			var previous = new Dictionary<ArmyDuty, int>();
			var ids = new List<uint>();
			foreach (var actor in units)
			{
				if (actor == null)
					continue;

				if (dutyLedger.Release(actor.ActorID, World.WorldTick, out var entry))
					previous[entry.Duty] = previous.GetValueOrDefault(entry.Duty) + 1;

				ids.Add(actor.ActorID);
			}

			if (ids.Count == 0)
				return;

			DutyWrite("release", "-", caller, ArmyDutyLedger.ReleaseDetail(caller, reason, previous, ids, DutyPoolHash()));
			DutyCounters();
		}

		// The units went back to the idle pool (R7): their old duty ends and they hold Idle (a hand-back, never a take).
		[Conditional("CAMEO_DEV_LOGGING")]
		void LedgerToPool(string caller, string reason, IEnumerable<UnitWposWrapper> units) => LedgerToPool(caller, reason, units.Select(u => u.Actor));

		[Conditional("CAMEO_DEV_LOGGING")]
		void LedgerToPool(string caller, string reason, IEnumerable<Actor> units)
		{
#if CAMEO_DEV_LOGGING
			if (!OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(World))
				return;
#endif
			if (!Info.ArmyDutyTrace)
				return;

			dutyLedger ??= new ArmyDutyLedger();
			var previous = new Dictionary<ArmyDuty, int>();
			var ids = new List<uint>();
			foreach (var actor in units)
			{
				if (actor == null)
					continue;

				if (dutyLedger.ToPool(actor.ActorID, World.WorldTick, reason, caller, out var entry))
					previous[entry.Duty] = previous.GetValueOrDefault(entry.Duty) + 1;

				ids.Add(actor.ActorID);
			}

			if (ids.Count == 0)
				return;

			DutyWrite("pool", ArmyDuty.Idle.ToString(), caller, ArmyDutyLedger.ReleaseDetail(caller, reason, previous, ids, DutyPoolHash()));
			DutyCounters();
		}

		// A guard-lend: the units leave the home guard for the pool. The lend is a claim of the guard-lend duty (it can displace a higher duty: that is a baseline finding), then the units sit in the pool; a defend claim within 3000 ticks of
		// it is a draft-back.
		[Conditional("CAMEO_DEV_LOGGING")]
		void LedgerLend(string caller, string reason, IEnumerable<Actor> units)
		{
#if CAMEO_DEV_LOGGING
			if (!OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(World))
				return;
#endif
			if (!Info.ArmyDutyTrace)
				return;

			dutyLedger ??= new ArmyDutyLedger();
			var kinds = new Dictionary<ArmyDutyLedger.ClaimKind, int>();
			var displaced = new Dictionary<ArmyDuty, int>();
			var ids = new List<uint>();
			var steals = 0;
			foreach (var actor in units)
			{
				if (actor == null)
					continue;

				var result = dutyLedger.Claim(actor.ActorID, ArmyDuty.GuardLend, World.WorldTick, reason, caller);
				kinds[result.Kind] = kinds.GetValueOrDefault(result.Kind) + 1;
				if (result.Kind != ArmyDutyLedger.ClaimKind.New)
					displaced[result.Previous.Duty] = displaced.GetValueOrDefault(result.Previous.Duty) + 1;

				if (result.Steal)
					steals++;

				dutyLedger.NoteLend(actor.ActorID, World.WorldTick);
				dutyLedger.ToPool(actor.ActorID, World.WorldTick, reason, caller, out _);
				ids.Add(actor.ActorID);
			}

			if (ids.Count == 0)
				return;

			DutyWrite("lend", ArmyDuty.GuardLend.ToString(), caller, ArmyDutyLedger.ClaimDetail(ArmyDuty.GuardLend, caller, reason, kinds, displaced, steals, 0, ids, DutyPoolHash()));
			DutyCounters();
		}

		// The duty of an attack wave that was just formed (Sol FIX_STATIC on 12ecf07f): the open team order it belongs to (AllIn or TeamPush), or StandaloneAttack when no team order is open. Only ever called from a hook's arguments.
		static ArmyDuty WaveDuty(TeamLeadOrder openOrder) => ArmyDutyLedger.WaveDuty(openOrder != null, openOrder != null && openOrder.AllIn);

		// The pincer split that really happened (TeamLeadSplitOff): the units that left for the other arm and the units that stayed, both final. The plan-time claim of that squad (PincerPush) is only provisional.
		[Conditional("CAMEO_DEV_LOGGING")]
		void LedgerSplit(string caller, int seq, int toArm, IEnumerable<UnitWposWrapper> moved, IEnumerable<UnitWposWrapper> kept)
		{
#if CAMEO_DEV_LOGGING
			if (!OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(World))
				return;
#endif
			if (!Info.ArmyDutyTrace)
				return;

			dutyLedger ??= new ArmyDutyLedger();
			var movedIds = moved.Where(u => u.Actor != null).Select(u => u.Actor.ActorID).ToList();
			var keptIds = kept.Where(u => u.Actor != null).Select(u => u.Actor.ActorID).ToList();
			foreach (var id in movedIds)
				dutyLedger.Claim(id, ArmyDuty.PincerArm, World.WorldTick, "split_arm" + toArm + "_final", caller);

			foreach (var id in keptIds)
				dutyLedger.Claim(id, ArmyDuty.PincerArm, World.WorldTick, "split_remainder_final", caller);

			DutyWrite("split", ArmyDuty.PincerArm.ToString(), caller, ArmyDutyLedger.SplitDetail(seq, toArm, movedIds, keptIds, DutyPoolHash()));
			DutyCounters();
		}

		// The heartbeat (ReconcileSquadLeasesCore) took one unit out of the pool or a squad because another module holds its lease (the unit was owned twice). No pool hash in this row: the pool call site runs inside a List.RemoveAll
		// predicate, where the list is half compacted.
		[Conditional("CAMEO_DEV_LOGGING")]
		void LedgerHeartbeat(string why, Actor unit)
		{
#if CAMEO_DEV_LOGGING
			if (!OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(World))
				return;
#endif
			if (!Info.ArmyDutyTrace || unit == null)
				return;

			dutyLedger ??= new ArmyDutyLedger();
			dutyLedger.NoteHeartbeatDoubles(1);
			dutyLedger.Release(unit.ActorID, World.WorldTick, out var entry);
			DutyWrite("heartbeat", "-", nameof(ReconcileSquadLeasesCore), $"why={why};prev={entry.Duty};units={unit.ActorID}");
		}

		// Every 5000 ticks: drop the entries of units that died or left the world (no hook sits at every death), then write the baseline counters.
		void DutyCounters()
		{
			if (World.WorldTick < dutyCountersNext)
				return;

			dutyCountersNext = World.WorldTick + 5000;
			dutyLedger.Prune(id => World.GetActorById(id) is not { IsInWorld: true, IsDead: false });
			DutyWrite("counters", "-", "-", dutyLedger.CountersDetail());
			if (squadLeaseDoor != null)
				DutyWrite("door_counters", "-", "-", squadLeaseDoor.CountersDetail());
		}

		// TEAM-REPUSH-01 (Orchestrator 12-23, PROTECT-SOURCE-01: 538 of 838 home-guard claims of a 6v6 named no channel). The standing draft of PrepositionDefenceTick writes one row per pass that
		// took units: which of the four channels asked, who published it, the value it carried. Write-only like every hook here; the claim rows of the same tick keep their reason.
		[Conditional("CAMEO_DEV_LOGGING")]
		void LedgerDraft(string channel, BotPredictedThreat? threat, BotProtectionRequest? request, string allyDefend, string allyAssist, int guardUnits, IEnumerable<UnitWposWrapper> drafted)
		{
#if CAMEO_DEV_LOGGING
			if (!OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(World))
				return;
#endif
			if (!Info.ArmyDutyTrace)
				return;

			var ids = drafted.Where(u => u.Actor != null).Select(u => u.Actor.ActorID).ToList();
			if (ids.Count == 0)
				return;

			var publisher = "unknown";
			var carried = 0;
			var eta = -1;
			var cell = CPos.Zero;
			if (threat.HasValue)
			{
				var t = threat.Value;
				publisher = threatPredictionProviders?.FirstOrDefault(p => p.PredictedThreats?.Contains(t) == true)?.GetType().Name ?? "unknown";
				carried = t.Value;
				eta = t.EtaTicks;
				cell = t.Target;
			}
			else if (request.HasValue)
			{
				var r = request.Value;
				publisher = allyAssist != null ? "ally:" + allyAssist
					: allyDefend != null ? "ally:" + allyDefend
					: protectionRequestProviders?.FirstOrDefault(p => p.ProtectionRequests?.Contains(r) == true)?.GetType().Name ?? "unknown";
				carried = r.Value;
				cell = r.Location;
			}

			DutyWrite("draft", ArmyDuty.OwnBaseDefend.ToString(), nameof(PrepositionDefenceTick),
				$"channel={channel};publisher={publisher.Replace(',', '_')};carried={carried};eta={eta};cell={cell.X}|{cell.Y};guard_units={guardUnits};drafted={ids.Count};units={ArmyDutyLedger.IdList(ids)}");
		}

		// Every 100 ticks: compare each squad's members with the last look and write one row per (from, to) pair: joins and leaves that no hook recorded become visible, deaths included
		// ("-" = in no squad: the idle pool or a new unit). ledgered = how many of them the ledger has written since the last look. Counted per look, not per unit; nothing reads it.
		Dictionary<uint, string> dutyCensusLast;
		int dutyCensusNext;
		int dutyCensusTick;

		[Conditional("CAMEO_DEV_LOGGING")]
		void LedgerCensus()
		{
#if CAMEO_DEV_LOGGING
			if (!OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(World))
				return;
#endif
			if (!Info.ArmyDutyTrace || World.WorldTick < dutyCensusNext)
				return;

			dutyCensusNext = World.WorldTick + 100;
			dutyLedger ??= new ArmyDutyLedger();
			var now = new Dictionary<uint, string>();
			foreach (var squad in Squads)
				foreach (var u in squad.Units)
					if (u.Actor != null)
						now[u.Actor.ActorID] = squad.Type.ToString();

			var moves = new SortedDictionary<string, List<uint>>(StringComparer.Ordinal);
			var last = dutyCensusLast ?? new Dictionary<uint, string>();
			foreach (var (id, to) in now)
			{
				var was = last.GetValueOrDefault(id, "-");
				if (was != to)
					DutyCensusAdd(moves, was, to, id);
			}

			foreach (var (id, was) in last)
			{
				if (now.ContainsKey(id))
					continue;

				var actor = World.GetActorById(id);
				DutyCensusAdd(moves, was, actor is not { IsInWorld: true, IsDead: false } ? "dead" : actor.Owner != Player ? "lost" : "-", id);
			}

			foreach (var (key, ids) in moves)
			{
				var ledgered = ids.Count(id => dutyLedger.TryGet(id, out var entry) && entry.Since >= dutyCensusTick);
				DutyWrite("census", "-", nameof(LedgerCensus), $"{key};n={ids.Count};ledgered={ledgered};units={ArmyDutyLedger.IdList(ids)}");
			}

			dutyCensusLast = now;
			dutyCensusTick = World.WorldTick;
		}

		static void DutyCensusAdd(SortedDictionary<string, List<uint>> moves, string from, string to, uint id)
		{
			var key = "from=" + from + ";to=" + to;
			if (!moves.TryGetValue(key, out var ids))
				moves[key] = ids = new List<uint>();

			ids.Add(id);
		}

		string DutyPoolHash() => ArmyDutyLedger.PoolHash(unitsHangingAroundTheBase.Where(u => u.Actor != null).Select(u => u.Actor.ActorID));

		void DutyWrite(string ev, string duty, string caller, string detail)
		{
			var hub = World.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub == null || !hub.Sink.Enabled)
				return;

			var seat = Array.IndexOf(World.Players, Player);
			hub.Sink.InfantryRejectRow(seat, "army_duty_trace.csv", $"{World.WorldTick},{seat},{ev},{duty},{caller},{detail};game_uid={World.LobbyInfo?.GlobalSettings?.GameUid}", World.WorldTick);
		}
	}
}
