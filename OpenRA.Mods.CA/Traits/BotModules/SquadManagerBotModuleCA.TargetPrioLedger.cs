#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// TP-2 S2-LEDGER step 2 (row tp_ledger, default off; needs tp_alloc): wires the pure <see cref="TargetPrioLedger"/> into the
	/// allocator (design TARGET_PRIO_06 section 5, TARGET_PRIO_07 F3 and F4a-c; S10 row 16: only actual shot receipts count as fired).
	/// Per allocator visit of a squad:
	/// 1. shots: every shooter's armaments are sampled; a detected shot (FireDelay / Burst, a disabled armament never counts) on the
	///    target this module ordered becomes a flight entry, with the fire tick of 07 F3 b and the flight of 07 3.4;
	/// 2. need: each kept target is reconciled with its shown health, then need = health - own shots in flight - other squads'
	///    reservations (floor 0); a held target (not killable now) gets need 0, so nobody new is sent;
	/// 3. reservations: the plan replaces the squad's set (07 F4b), one per assigned shooter (its volley, landing at now + a);
	/// 4. housekeeping: once per tick, targets not reconciled for TpLedgerForgetTicks are forgotten (Fable N3, ffa367a1).
	/// A squad whose plan releases every member ends its reservations. Allied ledgers (07 F4d, rulings R1) are step A4.
	/// Step 3 (Fable arming notes on 32ec768f): A1 DEV hold counters (the DEV-only ledger summary line); A2 held targets logged apart from covered;
	/// A3 a quota-refused squad samples its shots and renews its kept reservations (TpLedgerKeep); A4 a dead or departed member's
	/// reservations end at once; A5 ledger work is charged to the pair quota (TpLedgerCharge). With the row off none of it runs.
	/// </summary>
	public partial class SquadManagerBotModuleCA
	{
		/// <summary>A target not reconciled for this many ticks is unseen or dead: its ledger state is dropped (contact lost, 06 5.3).</summary>
		const int TpLedgerForgetTicks = 300;

		AblationLatch ablateTpLedger;
		readonly TargetPrioLedger tpLedger = new();
		readonly Dictionary<string, int> tpLedgerTypes = new(StringComparer.Ordinal);
		int tpLedgerPruneTick = -1;

		// Fable A2/A3: the held flag of each kept target of the group being planned, and the serial of ledger plans (a squad's LedgerPlan).
		readonly bool[] tpHeld = new bool[TargetPrioAllocator.MaxTargets];
		int tpLedgerPlanSerial;

#if CAMEO_DEV_LOGGING
		/// <summary>Fable A1: ticks between two DEV tp_ledger summary lines.</summary>
		const int TpLedgerReportTicks = 750;
		int tpLedgerReportTick;
#endif

		/// <summary>TP-2 S2-LEDGER: tp_ledger needs tp_alloc; off = need is the shown health (S1).</summary>
		internal bool TpLedgerOn => Info.TargetPrioShotLedger && TpAllocOn && !ablateTpLedger.Off(Player, AblationIds.TargetPrioShotLedger);

		/// <summary>
		/// Step 1 and 4 of one squad visit: housekeeping once per tick, then the shots of this squad's shooters since their last sample.
		/// Returns the armaments sampled (Fable A5: the caller charges them to the pair quota).
		/// </summary>
		long TpLedgerVisit(TargetPrioSquadState st, int now, BotWeaponModelTable table)
		{
			long sampled = 0;
			if (tpLedgerPruneTick != now)
			{
				tpLedgerPruneTick = now;
				tpLedger.ForgetStale(now, TpLedgerForgetTicks);
#if CAMEO_DEV_LOGGING
				TpLedgerReport(now);
#endif
			}

			foreach (var m in st.Shooters)
			{
				var s = ShooterOf(m);
				if (s.SampleDelay == null || s.SampleDelay.Length != s.Arms.Length)
				{
					s.SampleDelay = new int[s.Arms.Length];
					s.SampleBurst = new int[s.Arms.Length];
					s.SampleDisabled = new bool[s.Arms.Length];
					s.SampleTick = -1;
				}

				if (s.SampleTick == now)
					continue;

				var target = st.Ordered.TryGetValue(m, out var t) && !t.IsDead && t.IsInWorld ? t : null;
				for (var k = 0; k < s.Arms.Length; k++)
				{
					var arm = s.Arms[k];
					var disabled = arm.IsTraitDisabled;
					if (s.SampleTick >= 0 && TargetPrioLedger.ShotSince(s.SampleDelay[k], s.SampleBurst[k], s.SampleDisabled[k], now - s.SampleTick,
						arm.FireDelay, arm.Burst, disabled))
						TpLedgerShot(m, s, arm, target, now, s.SampleTick, table);

					s.SampleDelay[k] = arm.FireDelay;
					s.SampleBurst[k] = arm.Burst;
					s.SampleDisabled[k] = disabled;
				}

				s.SampleTick = now;
				sampled += s.Arms.Length;
			}

			return sampled;
		}

		/// <summary>
		/// Fable A3 (arming, 32ec768f): a squad the quota refused keeps firing on its last plan. Its shots are still sampled (actual
		/// receipts only), and each member still ordered on the target of its reservation from the squad's last ledger plan keeps that
		/// reservation, renewed to land one volley offset from now. Members whose order changed or ended keep nothing. The samples are
		/// charged to the pair quota (A5).
		/// </summary>
		void TpLedgerKeep(TargetPrioSquadState st, int now)
		{
			var work = TpLedgerVisit(st, now, BotWeaponModelTable.Get(World.Map.Rules));
			if (st.LedgerPlan != 0)
			{
				foreach (var kv in st.Ordered)
				{
					var s = ShooterOf(kv.Key);
					if (s.ResPlan == st.LedgerPlan && s.ResTarget == kv.Value.ActorID && s.ResVolley > 0)
						tpLedger.RenewSquad(st.Seq, kv.Key.ActorID, s.ResTarget, s.ResVolley, now + s.ResOffset);
				}
			}

			TpLedgerCharge(work);
		}

		/// <summary>Fable A5 (N6): ledger work in pair units, ceil(work / TargetPrioLedgerCostDivisor) (floor 1), added to this tick's pair count.</summary>
		void TpLedgerCharge(long work)
		{
			if (work <= 0)
				return;

			var divisor = Math.Max(1, Info.TargetPrioLedgerCostDivisor);
			tpPairsUsed += (int)Math.Min(int.MaxValue / 2, (work + divisor - 1) / divisor);
		}

#if CAMEO_DEV_LOGGING
		/// <summary>
		/// Fable A1 (DEV only): every TpLedgerReportTicks a tp_ledger summary line. Read gate for the first armed game: holds_damaged /
		/// holds_set above 0.3 (hold_damaged_permille above 300) means the hold is too eager; the fix is a value (hold ticks, misses), not code.
		/// </summary>
		void TpLedgerReport(int now)
		{
			if (now < tpLedgerReportTick || !DecisionLogOn)
				return;

			tpLedgerReportTick = now + TpLedgerReportTicks;
			var set = tpLedger.HoldsSet;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "tp_ledger")
				.Int("holds_set", set)
				.Int("holds_damaged", tpLedger.HoldsWithDamage)
				.Int("hold_damaged_permille", set > 0 ? (int)(tpLedger.HoldsWithDamage * 1000L / set) : 0)
				.Int("hold_ticks", tpLedger.HoldTicks)
				.Int("entries_written", tpLedger.EntriesWritten)
				.Int("entries_consumed", tpLedger.EntriesConsumed)
				.Int("entries_expired", tpLedger.EntriesExpired)
				.Int("entries", tpLedger.EntryCount)
				.Int("reservations", tpLedger.ReservationCount));
		}
