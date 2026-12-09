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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// TP-2 S2 step A2 (design TARGET_PRIO_06 section 5 with TARGET_PRIO_07 F3, F4a-c and the smaller point on c(j); 07 wins).
	/// One ledger per bot player, own state only. Pure and deterministic: no engine types, no clock of its own (every call takes
	/// <c>now</c>), integer arithmetic only (the correction is in per-mille), lists in insertion order, no LINQ, no Random.
	/// Two strictly separate books (Orchestrator note: only ACTUAL shot receipts are counted as fired):
	/// - flight entries: written ONLY by <see cref="RecordShot"/> for a detected shot; they feed <see cref="InFlight"/>, the reconcile
	///   and the correction c(j);
	/// - reservations: commitments of a squad's plan; they feed <see cref="Reserved"/> only. A reservation never becomes an entry
	///   by itself, never takes part in consumption and never feeds c(j).
	/// Not here (step A4): allied ledgers (07 F4d, rulings R1); read queries are per target so a caller can sum several ledgers.
	/// </summary>
	public sealed class TargetPrioLedger
	{
		/// <summary>The neutral correction, per-mille (1000 = shots do what the model expects).</summary>
		public const int Neutral = 1000;

		/// <summary>Lower clamp of c(j), per-mille (07: 0.8).</summary>
		public const int CorrectionMin = 800;

		/// <summary>Upper clamp of c(j), per-mille (07: 4).</summary>
		public const int CorrectionMax = 4000;

		sealed class Entry
		{
			public uint Target;
			public long Damage;
			public long Original;
			public bool Sampled;
			public int Impact;
			public int Seq;
		}

		struct Reservation
		{
			public int Squad;
			public uint Shooter;
			public uint Target;
			public long Damage;
			public int ExpectedImpact;
		}

		sealed class TargetState
		{
			public bool HasHealth;
			public long LastHealth;
			public int Correction;
			public int TypeKey;
			public int Misses;
			public int HoldUntil = int.MinValue;
			public int LastReconcile = int.MinValue;
			public bool HoldDamaged;
		}

		readonly List<Entry> entries = new();
		readonly List<Reservation> reservations = new();
		readonly Dictionary<uint, TargetState> targets = new();
		readonly Dictionary<int, int> typeMean = new();
		int nextSeq;
		readonly List<uint> staleBuf = new();

		/// <summary>Ticks a target stays "not killable now" after two reconciles with damage due and no drop (learned later as tp.hold_ticks).</summary>
		public int HoldTicks;

		/// <summary>Decision-log counters: entries written, consumed whole, dropped unconsumed.</summary>
		public int EntriesWritten { get; private set; }
		public int EntriesConsumed { get; private set; }
		public int EntriesExpired { get; private set; }

		/// <summary>
		/// Fable A1 (arming, 32ec768f): holds set, and holds during which the held target still lost health (a reconcile before
		/// holdUntil with a drop; counted once per hold). A high ratio means the hold is too eager (a flight estimate early by two
		/// visits holds a killable target): read gate for the first armed game, damaged / set above 0.3.
		/// </summary>
		public int HoldsSet { get; private set; }
		public int HoldsWithDamage { get; private set; }

		/// <summary>Live entries and reservations (all targets).</summary>
		public int EntryCount => entries.Count;
		public int ReservationCount => reservations.Count;

		public TargetPrioLedger(int holdTicks = 150)
		{
			HoldTicks = holdTicks;
		}

		/// <summary>
		/// 07 F3 a: a shot left since the sample when Burst differs or FireDelay is higher than the sample counted down (06 test 43:
		/// reloading before and after = no shot). Fable F2 (ffa367a1): a disabled armament does not count its FireDelay down
		/// (Armament.Tick returns first), so an armament disabled at either sample reports no shot; the caller samples it again.
		/// Remaining gap: a pause that starts and ends inside one interval leaves FireDelay higher than counted down and can read as
		/// a shot; it is rare (a condition toggled twice between two visits) and bounded by one entry.
		/// </summary>
		public static bool ShotSince(int fireDelaySample, int burstSample, bool disabledSample, int ticksBetween, int fireDelayNow, int burstNow, bool disabledNow)
		{
			if (disabledSample || disabledNow)
				return false;

			return burstNow != burstSample || fireDelayNow > Math.Max(0, fireDelaySample - ticksBetween);
		}

		/// <summary>07 F3 b: the delay the engine set after the shot: the full reload when the volley ended, else the burst delay (06 test 63).</summary>
		public static int DelayAfterShot(int burstNow, int weaponBurst, int fullReload, int burstDelay)
		{
			return burstNow == weaponBurst ? fullReload : burstDelay;
		}

		/// <summary>07 F3 b: fire tick = now - (D - FireDelay_now), clamped into [sampleTick + 1, now] so a wrong D is harmless beyond one interval (test 64).</summary>
		public static int FireTick(int now, int delayAfterShot, int fireDelayNow, int sampleTick)
		{
			var tick = now - (delayAfterShot - fireDelayNow);
			return Math.Max(sampleTick + 1, Math.Min(now, tick));
		}

		/// <summary>
		/// A detected shot (06 5.1, 07 F3c + F4c). Ends every reservation of the shooter (any target). Writes a flight entry for
		/// <paramref name="orderedTargetId"/> only when it is not 0 (the caller passes 0 when its last order to this shooter is not the
		/// current one: an engine-chosen shot is not attributed) and the impact tick (fire + flight) is AFTER now (a landed or instant
		/// shot is already in the shown health, test 62). Returns whether an entry was written.
		/// </summary>
		public bool RecordShot(uint shooterId, uint orderedTargetId, long damage, int fireTick, int flightTicks, int now)
		{
			for (var i = reservations.Count - 1; i >= 0; i--)
				if (reservations[i].Shooter == shooterId)
					reservations.RemoveAt(i);

			var impact = fireTick + flightTicks;
			if (orderedTargetId == 0 || damage <= 0 || impact <= now)
				return false;

			entries.Add(new Entry { Target = orderedTargetId, Damage = damage, Original = damage, Impact = impact, Seq = nextSeq++ });
			EntriesWritten++;
			return true;
		}

		/// <summary>Damage of the live entries of the target: what the caller subtracts from the shown health (test 42). Call after <see cref="Reconcile"/>.
		/// Fable N4: a due entry that is not consumed (a miss) still counts until impact + interval, the grace period of one interval.</summary>
		public long InFlight(uint targetId)
		{
			long sum = 0;
			for (var i = 0; i < entries.Count; i++)
				if (entries[i].Target == targetId)
					sum += entries[i].Damage;

			return sum;
		}

		/// <summary>
		/// Per visit of a target (07 F4a). In order: entries older than impact + interval are dropped; the health drop since this
		/// ledger's last shown health (first sight = no drop, no baseline) consumes ONLY entries with impact &lt;= now, oldest impact first
		/// (ties by insertion sequence), partially if needed - an entry still in flight is never consumed (test 65); then c(j) and the hold.
		/// c(j) (06 5.3 + 07): updated only when the drop is positive and own due entries not yet sampled exist; the sample is (their full
		/// original damage x 1000 / drop), counted before expiry, clamped 800..4000, averaged as c = (3c + sample) / 4. Each entry enters
		/// one sample only (Fable N1: a per-entry flag set when a sample is taken, so an impact estimated a few ticks early still meets its
		/// drop on the next reconcile; a partly consumed leftover is not counted again).
		/// Fable F1 (ffa367a1): a second reconcile of the same target in the same tick (several squads) does nothing, so it cannot count a
		/// second miss of the hold rule. The same sample
		/// updates the running mean of <paramref name="typeKey"/> (same EMA, start 1000), the start value of a new contact of that type.
		/// Hold (test 48): two reconciles in a row with damage due (live entries at or before now) and no drop (and a baseline) set the hold for HoldTicks; any
		/// reconcile with a drop or nothing due breaks the streak.
		/// </summary>
		public void Reconcile(uint targetId, int typeKey, long shownHealth, int now, int interval)
		{
			if (!targets.TryGetValue(targetId, out var state))
			{
				state = new TargetState { TypeKey = typeKey, Correction = typeMean.TryGetValue(typeKey, out var mean) ? mean : Neutral };
				targets.Add(targetId, state);
			}

			// F1: one reconcile per target per tick.
			if (state.LastReconcile == now)
				return;

			var hadBaseline = state.HasHealth;
			var drop = hadBaseline && shownHealth < state.LastHealth ? state.LastHealth - shownHealth : 0;
			state.HasHealth = true;
			state.LastHealth = shownHealth;

			// Fable A1: the held target lost health during its hold (once per hold).
			if (drop > 0 && now < state.HoldUntil && !state.HoldDamaged)
			{
				state.HoldDamaged = true;
				HoldsWithDamage++;
			}

			// c(j) sample input: due entries not yet sampled, at full damage, before expiry (one sample per entry, N1).
			long newlyDue = 0;
			for (var i = 0; i < entries.Count; i++)
				if (entries[i].Target == targetId && entries[i].Impact <= now && !entries[i].Sampled)
					newlyDue += entries[i].Original;

			state.LastReconcile = now;

			for (var i = entries.Count - 1; i >= 0; i--)
			{
				if (entries[i].Target == targetId && entries[i].Impact + interval <= now)
				{
					entries.RemoveAt(i);
					EntriesExpired++;
				}
			}

			long due = 0;
			for (var i = 0; i < entries.Count; i++)
				if (entries[i].Target == targetId && entries[i].Impact <= now)
					due += entries[i].Damage;

			if (newlyDue > 0 && drop > 0)
			{
				for (var i = 0; i < entries.Count; i++)
					if (entries[i].Target == targetId && entries[i].Impact <= now)
						entries[i].Sampled = true;

				var sample = Clamp(newlyDue * 1000 / drop);
				state.Correction = Clamp((state.Correction * 3L + sample) / 4);
				var start = typeMean.TryGetValue(state.TypeKey, out var tm) ? tm : Neutral;
				typeMean[state.TypeKey] = Clamp((start * 3L + sample) / 4);
			}

			var remaining = drop;
			while (remaining > 0)
			{
				var best = -1;
				for (var i = 0; i < entries.Count; i++)
				{
					var e = entries[i];
					if (e.Target != targetId || e.Impact > now)
						continue;

					if (best < 0 || e.Impact < entries[best].Impact || (e.Impact == entries[best].Impact && e.Seq < entries[best].Seq))
						best = i;
				}

				if (best < 0)
					break;

				var chosen = entries[best];
				if (chosen.Damage <= remaining)
				{
					remaining -= chosen.Damage;
					entries.RemoveAt(best);
					EntriesConsumed++;
				}
				else
				{
					chosen.Damage -= remaining;
					remaining = 0;
				}
			}

			if (hadBaseline && due > 0 && drop == 0)
			{
				state.Misses++;
				if (state.Misses >= 2)
				{
					state.HoldUntil = now + HoldTicks;
					state.HoldDamaged = false;
					state.Misses = 0;
					HoldsSet++;
				}
			}
			else
				state.Misses = 0;
		}

		/// <summary>c(j) in per-mille, 800..4000; a target not seen (or forgotten) reads Neutral.</summary>
		public int CorrectionPermille(uint targetId)
		{
			return targets.TryGetValue(targetId, out var state) ? state.Correction : Neutral;
		}

		/// <summary>True until <c>holdUntil</c>: the target is "not killable now" (test 48). Other targets are unaffected.</summary>
		public bool IsHeld(uint targetId, int now)
		{
			return targets.TryGetValue(targetId, out var state) && now < state.HoldUntil;
		}

		/// <summary>07 F4b: each plan replaces the whole set of its squad; call this, then <see cref="Reserve"/> per shooter (test 66).</summary>
		public void ReplaceSquad(int squadSeq)
		{
			EndSquad(squadSeq);
		}

		/// <summary>All reservations of the squad end: retreat, regroup, idle, handover (test 67).</summary>
		public void EndSquad(int squadSeq)
		{
			for (var i = reservations.Count - 1; i >= 0; i--)
				if (reservations[i].Squad == squadSeq)
					reservations.RemoveAt(i);
		}

		/// <summary>06 5.2: a commitment of a squad's plan. Never an entry, never counted by InFlight or by c(j).</summary>
		public void Reserve(int squadSeq, uint shooterId, uint targetId, long damage, int expectedImpactTick)
		{
			reservations.Add(new Reservation { Squad = squadSeq, Shooter = shooterId, Target = targetId, Damage = damage, ExpectedImpact = expectedImpactTick });
		}

		/// <summary>
		/// Fable A3 (arming, 32ec768f): a squad the quota refused keeps firing on its last plan, so the caller renews the reservation
		/// of each shooter still ordered on the same live target: the shooter's reservation in this squad (if any) is replaced by one
		/// landing at <paramref name="expectedImpactTick"/>. A shot already ended it (RecordShot); renewing reserves the next volley.
		/// </summary>
		public void RenewSquad(int squadSeq, uint shooterId, uint targetId, long damage, int expectedImpactTick)
		{
			for (var i = reservations.Count - 1; i >= 0; i--)
				if (reservations[i].Squad == squadSeq && reservations[i].Shooter == shooterId)
					reservations.RemoveAt(i);

			Reserve(squadSeq, shooterId, targetId, damage, expectedImpactTick);
		}

		/// <summary>Damage reserved on the target by OTHER squads; a reservation is live until expectedImpact + interval (test 44).</summary>
		public long Reserved(uint targetId, int exceptSquadSeq, int now, int interval)
		{
			long sum = 0;
			for (var i = 0; i < reservations.Count; i++)
			{
				var r = reservations[i];
				if (r.Target == targetId && r.Squad != exceptSquadSeq && now < r.ExpectedImpact + interval)
					sum += r.Damage;
			}

			return sum;
		}

		/// <summary>Removes reservations past expectedImpact + interval (housekeeping; reads already ignore them).</summary>
		public void PruneReservations(int now, int interval)
		{
			for (var i = reservations.Count - 1; i >= 0; i--)
				if (now >= reservations[i].ExpectedImpact + interval)
					reservations.RemoveAt(i);
		}

		/// <summary>Target dead or no longer seen (test 45): entries, reservations, last health, correction and hold are gone. The type mean stays (per game).</summary>
		public void ForgetTarget(uint targetId)
		{
			for (var i = entries.Count - 1; i >= 0; i--)
				if (entries[i].Target == targetId)
					entries.RemoveAt(i);

			for (var i = reservations.Count - 1; i >= 0; i--)
				if (reservations[i].Target == targetId)
					reservations.RemoveAt(i);

			targets.Remove(targetId);
		}

		/// <summary>
		/// Housekeeping of the caller (S2-LEDGER wiring): a target not reconciled for more than <paramref name="maxAge"/> ticks is no
		/// longer seen or is dead, so it is forgotten (<see cref="ForgetTarget"/>: contact lost resets c(j), 06 5.3); reservations past
		/// expected impact + <paramref name="maxAge"/> are removed. Returns the number of targets forgotten.
		/// </summary>
		public int ForgetStale(int now, int maxAge)
		{
			staleBuf.Clear();
			foreach (var kv in targets)
				if (now - kv.Value.LastReconcile > maxAge)
					staleBuf.Add(kv.Key);

			foreach (var id in staleBuf)
				ForgetTarget(id);

			PruneReservations(now, maxAge);
			return staleBuf.Count;
		}

		/// <summary>Shooter dead or left the squad: its reservations end; its entries in flight stay, they are real shots.</summary>
		public void ForgetShooter(uint shooterId)
		{
			for (var i = reservations.Count - 1; i >= 0; i--)
				if (reservations[i].Shooter == shooterId)
					reservations.RemoveAt(i);
		}

		static int Clamp(long value)
		{
			return (int)Math.Max(CorrectionMin, Math.Min(CorrectionMax, value));
		}
	}
}
