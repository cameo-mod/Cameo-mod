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

namespace OpenRA.Mods.CA.Traits
{
	// UPGRADE-QUEUE-01: the pure choice of the upgrade service, so it is testable without a world.
	public static class UpgradeServiceCA
	{
		/// <summary>One buildable item of a queue. Weight is the faction's UnitsToBuild weight, or -1 when the table does not list it. Since is the first tick the type was buildable (UpgradeCompletions.Since; 0 = unknown, all equal). TierUnlock (TECH-UPGRADE-01) = the rules say it unlocks something outside the upgrade queues.</summary>
		public readonly record struct Candidate(string Name, int Cost, int Weight, int Since = 0, bool TierUnlock = false)
		{
			public long? RoleValue { get; init; }
		}

		/// <summary>
		/// Index of the item to start, or -1. Free items (cost 0, promotions) are always eligible. A paid item needs
		/// no pause vote and no bank (user rule: no cash floor; OpenRA pays progressively). Items in <paramref name="excluded"/> (already in production in any queue)
		/// are never chosen. Among the eligible: a tier-unlocking item first (TECH-UPGRADE-01), then by value and cost (free, then higher weight, then lower cost); the waiting time
		/// (lowest Since = buildable longest) only breaks a tie in those, then a seeded stable hash of the name, then name (ordinal). No random draw.
		/// </summary>
		public static int Choose(IReadOnlyList<Candidate> items, ISet<string> excluded, bool paused, int tieSeed = 0)
		{
			var best = -1;
			for (var i = 0; i < items.Count; i++)
			{
				var c = items[i];
				if (excluded.Contains(c.Name))
					continue;

				var free = c.Cost <= 0;
				if (!free && (paused || c.RoleValue == 0))
					continue;

				if (best < 0 || Better(c, items[best], tieSeed))
					best = i;
			}

			return best;
		}

		/// <summary>PROD-BUSY-02: whether the unit-production pause votes hold the paid items of a served queue type (a type served through pause is never held).</summary>
		public static bool HeldByPause(bool pauseVoteUp, bool servedThroughPause) => pauseVoteUp && !servedThroughPause;

		/// <summary>UQ-02 BuildLimit gap: an item whose BuildLimit is reached is refused silently by ProductionQueue.ResolveOrder, so it must not be offered.</summary>
		public static bool AtBuildLimit(int buildLimit, int count) => buildLimit > 0 && count >= buildLimit;

		/// <summary>
		/// UQ-02: Choose over the items that are not at their BuildLimit. An at-limit item is dropped before the choice, so a
		/// pass never picks it. Returns the index into <paramref name="items"/>, or -1. limitOf is the BuildLimit (0 = none), countOf the owned + queued + reserved count.
		/// </summary>
		public static int ChooseBelowLimit(IReadOnlyList<Candidate> items, ISet<string> excluded, bool paused, Func<string, int> limitOf, Func<string, int> countOf, int tieSeed = 0)
		{
			var kept = new List<Candidate>(items.Count);
			var index = new List<int>(items.Count);
			for (var i = 0; i < items.Count; i++)
			{
				// limitOf first: an unlimited item (0) never reads countOf, so no world scan for it.
				var limit = limitOf(items[i].Name);
				if (limit > 0 && AtBuildLimit(limit, countOf(items[i].Name)))
					continue;

				kept.Add(items[i]);
				index.Add(i);
			}

			var k = Choose(kept, excluded, paused, tieSeed);
			return k < 0 ? -1 : index[k];
		}

		/// <summary>
		/// TECH-UPGRADE-01: the bid that gets the one paid start, as an index into <paramref name="bids"/>, or -1 with no bid. Each bid is the paid item one
		/// queue's own admission chose, so an item a queue refused never decides another queue's turn. Same order as Choose.
		/// </summary>
		public static int BestBid(IReadOnlyList<Candidate> bids, int tieSeed = 0) => Choose(bids, new HashSet<string>(), false, tieSeed);

		static bool Better(Candidate a, Candidate b, int tieSeed)
		{
			if (a.RoleValue.HasValue || b.RoleValue.HasValue)
			{
				if ((a.Cost <= 0) != (b.Cost <= 0))
					return a.Cost <= 0;
				if (a.RoleValue != b.RoleValue)
					return a.RoleValue.GetValueOrDefault() > b.RoleValue.GetValueOrDefault();
			}

			// TECH-UPGRADE-01: the next tech level first
			if (a.TierUnlock != b.TierUnlock)
				return a.TierUnlock;

			// then value and cost
			var aFree = a.Cost <= 0;
			var bFree = b.Cost <= 0;
			if (aFree != bFree)
				return aFree;

			if (a.Weight != b.Weight)
				return a.Weight > b.Weight;

			if (a.Cost != b.Cost)
				return a.Cost < b.Cost;

			// waiting time only breaks a tie: the one buildable longer goes first
			if (a.Since != b.Since)
				return a.Since < b.Since;

			// Exact ties (e.g. mutually exclusive free choices): a stable per-bot order, so the bots do not all take the first name.
			var ha = Mix(a.Name, tieSeed);
			var hb = Mix(b.Name, tieSeed);
			if (ha != hb)
				return ha < hb;

			return string.CompareOrdinal(a.Name, b.Name) < 0;
		}

		// FNV-1a over the name, seeded; deterministic across runs and machines (no string.GetHashCode).
		static uint Mix(string name, int seed)
		{
			var h = 2166136261u ^ (uint)seed;
			foreach (var ch in name)
				h = (h ^ ch) * 16777619u;

			return h;
		}
	}
}
