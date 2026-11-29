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

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// DEF-LANES P3b (note 05 C): one world-level budget of lane work per tick, shared fairly. The allotments of a tick are fixed when the
	/// tick is first seen: every seat with pending work gets an equal share (at least the per-seat minimum), handed out in a rotation whose
	/// start moves by one seat per tick, and never more in total than the budget (when seats x minimum exceeds the budget, the seats at
	/// the end of this tick's rotation get nothing and are at its start soon after). What a seat does not use passes to the seats that
	/// ask after it in the same tick. One unit = one edge visit, one obligation examined, one range test or one cell test. Pure.
	/// </summary>
	public sealed class LaneWorkBudget
	{
		readonly int perTick;
		readonly int minPerSeat;
		readonly SortedSet<string> pending = new(StringComparer.Ordinal);
		readonly Dictionary<string, int> allotted = new(StringComparer.Ordinal);
		readonly List<string> order = [];
		readonly Dictionary<string, int> lastAsked = new(StringComparer.Ordinal);
		readonly int idleTicks;
		int tick = int.MinValue;
		int remaining;
		int carry;

		/// <param name="idleTicks">A seat that has not asked for this long no longer counts for the shares (a defeated or idle seat would dilute them).</param>
		public LaneWorkBudget(int perTick, int minPerSeat, int idleTicks = 1500)
		{
			this.perTick = Math.Max(1, perTick);
			this.minPerSeat = Math.Max(1, minPerSeat);
			this.idleTicks = Math.Max(1, idleTicks);
		}

		public int SpentThisTick => perTick - remaining;

		/// <summary>A seat says whether it has lane work waiting. Counted from the next tick's allotment on.</summary>
		public void SetPending(string seat, bool hasWork)
		{
			if (hasWork)
				pending.Add(seat);
			else
				pending.Remove(seat);
		}

		void Open(int now)
		{
			tick = now;
			remaining = perTick;
			carry = 0;
			allotted.Clear();
			order.Clear();
			pending.RemoveWhere(seat => lastAsked.TryGetValue(seat, out var asked) && now - asked > idleTicks);
			order.AddRange(pending);
			if (order.Count == 0)
			{
				carry = perTick;
				return;
			}

			var share = Math.Max(minPerSeat, perTick / order.Count);
			var left = perTick;
			var start = (int)(((long)now % order.Count + order.Count) % order.Count);
			for (var i = 0; i < order.Count && left > 0; i++)
			{
				var grant = Math.Min(share, left);
				allotted[order[(start + i) % order.Count]] = grant;
				left -= grant;
			}

			carry = left;
		}

		/// <summary>Up to <paramref name="want"/> units for this seat in this tick. Never more than is left of the tick's budget.</summary>
		public int Take(int now, string seat, int want)
		{
			lastAsked[seat] = now;
			if (now != tick)
				Open(now);

			allotted.Remove(seat, out var own);
			var available = own + carry;
			var grant = Math.Max(0, Math.Min(Math.Min(want, available), remaining));
			carry = available - grant;
			remaining -= grant;
			return grant;
		}

		/// <summary>Units of a grant that were not used after all: they go back to the seats that ask later in this tick.</summary>
		public void GiveBack(int now, int unused)
		{
			if (now != tick || unused <= 0)
				return;

			carry += unused;
			remaining += unused;
		}
	}

	/// <summary>The selector's order (note 03 section 3.2): floors first, then extras, then nothing. Pure.</summary>
	public readonly struct LaneRank
	{
		public const int Floor = 0, Extra = 1, None = 2;

		public readonly int Phase;
		public readonly long Unmet;
		public readonly int Index;

		public LaneRank(int phase, long unmet, int index)
		{
			Phase = phase;
			Unmet = unmet;
			Index = index;
		}

		public static LaneRank NoneAt(int index) => new(None, 0, index);

		/// <summary>
		/// Floor phase when the cover is under the floor: the unmet part of the floor, and the extra is not looked at.
		/// Else extra phase when floor + extra is not covered. Else none.
		/// </summary>
		public static LaneRank Of(int index, long cover, long floor, long extra)
		{
			if (cover < floor)
				return new LaneRank(Floor, floor - cover, index);

			var unmet = floor + Math.Max(0, extra) - cover;
			return unmet > 0 ? new LaneRank(Extra, unmet, index) : NoneAt(index);
		}

		public bool Qualifies => Phase != None;

		/// <summary>True when this goes before <paramref name="other"/>: lower phase, then larger unmet, then smaller index (= gate key).</summary>
		public bool Before(in LaneRank other)
		{
			if (Phase != other.Phase)
				return Phase < other.Phase;

			if (Unmet != other.Unmet)
				return Unmet > other.Unmet;

			return Index < other.Index;
		}
	}

	/// <summary>
	/// Liveness (note 03 section 3.2): the first `minCount` defences of a game follow the coverage rule; while a floor is open, placements
	/// alternate strictly, gate floor then coverage, whatever the learned split says; in the extra phase the learned split decides.
	/// The alternation moves only on a committed placement, never on a question.
	/// </summary>
	public sealed class LaneGateTurns
	{
		public bool CoverageIsNext { get; private set; }

		public bool GateTurn(int placedThisGame, int minCount, bool floorOpen, bool splitSaysLane)
		{
			if (placedThisGame < minCount)
				return false;

			return floorOpen ? !CoverageIsNext : splitSaysLane;
		}

		/// <summary><paramref name="floorOpen"/> as it was when the placement was chosen.</summary>
		public void Committed(bool floorOpen, bool wasGate)
		{
			CoverageIsNext = floorOpen && wasGate;
		}

		public void Restore(bool coverageIsNext) => CoverageIsNext = coverageIsNext;
	}

	/// <summary>One cover obligation: a gate and the side it is defended for (note 05 B). Zone ids are not part of it.</summary>
	public sealed class LaneObligation
	{
		public readonly LaneFootprint Gate;
		public readonly LaneFootprint Side;
		public int Index { get; internal set; }

		/// <summary>The value of standing ground-capable team defences in range of the gate. Maintained by cover jobs, never by a scan.</summary>
		public long Standing { get; internal set; }

		/// <summary>The member whose base zone the gate belongs to (the lowest name of several). Null = nobody can own it.</summary>
		public string Owner;

		/// <summary>The owner's last pledge ran out unfulfilled, or the owner found the gate unbuildable: a helper may act.</summary>
		public bool OwnerFailed { get; internal set; }

		public int UnbuildableUntil { get; internal set; } = int.MinValue;
		public bool Applicable = true;

		/// <summary>The lane budget this gate gets above the floor (the split by lane weight), in the same value unit as the cover.</summary>
		public long Extra;

		public LaneObligation(LaneFootprint gate, LaneFootprint side)
		{
			Gate = gate;
			Side = side;
		}

		public static int CompareKeys(LaneObligation a, LaneObligation b)
		{
			var byGate = a.Gate.CompareTo(b.Gate);
			return byGate != 0 ? byGate : a.Side.CompareTo(b.Side);
		}
	}

	/// <summary>
	/// The team's obligations of one locomotor, in key order, with their cover (note 04 B, note 05 C). Cover changes only through budgeted
	/// jobs (a defence placed or lost is range-tested once against every obligation) and through pledges. Every change is told to the
	/// attached sweeps. Pure: no world, no zone ids.
	/// </summary>
	public sealed class LaneObligations
	{
		readonly struct Pledge
		{
			public readonly int Index;
			public readonly string Member;
			public readonly long Value;
			public readonly int Expiry;

			public Pledge(int index, string member, long value, int expiry)
			{
				Index = index;
				Member = member;
				Value = value;
				Expiry = expiry;
			}
		}

		readonly struct CoverJob
		{
			public readonly CPos Cell;
			public readonly int RangeCells;
			public readonly long Value;

			public CoverJob(CPos cell, int rangeCells, long value)
			{
				Cell = cell;
				RangeCells = rangeCells;
				Value = value;
			}
		}

		readonly List<LaneObligation> list = [];
		readonly List<Pledge> pledges = [];
		readonly Queue<CoverJob> jobs = new();
		readonly List<LaneSweep> sweeps = [];
		int jobCursor;

		/// <summary>Bumped by <see cref="Rebuild"/>: indices and running sweeps of an older value are void.</summary>
		public int Generation { get; private set; }

		// The earliest end of an unbuildable time (int.MaxValue = none, int.MinValue = not known: look at all).
		int nextUnbuildable = int.MaxValue;

		public int Count => list.Count;
		public LaneObligation this[int index] => list[index];
		public bool CoverLagging => jobs.Count > 0;

		public void Attach(LaneSweep sweep)
		{
			if (!sweeps.Contains(sweep))
				sweeps.Add(sweep);
		}

		public void Detach(LaneSweep sweep) => sweeps.Remove(sweep);

		/// <summary>
		/// A new topology generation or a load: the obligations as they are now. Standing cover starts at zero and is refilled by queueing
		/// every standing defence again. Pledges, the owner-failed mark and the unbuildable time survive for a key that still exists.
		/// </summary>
		public void Rebuild(IEnumerable<LaneObligation> obligations)
		{
			var old = new Dictionary<(LaneFootprint, LaneFootprint), (LaneObligation Was, int Index)>();
			foreach (var o in list)
				old[(o.Gate, o.Side)] = (o, o.Index);

			list.Clear();
			var seen = new HashSet<(LaneFootprint, LaneFootprint)>();
			foreach (var o in obligations)
				if (seen.Add((o.Gate, o.Side)))
					list.Add(o);

			list.Sort(LaneObligation.CompareKeys);
			var moved = new Dictionary<int, int>();
			for (var i = 0; i < list.Count; i++)
			{
				var o = list[i];
				o.Index = i;
				o.Standing = 0;
				if (old.TryGetValue((o.Gate, o.Side), out var was))
				{
					moved[was.Index] = i;
					if (!ReferenceEquals(was.Was, o))
					{
						o.OwnerFailed = was.Was.OwnerFailed;
						o.UnbuildableUntil = was.Was.UnbuildableUntil;
					}
				}
			}

			for (var p = pledges.Count - 1; p >= 0; p--)
			{
				if (moved.TryGetValue(pledges[p].Index, out var now))
					pledges[p] = new Pledge(now, pledges[p].Member, pledges[p].Value, pledges[p].Expiry);
				else
					pledges.RemoveAt(p);
			}

			jobs.Clear();
			jobCursor = 0;
			nextUnbuildable = int.MinValue;
			Generation++;
		}

		void Touch(int index)
		{
			foreach (var sweep in sweeps)
				sweep.NoteChange(index);
		}

		/// <summary>A defence confirmed placed (positive value) or lost (the same cell and range, negative value).</summary>
		public void QueueCover(CPos cell, int rangeCells, long value)
		{
			if (value != 0 && list.Count > 0)
				jobs.Enqueue(new CoverJob(cell, rangeCells, value));
		}

		/// <summary>Applies queued cover in key order, one range test per unit. Returns the units used.</summary>
		public int StepCover(int budget)
		{
			var used = 0;
			while (jobs.Count > 0 && used < budget)
			{
				var job = jobs.Peek();
				var reach = (long)job.RangeCells * job.RangeCells;
				while (jobCursor < list.Count && used < budget)
				{
					var o = list[jobCursor];
					used++;
					if ((o.Gate.Middle - job.Cell).LengthSquared <= reach)
					{
						o.Standing = Math.Max(0, o.Standing + job.Value);
						Touch(jobCursor);
					}

					jobCursor++;
				}

				if (jobCursor >= list.Count)
				{
					jobs.Dequeue();
					jobCursor = 0;
				}
			}

			return used;
		}

		/// <summary>Standing cover plus the live pledges (note 03 section 3.4).</summary>
		public long Cover(int index, int tick)
		{
			var cover = list[index].Standing;
			foreach (var p in pledges)
				if (p.Index == index && tick < p.Expiry)
					cover += p.Value;

			return cover;
		}

		public bool HasLivePledge(int index, string member, int tick)
		{
			foreach (var p in pledges)
				if (p.Index == index && tick < p.Expiry && string.Equals(p.Member, member, StringComparison.Ordinal))
					return true;

			return false;
		}

		/// <summary>A member assigns a ready or queued defence to the gate. The owner pledging again takes the gate back from its helpers.</summary>
		public void AddPledge(int index, string member, long value, int expiryTick)
		{
			pledges.Add(new Pledge(index, member, value, expiryTick));
			var o = list[index];
			if (string.Equals(o.Owner, member, StringComparison.Ordinal))
				o.OwnerFailed = false;

			Touch(index);
		}

		/// <summary>
		/// The member's oldest pledge at the gate ends: placed (it becomes standing cover through a cover job), or refused / unbuildable
		/// (<paramref name="failed"/>; for the owner this lets a helper act).
		/// </summary>
		public void EndPledge(int index, string member, bool failed)
		{
			for (var p = 0; p < pledges.Count; p++)
				if (pledges[p].Index == index && string.Equals(pledges[p].Member, member, StringComparison.Ordinal))
				{
					pledges.RemoveAt(p);
					break;
				}

			var o = list[index];
			if (failed && string.Equals(o.Owner, member, StringComparison.Ordinal))
				o.OwnerFailed = true;

			Touch(index);
		}

		/// <summary>Drops pledges whose time ran out. An owner's pledge that ran out unfulfilled lets a helper act.</summary>
		public void Expire(int tick)
		{
			// The end of an unbuildable time is an event too: the gate is noted as changed, so a sweep result that ranked it out looks at it again.
			if (tick >= nextUnbuildable)
			{
				nextUnbuildable = int.MaxValue;
				for (var i = 0; i < list.Count; i++)
				{
					var until = list[i].UnbuildableUntil;
					if (until == int.MinValue)
						continue;

					if (tick >= until)
					{
						list[i].UnbuildableUntil = int.MinValue;
						Touch(i);
					}
					else
						nextUnbuildable = Math.Min(nextUnbuildable, until);
				}
			}

			for (var p = pledges.Count - 1; p >= 0; p--)
			{
				if (tick < pledges[p].Expiry)
					continue;

				var o = list[pledges[p].Index];
				if (string.Equals(o.Owner, pledges[p].Member, StringComparison.Ordinal))
					o.OwnerFailed = true;

				Touch(pledges[p].Index);
				pledges.RemoveAt(p);
			}
		}

		public void MarkUnbuildable(int index, string member, int untilTick)
		{
			var o = list[index];
			o.UnbuildableUntil = Math.Max(o.UnbuildableUntil, untilTick);
			nextUnbuildable = Math.Min(nextUnbuildable, o.UnbuildableUntil);
			if (string.Equals(o.Owner, member, StringComparison.Ordinal))
				o.OwnerFailed = true;

			Touch(index);
		}

		public void SetApplicable(int index, bool applicable)
		{
			if (list[index].Applicable == applicable)
				return;

			list[index].Applicable = applicable;
			Touch(index);
		}

		public void SetExtra(int index, long extra)
		{
			if (list[index].Extra == extra)
				return;

			list[index].Extra = extra;
			Touch(index);
		}

		/// <summary>
		/// Who may place at the gate now (note 03 section 3.4): the owner, unless it is defeated or failed there and holds no live pledge;
		/// then the next member after it in name order that can build there. <paramref name="members"/> in ordinal name order.
		/// </summary>
		public string ActingOwner(int index, IReadOnlyList<string> members, int tick, Func<string, bool> defeated, Func<string, bool> canBuild)
		{
			var o = list[index];
			if (o.Owner == null)
				return null;

			var ownerOut = defeated(o.Owner);
			if (!ownerOut && (!o.OwnerFailed || HasLivePledge(index, o.Owner, tick)))
				return o.Owner;

			var at = -1;
			for (var i = 0; i < members.Count; i++)
				if (string.Equals(members[i], o.Owner, StringComparison.Ordinal))
					at = i;

			for (var step = 1; step <= members.Count; step++)
			{
				var candidate = members[(at + step + members.Count) % members.Count];
				if (!string.Equals(candidate, o.Owner, StringComparison.Ordinal) && !defeated(candidate) && canBuild(candidate))
					return candidate;
			}

			return ownerOut ? null : o.Owner;
		}

		/// <summary>The live rank of an obligation for one seat: none unless it is applicable, buildable now and this seat's to place.</summary>
		public LaneRank Rank(int index, int tick, long floor, bool seatMayPlace)
		{
			var o = list[index];
			if (!seatMayPlace || !o.Applicable || tick < o.UnbuildableUntil)
				return LaneRank.NoneAt(index);

			return LaneRank.Of(index, Cover(index, tick), floor, o.Extra);
		}
	}

	/// <summary>
	/// One seat's sweep over ALL obligations (note 04 B, note 05 C). A cursor walks them in key order under the seat's budget and keeps the
	/// best few. Changes that arrive while it runs do not restart it: they are noted (a bounded list). At the moment of a placement the
	/// kept few and every noted change are ranked again on the LIVE state, so a stale sweep can delay a gate placement and can never place
	/// against the live state; an extra can not win after a floor opened. More noted changes than the list holds = no gate placement from
	/// this result (the coverage rule) and a new sweep. Only a new obligations generation discards a sweep.
	/// </summary>
	public sealed class LaneSweep
	{
		readonly int keep;
		readonly int maxChanges;
		readonly List<LaneRank> running = [];
		readonly List<int> runningChanges = [];
		readonly List<int> result = [];
		readonly List<int> resultChanges = [];
		bool runningOverflow;
		bool resultOverflow;
		int cursor;
		int generation = -1;

		public bool Running { get; private set; }
		public bool HasResult { get; private set; }
		public bool Requested { get; private set; } = true;
		public int Completed { get; private set; }

		public LaneSweep(int keep, int maxChanges)
		{
			this.keep = Math.Max(1, keep);
			this.maxChanges = Math.Max(1, maxChanges);
		}

		public bool HasWork => Running || Requested;

		public void Request() => Requested = true;

		internal void NoteChange(int index)
		{
			Requested = true;
			Note(runningChanges, ref runningOverflow, Running, index);
			Note(resultChanges, ref resultOverflow, HasResult, index);
		}

		void Note(List<int> changes, ref bool overflow, bool active, int index)
		{
			if (!active || overflow || changes.Contains(index))
				return;

			if (changes.Count >= maxChanges)
				overflow = true;
			else
				changes.Add(index);
		}

		/// <summary>Examines obligations from the cursor, one per unit. <paramref name="rank"/> reads the live state. Returns the units used.</summary>
		public int Step(LaneObligations store, int budget, Func<int, LaneRank> rank)
		{
			if (store.Generation != generation)
			{
				generation = store.Generation;
				Running = false;
				HasResult = false;
				result.Clear();
				resultChanges.Clear();
				resultOverflow = false;
				Requested = true;
			}

			if (!Running)
			{
				if (!Requested)
					return 0;

				Requested = false;
				Running = true;
				cursor = 0;
				running.Clear();
				runningChanges.Clear();
				runningOverflow = false;
			}

			var used = 0;
			while (cursor < store.Count && used < budget)
			{
				used++;
				var r = rank(cursor++);
				if (!r.Qualifies)
					continue;

				var at = running.Count;
				while (at > 0 && r.Before(running[at - 1]))
					at--;

				if (at < keep)
				{
					running.Insert(at, r);
					if (running.Count > keep)
						running.RemoveAt(running.Count - 1);
				}
			}

			if (cursor >= store.Count)
			{
				result.Clear();
				foreach (var r in running)
					result.Add(r.Index);

				resultChanges.Clear();
				resultChanges.AddRange(runningChanges);
				resultOverflow = runningOverflow;
				Running = false;
				HasResult = true;
				Completed++;
			}

			return used;
		}

		/// <summary>
		/// The obligation to place at now, or -1 for the coverage rule. Ranks the kept few and the noted changes on the live state.
		/// <paramref name="floorOpen"/>: the choice is in the floor phase.
		/// </summary>
		public int Choose(LaneObligations store, Func<int, LaneRank> rank, out bool floorOpen)
		{
			floorOpen = false;
			if (!HasResult || store.Generation != generation)
				return -1;

			if (resultOverflow)
			{
				Requested = true;
				return -1;
			}

			var best = LaneRank.NoneAt(-1);
			foreach (var index in result)
				Consider(rank(index), ref best);

			foreach (var index in resultChanges)
				if (!result.Contains(index))
					Consider(rank(index), ref best);

			if (!best.Qualifies)
				return -1;

			floorOpen = best.Phase == LaneRank.Floor;
			return best.Index;
		}

		static void Consider(in LaneRank r, ref LaneRank best)
		{
			if (r.Qualifies && (!best.Qualifies || r.Before(best)))
				best = r;
		}
	}

	/// <summary>
	/// The fixed order of one seat's lane work inside its grant (note 05 C): tables, cover jobs, the sweep. So that the earlier kinds can
	/// not starve the later ones under a constant stream of updates, every kind that has work is first given an equal part of the grant;
	/// what a kind does not use goes on in the same order.
	/// </summary>
	public static class LaneSeatWork
	{
		/// <summary>Each step takes a budget and returns the units it used; a step without work returns 0. Returns the units used in all.</summary>
		public static int Run(int grant, Func<int, int> tables, Func<int, int> cover, Func<int, int> sweep, bool tablesWork, bool coverWork, bool sweepWork)
		{
			if (grant <= 0)
				return 0;

			var kinds = (tablesWork ? 1 : 0) + (coverWork ? 1 : 0) + (sweepWork ? 1 : 0);
			if (kinds == 0)
				return 0;

			var part = Math.Max(1, grant / kinds);
			var used = 0;
			if (tablesWork)
				used += tables(Math.Min(part, grant - used));

			if (coverWork && used < grant)
				used += cover(Math.Min(part, grant - used));

			if (sweepWork && used < grant)
				used += sweep(Math.Min(part, grant - used));

			// The rest, in the same order.
			if (tablesWork && used < grant)
				used += tables(grant - used);

			if (coverWork && used < grant)
				used += cover(grant - used);

			if (sweepWork && used < grant)
				used += sweep(grant - used);

			return used;
		}
	}
}
