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
	/// QUEUE-CAT-01 (Orchestrator ruling 12-13; addendum: infantry = Mobile + SharesCell + no AircraftInfo): the category of each production queue,
	/// derived at load from the buildables that list it (BuildableInfo.Queue). Pure: the engine facts come in as BuildableFacts.
	/// A queue takes the majority category of its buildables; a tie goes to the first category in TieOrder.
	/// </summary>
	public static class QueueCategoryCA
	{
		public enum Category { Unit, Infantry, Aircraft, Upgrade, Building }

		/// <summary>The engine facts of one buildable actor: a Mobile trait, a SharesCell locomotor, an AircraftInfo, a BuildingInfo.</summary>
		public readonly record struct BuildableFacts(bool Mobile, bool Aircraft, bool Building, bool SharesCell);

		/// <summary>The four queue sets the unit builder reads. Each keeps its literal array's order first; new names follow in ordinal order.</summary>
		public readonly record struct QueueSets(string[] UnitQueues, string[] IdleQueueFloorQueues, string[] UnitMixAircraftQueues, string[] UpgradeServiceQueues);

		/// <summary>One queue's decision: its category, whether the top count was tied (the tie-break decided it), its buildable count, and the count per category (Unit, Infantry, Aircraft, Upgrade, Building).</summary>
		public readonly record struct QueueSummary(Category Category, bool Tied, int Buildables, int[] Counts);

		static readonly Category[] TieOrder = { Category.Unit, Category.Infantry, Category.Aircraft, Category.Upgrade, Category.Building };

		public static Category CategoryOf(BuildableFacts f) =>
			f.Building ? Category.Building
			: f.Aircraft ? Category.Aircraft
			: f.Mobile && f.SharesCell ? Category.Infantry
			: f.Mobile ? Category.Unit
			: Category.Upgrade;

		public static IReadOnlyDictionary<string, QueueSummary> Describe(IEnumerable<(string Queue, BuildableFacts Facts)> memberships)
		{
			var tally = new Dictionary<string, int[]>(StringComparer.Ordinal);
			foreach (var (queue, facts) in memberships)
			{
				if (!tally.TryGetValue(queue, out var counts))
					tally[queue] = counts = new int[5];
				counts[(int)CategoryOf(facts)]++;
			}

			var result = new Dictionary<string, QueueSummary>(StringComparer.Ordinal);
			foreach (var kv in tally)
			{
				var best = TieOrder[0];
				foreach (var c in TieOrder)
					if (kv.Value[(int)c] > kv.Value[(int)best])
						best = c;

				var top = kv.Value[(int)best];
				var tied = TieOrder.Count(c => kv.Value[(int)c] == top) > 1;
				result[kv.Key] = new QueueSummary(best, tied, kv.Value.Sum(), kv.Value);
			}

			return result;
		}

		public static IReadOnlyDictionary<string, Category> ClassifyQueues(IEnumerable<(string Queue, BuildableFacts Facts)> memberships) =>
			Describe(memberships).ToDictionary(kv => kv.Key, kv => kv.Value.Category, StringComparer.Ordinal);

		public static QueueSets Derive(IEnumerable<(string Queue, BuildableFacts Facts)> memberships,
			string[] literalUnit, string[] literalFloor, string[] literalAir, string[] literalUpgrade)
		{
			var classes = ClassifyQueues(memberships);
			return new QueueSets(
				Ordered(classes, literalUnit, Category.Unit, Category.Infantry, Category.Aircraft),
				Ordered(classes, literalFloor, Category.Infantry),
				Ordered(classes, literalAir, Category.Aircraft),
				Ordered(classes, literalUpgrade, Category.Upgrade));
		}

		static string[] Ordered(IReadOnlyDictionary<string, Category> classes, string[] preferred, params Category[] categories)
		{
			return classes.Where(kv => categories.Contains(kv.Value)).Select(kv => kv.Key)
				.OrderBy(q => Array.IndexOf(preferred, q) < 0 ? int.MaxValue : Array.IndexOf(preferred, q))
				.ThenBy(q => q, StringComparer.Ordinal)
				.ToArray();
		}
	}
}
