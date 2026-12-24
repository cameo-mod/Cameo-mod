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
using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// RICH-BANK-01 (row rich_bank_production_01): which production buildings a rich bank wants. Pure: no world, no random draw, no names of its own.
	/// </summary>
	public static class RichBankCA
	{
		/// <summary>One own unit queue: its type, whether an item is in it (an MCV counts), and the cash it spends per 1000 ticks.</summary>
		public readonly record struct Queue(string Type, bool Busy, long RateMilli);

		/// <summary>One production building the bot may add now, in the order of the production cycle, with the queue types it produces.</summary>
		public readonly record struct Producer(string Name, IReadOnlyCollection<string> Produces);

		/// <summary>The bank test of PROD-CAP-01 holds, the opening is over, economy growth is open and no production building is on its way.</summary>
		public static bool Open(bool bankShortOfFactories, bool opening, bool growthOpen, int pendingProducers) =>
			bankShortOfFactories && !opening && growthOpen && pendingProducers == 0;

		/// <summary>
		/// Whether a refinery start yields to a wanted production building: refineries 1 and 2 never do (standing and queued ones count), and neither does any refinery while a
		/// reached field has none.
		/// </summary>
		public static bool RefineryYields(int standingAndQueued, bool reachedFieldUnserved) => standingAndQueued >= 2 && !reachedFieldUnserved;

		/// <summary>Whether the sweep offers the ordinary production cycle without this row: its source has a trigger and its stage is open (BaseBuildTiersCA).</summary>
		public static bool CycleOpen(bool source, bool capacityShort, int tierLine, int bank) => source && (capacityShort || (tierLine > 0 && bank >= tierLine));

		/// <summary>RICH-BANK-BEFORE-TECH-01 (Orchestrator ruling): this many wanted production buildings in a row, then one tech building gets the slot.</summary>
		public const int StartsPerTech = 2;

		/// <summary>Whether the next free slot belongs to the tech turn first.</summary>
		public static bool TechTurn(int startsSinceTech) => startsSinceTech >= StartsPerTech;

		/// <summary>The count after a start: a tech building ends the row, a wanted production building adds one, anything else (a refinery, a plant) leaves it.</summary>
		public static int StartsSinceTech(int starts, bool wantedProducer, bool tech) => tech ? 0 : wantedProducer && starts < StartsPerTech ? starts + 1 : starts;

		/// <summary>
		/// The buildings whose own unit queues are all busy, the type with the highest spend per queue first; equal types keep the order of the cycle.
		/// A type with an idle own queue, or with no own queue yet (its first building is not this row's business), is left out. Null = none.
		/// </summary>
		public static IReadOnlyList<string> Wants(IReadOnlyList<Producer> producers, IReadOnlyList<Queue> queues)
		{
			var wants = new List<(string Name, long Rate)>();
			foreach (var producer in producers)
			{
				var count = 0;
				var idle = false;
				var rate = 0L;
				foreach (var queue in queues)
				{
					if (!producer.Produces.Contains(queue.Type))
						continue;

					count++;
					idle |= !queue.Busy;
					rate += queue.RateMilli;
				}

				if (count > 0 && !idle)
					wants.Add((producer.Name, rate / count));
			}

			// OrderByDescending is stable, so equal rates keep the cycle order.
			return wants.Count == 0 ? null : wants.OrderByDescending(w => w.Rate).Select(w => w.Name).ToList();
		}

		/// <summary>Standing and last busy spend by production queue type. Missing types keep their last observed rate.</summary>
		public sealed class ProducerHistory
		{
			readonly Dictionary<string, long> seen = new(StringComparer.Ordinal);
			readonly HashSet<string> standing = new(StringComparer.Ordinal);

			public void BeginStanding() => standing.Clear();

			public void NoteStanding(string type)
			{
				standing.Add(type);
				seen.TryAdd(type, 0);
			}

			public void NoteRates(IReadOnlyList<Queue> queues)
			{
				foreach (var rates in queues.Where(q => q.Busy).GroupBy(q => q.Type, StringComparer.Ordinal))
					if (seen.ContainsKey(rates.Key))
						seen[rates.Key] = rates.Sum(q => q.RateMilli);
			}

			public bool HasLoss => standing.Count < seen.Count;

			public IReadOnlyList<string> Wants(IEnumerable<Producer> candidates, IReadOnlySet<string> pending)
			{
				var wants = new List<(string Name, long Rate)>();
				foreach (var candidate in candidates)
				{
					var best = -1L;
					foreach (var type in candidate.Produces)
						if (!standing.Contains(type) && !pending.Contains(type) && seen.TryGetValue(type, out var rate))
							best = Math.Max(best, rate);

					if (best >= 0)
						wants.Add((candidate.Name, best));
				}

				return wants.Count == 0 ? null : wants.OrderByDescending(w => w.Rate)
					.ThenBy(w => w.Name, StringComparer.Ordinal).Select(w => w.Name).ToArray();
			}
		}

		public static bool HasFirstTwoRefineries(int standingAndQueued) => standingAndQueued >= 2;

		// Only a unique, just-started building can be refunded by this row. Fifteen percent bounds sunk cost.
		public static bool MayPreempt(bool ready, bool protectedItem, int cost, int remaining, int sameName) =>
			!ready && !protectedItem && sameName == 1 && cost > 0 && (long)(cost - remaining) * 100 <= (long)cost * 15;
	}
}