#endif

		/// <summary>
		/// One detected shot (07 F3, F4c). The entry goes to the target this module ordered, and only while that order is the shooter's
		/// current one: a shooter with AttackFollow must have it as its requested target; otherwise the module's own order record stands
		/// (07 F4c fallback). Any other shot (engine auto-target, unmodelled weapon, invalid target) ends the shooter's reservations and
		/// writes no entry.
		/// </summary>
		void TpLedgerShot(Actor shooter, TpShooter s, Armament arm, Actor target, int now, int sampleTick, BotWeaponModelTable table)
		{
			s.Follow ??= shooter.TraitsImplementing<AttackFollow>().ToArray();
			if (target != null && s.Follow.Length > 0)
			{
				var current = false;
				foreach (var f in s.Follow)
					if (f.RequestedTarget.Type == TargetType.Actor && f.RequestedTarget.Actor == target)
						current = true;

				if (!current)
					target = null;
			}

			var perShot = target != null && arm.Weapon.IsValidAgainst(target, shooter)
				? table?.Compute(arm.Info.Weapon)?.NominalPerShotAgainst(BotUnitProfiles.Get(World.Map.Rules, target.Info, true).Armor)
				: null;

			if (perShot is not double shot)
			{
				tpLedger.RecordShot(shooter.ActorID, 0, 0, now, 0, now);
				return;
			}

			var percent = 100;
			foreach (var f in s.Firepower)
				percent = percent * f.GetFirepowerModifier(arm.Info.Name) / 100;

			var weaponBurst = Math.Max(1, arm.Weapon.Burst);
			var delay = TargetPrioLedger.DelayAfterShot(arm.Burst, weaponBurst, TpFullReload(shooter, s, arm), TpBurstDelay(arm));
			var fire = TargetPrioLedger.FireTick(now, delay, arm.FireDelay, sampleTick);
#if CAMEO_DEV_LOGGING
			if (s.Origin.Rank != 0)
			{
				if (s.Origin.Target == target.ActorID && fire >= s.Origin.Tick && sampleTick >= s.Origin.Tick && fire - s.Origin.Tick <= s.Origin.Horizon)
					PursuitRow(shooter, s.Origin, "ledger_estimate", fire);
				else
					PursuitRow(shooter, s.Origin, "ambiguous", -1);
				s.Origin = default;
			}
#endif
			var dist = (target.CenterPosition - shooter.CenterPosition).HorizontalLength;
			tpLedger.RecordShot(shooter.ActorID, target.ActorID, (long)Math.Floor(shot * percent / 100), fire, FlightTicks(arm.Weapon.Projectile, dist), now);
		}

		/// <summary>07 F3 b: the full reload as Armament.CalculateReloadDelay computes it, from the own actor's IReloadModifier traits (cached per actor).</summary>
		static int TpFullReload(Actor shooter, TpShooter s, Armament arm)
		{
			s.Reload ??= shooter.TraitsImplementing<IReloadModifier>().ToArray();
			if (s.ReloadValues == null || s.ReloadValues.Length != s.Reload.Length)
				s.ReloadValues = new int[s.Reload.Length];

			for (var k = 0; k < s.Reload.Length; k++)
				s.ReloadValues[k] = s.Reload[k].GetReloadModifier(arm.Info.Name);

			var delay = Common.Util.ApplyPercentageModifiers(arm.Weapon.ReloadDelay, s.ReloadValues);
			return delay <= 0 ? 1 : delay;
		}

		/// <summary>07 F3 b: the burst delay Armament.UpdateBurst set for the shot that left Burst at its current value.</summary>
		static int TpBurstDelay(Armament arm)
		{
			var delays = arm.Weapon.BurstDelays;
			if (delays == null || delays.Length == 0)
				return 0;

			if (delays.Length == 1)
				return delays[0];

			var index = arm.Weapon.Burst - (arm.Burst + 1);
			return delays[Math.Clamp(index, 0, delays.Length - 1)];
		}

		/// <summary>Step 2: reconcile the target, then need = shown health - own shots in flight - other squads' reservations; a held target needs 0.</summary>
		long TpLedgerNeed(TargetPrioSquadState st, Actor target, long health, int now, int interval, out bool held)
		{
			if (!tpLedgerTypes.TryGetValue(target.Info.Name, out var typeKey))
				tpLedgerTypes.Add(target.Info.Name, typeKey = tpLedgerTypes.Count + 1);

			tpLedger.Reconcile(target.ActorID, typeKey, health, now, interval);
			held = tpLedger.IsHeld(target.ActorID, now);
			if (held)
				return 0;

			return Math.Max(0, health - tpLedger.InFlight(target.ActorID) - tpLedger.Reserved(target.ActorID, st.Seq, now, interval));
		}
	}
}
