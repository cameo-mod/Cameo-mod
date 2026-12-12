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

			/// <summary>G_REF_2_PARK_ORPHAN_RCA_01 C2: how many earlier follows of this field ended expired (reached again after a wait park ran out with no refinery).</summary>
			public readonly int Repeat;
			public string LastBlocker;
			public int LastTick = int.MinValue / 2;

			public Slot(int field, CPos center, int since)
				: this(field, center, since, 0) { }

			public Slot(int field, CPos center, int since, int repeat)
			{
				Field = field;
				Center = center;
				Since = since;
				Repeat = repeat;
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

			/// <summary>G_REF_2_PARK_ORPHAN_RCA_01 C2: the field's refinery-wait park has ended (the follow then closes as expired unless the refinery stands).</summary>
			public readonly bool WaitOver;

			/// <summary>G_REF_2_PARK_ORPHAN_RCA_01 F2: null = the field has an unblocked anchor in the kept claim order; else why not: served, blocked or no_demand.</summary>
			public readonly string ClaimDetail;

			public Observation(bool present, bool parked, bool refineryNear, bool queued, bool producing, bool noCash, bool valueCap, string queueBusyItem, string earlierStage, bool wanted)
				: this(present, parked, refineryNear, queued, producing, noCash, valueCap, queueBusyItem, earlierStage, wanted, false, null) { }

			public Observation(bool present, bool parked, bool refineryNear, bool queued, bool producing, bool noCash, bool valueCap, string queueBusyItem, string earlierStage, bool wanted,
				bool waitOver, string claimDetail)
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
				WaitOver = waitOver;
				ClaimDetail = claimDetail;
			}
		}

		/// <summary>The F2 claim details, exactly these values (Fable N3: the economy design M8 reads them).</summary>
		public const string ClaimServed = "served";
		public const string ClaimBlocked = "blocked";
		public const string ClaimNoDemand = "no_demand";

		/// <summary>
		/// F2: the claim detail of a field from what the planner already holds. inOrderUnblocked = an anchor of the field is in the kept claim order and not blocked (null, no
		/// blocker); else served (an anchor of the field is served) before blocked (an anchor is blocked for claims) before no_demand (none of these: out of reach, out of demand,
		/// no flush site, or no anchor).
		/// </summary>
		public static string ClaimDetailOf(bool inOrderUnblocked, bool anyServed, bool anyBlocked) =>
			inOrderUnblocked ? null : anyServed ? ClaimServed : anyBlocked ? ClaimBlocked : ClaimNoDemand;

		/// <summary>
		/// placed (an own refinery stands within reach of the field centre), abandoned (the field left the plan or was parked), expired (the refinery-wait park ended with no
		/// refinery; G_REF_2_PARK_ORPHAN_RCA_01 C2), producing, queued, or not_started.
		/// </summary>
		public static string StateOf(in Observation o) =>
			o.RefineryNear ? "placed"
			: !o.Present || o.Parked ? "abandoned"
			: o.WaitOver ? "expired"
			: o.Producing ? "producing"
			: o.Queued ? "queued"
			: "not_started";

		/// <summary>The first true condition wins: not_in_claim_order (F2: the claim does not hold the field, so cash and lanes do not matter yet), no_cash, value_cap, queue_busy, stage, not_wanted, else none.</summary>
		public static string BlockerOf(in Observation o) =>
			o.ClaimDetail != null ? "not_in_claim_order"
			: o.NoCash ? "no_cash"
			: o.ValueCap ? "value_cap"
			: o.QueueBusyItem != null ? "queue_busy"
			: o.EarlierStage != null ? "stage"
			: !o.Wanted ? "not_wanted"
			: "none";

		/// <summary>The item or stage the blocker carries ("" = none).</summary>
		public static string DetailOf(in Observation o, string blocker) =>
			blocker == "queue_busy" ? o.QueueBusyItem : blocker == "stage" ? o.EarlierStage : blocker == "not_in_claim_order" ? o.ClaimDetail : "";

		/// <summary>The slot ends with this state (placed, abandoned or expired): the last row and the closing row are written and the slot clears.</summary>
		public static bool Ends(string state) => state == "placed" || state == "abandoned" || state == "expired";

		/// <summary>A row is due when the slot ends, the blocker changed, or <see cref="RepeatTicks"/> passed.</summary>
		public static bool Due(Slot slot, string state, string blocker, int tick) =>
			Ends(state) || blocker != slot.LastBlocker || tick - slot.LastTick >= RepeatTicks;

		/// <summary>A crawl_stop refinery_reachable on <paramref name="field"/>: its slot starts (a second stop on the same field restarts it).</summary>
		public static void Start(Dictionary<int, Slot> slots, int field, CPos center, int tick) =>
			slots[field] = new Slot(field, center, tick);

		/// <summary>C2: a start that carries the field's repeat count (earlier follows of it that ended expired).</summary>
		public static void Start(Dictionary<int, Slot> slots, int field, CPos center, int tick, int repeat) =>
			slots[field] = new Slot(field, center, tick, repeat);

		/// <summary>
		/// Fable K1 (review 70e76841): a field reached again while its slot is still open (both stop paths run before the follow update in one replan, so the replan in which
		/// the wait park ended re-reaches the field before the slot could see the end). The open slot is closed as expired: it is removed, the repeat count grows, and the
		/// slot is returned for its closing row (null = no open slot). Call before <see cref="Start(Dictionary{int, Slot}, int, CPos, int, int)"/>, which then reads the new count.
		/// </summary>
		public static Slot CloseForRestart(Dictionary<int, Slot> slots, Dictionary<int, int> repeats, int field)
		{
			if (!slots.TryGetValue(field, out var open))
				return null;

			slots.Remove(field);
			NoteEnd(repeats, field, "expired");
			return open;
		}

		/// <summary>C2: the repeat count after a follow of <paramref name="field"/> ended with <paramref name="state"/>: expired adds one, placed clears it, abandoned keeps it.</summary>
		public static void NoteEnd(Dictionary<int, int> repeats, int field, string state)
		{
			if (state == "expired")
				repeats[field] = repeats.TryGetValue(field, out var n) ? n + 1 : 1;
			else if (state == "placed")
				repeats.Remove(field);
		}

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

		/// <summary>
		/// C2: the one closing row of a follow (crawl_refinery_follow_end): end = placed / expired / abandoned, ticks since the stop, the blocker at the end (for expired: what held the
		/// refinery when the wait park ran out), and the repeat count. The acceptance counts reached WITH a refinery = end placed (Fable C2).
		/// </summary>
		public static BotDecisionLine EndLine(int seat, int tick, string module, Slot slot, string refinery, string state, string blocker, string detail)
		{
			return BotDecisionLine.Begin("decision", tick, module)
				.Int("seat", seat)
				.Str("decision", "crawl_refinery_follow_end")
				.Str("reason", state)
				.Int("field", slot.Field)
				.Str("refinery", refinery)
				.Int("age", tick - slot.Since)
				.Str("end", state)
				.Str("last_blocker", blocker)
				.Str("detail", detail ?? "")
				.Int("repeat", slot.Repeat);
		}
	}
}
