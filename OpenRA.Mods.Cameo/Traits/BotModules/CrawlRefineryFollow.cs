#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// CRAWL-FIX-E X5 (crawl_refinery_follow, log only; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_01/_02, review K3). After a crawl_stop refinery_reachable the planner follows the field until its
	/// refinery stands (placed) or the field leaves the plan (abandoned), and names what holds the refinery back. One slot PER FIELD (K3): two stops on different fields never overwrite
	/// each other, a second stop on the same field restarts that field's slot, and the map is bounded by the planner's field count (a slot clears on placed or abandoned).
	/// Pure and world-free: the planner hands in what it already holds; nothing here decides anything.
	/// </summary>
	public static class CrawlRefineryFollow
	{
		/// <summary>The same blocker is written again after this many ticks.</summary>
		public const int RepeatTicks = 1500;

		public sealed class Slot
		{
			public readonly int Field;
			public readonly CPos Center;
			public readonly int Since;
			public string LastBlocker;
			public int LastTick = int.MinValue / 2;

			public Slot(int field, CPos center, int since)
			{
				Field = field;
				Center = center;
				Since = since;
			}
		}

		/// <summary>What the planner sees of one followed field at a replan. <see cref="QueueBusyItem"/> = the item holding the full Building lanes (null = a lane is free); <see cref="EarlierStage"/> = the pipeline stage that won the last start when it was earlier than S7RefineryPerField (null = none).</summary>
		public readonly struct Observation
		{
			public readonly bool Present;
			public readonly bool Parked;
			public readonly bool RefineryNear;
			public readonly bool Queued;
			public readonly bool Producing;
			public readonly bool NoCash;
			public readonly bool ValueCap;
			public readonly string QueueBusyItem;
			public readonly string EarlierStage;
			public readonly bool Wanted;

			public Observation(bool present, bool parked, bool refineryNear, bool queued, bool producing, bool noCash, bool valueCap, string queueBusyItem, string earlierStage, bool wanted)
			{
				Present = present;
				Parked = parked;
				RefineryNear = refineryNear;
				Queued = queued;
				Producing = producing;
				NoCash = noCash;
				ValueCap = valueCap;
				QueueBusyItem = queueBusyItem;
				EarlierStage = earlierStage;
				Wanted = wanted;
			}
		}

		/// <summary>placed (an own refinery stands within reach of the field centre), abandoned (the field left the plan or was parked), producing, queued, or not_started.</summary>
		public static string StateOf(in Observation o) =>
			o.RefineryNear ? "placed"
			: !o.Present || o.Parked ? "abandoned"
			: o.Producing ? "producing"
			: o.Queued ? "queued"
			: "not_started";

		/// <summary>The first true condition wins: no_cash, value_cap, queue_busy, stage, not_wanted, else none.</summary>
		public static string BlockerOf(in Observation o) =>
			o.NoCash ? "no_cash"
			: o.ValueCap ? "value_cap"
			: o.QueueBusyItem != null ? "queue_busy"
			: o.EarlierStage != null ? "stage"
			: !o.Wanted ? "not_wanted"
			: "none";

		/// <summary>The item or stage the blocker carries ("" = none).</summary>
		public static string DetailOf(in Observation o, string blocker) =>
			blocker == "queue_busy" ? o.QueueBusyItem : blocker == "stage" ? o.EarlierStage : "";

		/// <summary>The slot ends with this state (placed or abandoned): the last row is written and the slot clears.</summary>
		public static bool Ends(string state) => state == "placed" || state == "abandoned";

		/// <summary>A row is due when the slot ends, the blocker changed, or <see cref="RepeatTicks"/> passed.</summary>
		public static bool Due(Slot slot, string state, string blocker, int tick) =>
			Ends(state) || blocker != slot.LastBlocker || tick - slot.LastTick >= RepeatTicks;

		/// <summary>A crawl_stop refinery_reachable on <paramref name="field"/>: its slot starts (a second stop on the same field restarts it).</summary>
		public static void Start(Dictionary<int, Slot> slots, int field, CPos center, int tick) =>
			slots[field] = new Slot(field, center, tick);

		/// <summary>
		/// One replan of one slot: the state and blocker, whether a row is due (then the slot remembers it), and the slot clears when it ends. False = no row this replan.
		/// </summary>
		public static bool Advance(Dictionary<int, Slot> slots, Slot slot, in Observation o, int tick, out string state, out string blocker)
		{
			state = StateOf(o);
			blocker = BlockerOf(o);
			var due = Due(slot, state, blocker, tick);
			if (due)
			{
				slot.LastBlocker = blocker;
				slot.LastTick = tick;
			}

			if (Ends(state))
				slots.Remove(slot.Field);

			return due;
		}

		public static BotDecisionLine Line(int seat, int tick, string module, Slot slot, string refinery, string state, string blocker, string detail)
		{
			return BotDecisionLine.Begin("decision", tick, module)
				.Int("seat", seat)
				.Str("decision", "crawl_refinery_follow")
				.Str("reason", blocker)
				.Int("field", slot.Field)
				.Str("refinery", refinery)
				.Int("age", tick - slot.Since)
				.Str("state", state)
				.Str("blocker", blocker)
				.Str("detail", detail ?? "");
		}
	}
}
