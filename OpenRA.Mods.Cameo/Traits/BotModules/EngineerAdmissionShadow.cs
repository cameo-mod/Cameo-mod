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

// DEV only: guarded out of the release mod assembly; the test assembly compiles it when the mod assembly does not have it (see the test csproj).
#if CAMEO_DEV_LOGGING || CAMEO_DEV_TEST_COMPILE
using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>Why the omniscient first pick was not the fogged first pick (ENG-FOG-COMPETENCE-01 D0b). Report labels only.</summary>
	public enum ShadowWhy
	{
		/// <summary>The two picks are the same target.</summary>
		None,

		/// <summary>Unseen, and no usable frozen record (or the record says dead).</summary>
		NoFrozenRecord,

		/// <summary>Unseen, and the remembered owner differs from the live owner.</summary>
		UnseenOwnerDiffers,

		/// <summary>Not admitted for another reason (relationship or the row-off visibility gate).</summary>
		NotAdmitted,

		/// <summary>The fogged pass had a pick and the omniscient list had none (a remembered target now owned by a non-eligible player).</summary>
		FogOnly,

		Dormant,
		Full,
		Claimed,

		/// <summary>A defended eligible target: the real pass would hold it behind an escort plan.</summary>
		EscortBlocked,

		/// <summary>Admitted and open, but the fogged ordering put another target first.</summary>
		RankedLower,
	}

	/// <summary>One capture candidate as the shadow sees it. Plain values, so the comparison is a pure function of its arguments.</summary>
	public readonly struct ShadowCand
	{
		public readonly uint Id;
		public readonly int Tier;
		/// <summary>The real ordering key within a tier: lower is first (priority pass: squared distance to the base; random pass: minus the sell value).</summary>
		public readonly long Key;
		public readonly int Value;
		public readonly bool Omni;
		public readonly bool Admitted;
		public readonly bool Unseen;
		public readonly bool HasRecord;
		public readonly bool OwnerDiffers;
		public readonly bool Dormant;
		public readonly bool Full;
		public readonly bool Claimed;
		public readonly bool EscortHeld;

		public ShadowCand(uint id, int tier, long distSq, int value, bool omni, bool admitted, bool unseen, bool hasRecord, bool ownerDiffers,
			bool dormant, bool full, bool claimed, bool escortHeld)
		{
			Id = id;
			Tier = tier;
			Key = distSq;
			Value = value;
			Omni = omni;
			Admitted = admitted;
			Unseen = unseen;
			HasRecord = hasRecord;
			OwnerDiffers = ownerDiffers;
			Dormant = dormant;
			Full = full;
			Claimed = claimed;
			EscortHeld = escortHeld;
		}

		/// <summary>The same candidate with the closing flags of the pick filled in (they are computed for the omniscient pick only).</summary>
		public ShadowCand WithFlags(bool dormant, bool full, bool claimed, bool escortHeld) =>
			new(Id, Tier, Key, Value, Omni, Admitted, Unseen, HasRecord, OwnerDiffers, dormant, full, claimed, escortHeld);

		/// <summary>The real pass takes a candidate only when it is admitted and open (not dormant, full, claimed or escort-held).</summary>
		public bool Open => Admitted && !Dormant && !Full && !Claimed && !EscortHeld;
	}

	/// <summary>
	/// ENG-FOG-COMPETENCE-01 D0b: the omniscient admission shadow. Pure and measurement-only: the candidate list is built by the caller from reads that
	/// draw no random number, queue no order and call no ConsiderEscort / BlockedByEscort / Danger / SafeRoute / TryRoute; this class only orders and compares.
	/// The ordering is the real one: shard tier, then distance to the base centre, then actor id (a stable tiebreak the report adds).
	/// </summary>
	public static class EngineerAdmissionShadow
	{
		static int Compare(in ShadowCand a, in ShadowCand b)
		{
			var c = a.Tier.CompareTo(b.Tier);
			if (c != 0)
				return c;

			c = a.Key.CompareTo(b.Key);
			return c != 0 ? c : a.Id.CompareTo(b.Id);
		}

		/// <summary>Index of the first omniscient candidate by the real ordering (tier, key, id), or -1.</summary>
		public static int First(IReadOnlyList<ShadowCand> list)
		{
			var best = -1;
			for (var i = 0; i < list.Count; i++)
			{
				if (!list[i].Omni)
					continue;

				if (best < 0 || Compare(list[i], list[best]) < 0)
					best = i;
			}

			return best;
		}

		/// <summary>
		/// The work budget of one sample, counted in ENUMERATED items (matches or not). <see cref="TryVisit"/> is false once the cap is passed; the
		/// sample is then truncated and the caller must not compare a partial search with a full one. A plain struct: no closure, no allocation.
		/// </summary>
		public struct Budget
		{
			readonly int cap;
			int seen;

			public Budget(int cap)
			{
				this.cap = cap;
				seen = 0;
				Truncated = false;
			}

			public bool Truncated { get; private set; }

			public bool TryVisit()
			{
				if (++seen <= cap)
					return true;

				Truncated = true;
				return false;
			}
		}

		/// <summary>
		/// A read-only snapshot of the real escort decision for one target (no plan is opened and none is changed): a defended, eligible target is held
		/// unless a plan for exactly this target exists and is ready.
		/// </summary>
		public static bool EscortHeld(bool escortsOn, bool eligible, int defence, bool planMatches, bool planReady) =>
			escortsOn && eligible && defence > 0 && !(planMatches && planReady);

		/// <summary>Why the omniscient pick (first of everything, no filter) is not the fogged pick (first of the open admitted ones).</summary>
		public static ShadowWhy Explain(in ShadowCand shadow, bool sameAsFogPick)
		{
			if (sameAsFogPick)
				return ShadowWhy.None;

			if (!shadow.Admitted)
				return shadow.Unseen && !shadow.HasRecord ? ShadowWhy.NoFrozenRecord
					: shadow.Unseen && shadow.OwnerDiffers ? ShadowWhy.UnseenOwnerDiffers
					: ShadowWhy.NotAdmitted;

			if (shadow.Dormant)
				return ShadowWhy.Dormant;

			if (shadow.Full)
				return ShadowWhy.Full;

			if (shadow.Claimed)
				return ShadowWhy.Claimed;

			return shadow.EscortHeld ? ShadowWhy.EscortBlocked : ShadowWhy.RankedLower;
		}
	}

	/// <summary>Counts of the shadow samples per reason, one tally per bot (cumulative). Report only.</summary>
	public sealed class ShadowTally
	{
		static readonly int Reasons = Enum.GetValues(typeof(ShadowWhy)).Length;
		readonly long[] byReason = new long[Reasons];

		public long Samples { get; private set; }

		public long Differing { get; private set; }

		/// <summary>Samples with no omniscient candidate at all.</summary>
		public long Empty { get; private set; }

		/// <summary>Samples whose enumeration hit the work cap: counted, never compared.</summary>
		public long Truncated { get; private set; }

		public void AddTruncated()
		{
			Samples++;
			Truncated++;
		}

		public void Add(bool hadShadowPick, bool hadFogPick, ShadowWhy why)
		{
			Samples++;
			if (!hadShadowPick)
			{
				if (hadFogPick)
				{
					byReason[(int)ShadowWhy.FogOnly]++;
					Differing++;
				}
				else
					Empty++;

				return;
			}

			byReason[(int)why]++;
			if (why != ShadowWhy.None)
				Differing++;
		}

		public long Count(ShadowWhy why) => byReason[(int)why];

		public string Summary(string label)
		{
			var sb = new System.Text.StringBuilder();
			sb.Append(label).Append("_samples=").Append(Samples).Append(' ').Append(label).Append("_differ=").Append(Differing).Append(' ').Append(label).Append("_empty=").Append(Empty).Append(' ').Append(label).Append("_truncated=").Append(Truncated);
			foreach (ShadowWhy w in Enum.GetValues(typeof(ShadowWhy)))
				sb.Append(' ').Append(label).Append('_').Append(w).Append('=').Append(byReason[(int)w]);

			return sb.ToString();
		}
	}
}
#endif
