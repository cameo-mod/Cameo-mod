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

using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// TP-2 S2 item (f), F3 + F4 (design TP2_S2F_QUOTA_DESIGN_01 9b6bf960, Orchestrator ruling: option A with a FIFO carry).
	/// The admission rule of the per-tick pair quota, per bot:
	/// - F4: the first squad admitted in a tick is always admitted (a 40 x 24 squad must be able to plan under any quota);
	/// - a later squad is admitted while used + cost stays within the quota;
	/// - F3: a refused squad is carried in a queue ordered by refusal tick, then squad sequence. The oldest carried squad (the head)
	///   is admitted even over the quota, at most one such carry per tick; the others are admitted only within the quota and keep
	///   their place. Worst case per tick: the first squad plus one carried squad. N carried squads wait at most N ticks.
	/// - A carried squad that stops visiting (no visit for 2 x its measured interval: dead, disbanded or out of the attack state)
	///   leaves the queue, so it never blocks the head.
	/// Pure and deterministic: integer ticks only, no dictionary, no allocation after the queue has grown.
	/// </summary>
	public sealed class TargetPrioQuotaGate
	{
		struct Carry
		{
			public int Seq;
			public int RefusedTick;
			public int LastVisit;
			public int Interval;
		}

		readonly List<Carry> carry = new();
		int admittedTick = -1;
		int carryOverTick = -1;

		/// <summary>Squads in the queue, head first.</summary>
		public int CarriedCount => carry.Count;

		/// <summary>The squad sequence at queue position <paramref name="k"/> (0 = head).</summary>
		public int SeqAt(int k) => carry[k].Seq;

		/// <summary>True when the squad <paramref name="seq"/> waits in the queue.</summary>
		public bool IsCarried(int seq) => IndexOf(seq) >= 0;

		/// <summary>
		/// One planning visit of squad <paramref name="seq"/> at <paramref name="now"/> with its measured visit
		/// <paramref name="interval"/>. <paramref name="used"/> is the bot's quota use this tick (already including this visit's
		/// prep), <paramref name="cost"/> the plan's charge. True = plan now; false = keep the last plan (the squad is carried).
		/// </summary>
		public bool Admit(int seq, int now, int interval, long used, long cost, int quota)
		{
			var index = IndexOf(seq);
			if (index >= 0)
			{
				var c = carry[index];
				c.LastVisit = now;
				c.Interval = interval;
				carry[index] = c;
			}

			Prune(now);
			index = IndexOf(seq);

			var over = admittedTick == now && used + cost > quota;
			if (!over)
			{
				if (index >= 0)
					carry.RemoveAt(index);

				admittedTick = now;
				return true;
			}

			if (index == 0 && carryOverTick != now)
			{
				carryOverTick = now;
				carry.RemoveAt(0);
				admittedTick = now;
				return true;
			}

			if (index < 0)
			{
				// Refusal order: refusal tick, then squad sequence. A new refusal has the newest tick, so it goes after every
				// entry of an older tick and after the lower sequences of this tick.
				var pos = carry.Count;
				while (pos > 0 && carry[pos - 1].RefusedTick == now && carry[pos - 1].Seq > seq)
					pos--;

				carry.Insert(pos, new Carry { Seq = seq, RefusedTick = now, LastVisit = now, Interval = interval });
			}

			return false;
		}

		/// <summary>The squad no longer needs a plan (no target or no shooter this visit): it leaves the queue.</summary>
		public void Leave(int seq)
		{
			var index = IndexOf(seq);
			if (index >= 0)
				carry.RemoveAt(index);
		}

		void Prune(int now)
		{
			for (var k = carry.Count - 1; k >= 0; k--)
				if (now - carry[k].LastVisit > 2 * System.Math.Max(1, carry[k].Interval))
					carry.RemoveAt(k);
		}

		int IndexOf(int seq)
		{
			for (var k = 0; k < carry.Count; k++)
				if (carry[k].Seq == seq)
					return k;

			return -1;
		}
	}
}
