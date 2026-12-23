#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// FIELD-ORDER-VALUE-01 (USER 12-22: the bots doubled up on ore and took the richer field late or never). The expected income of a resource field as one
	/// number: value per unit, weighed by the stock, the way to it and the remembered danger. Pure integer rules; the module reads the map and the knobs.
	/// Generic: the values come from the rules (ResourceValues), never from a map or a resource name.
	/// </summary>
	public static class FieldScoreCA
	{
		// Fixed guards, not behaviour numbers: how often the learned weights are read again, and the scale that keeps integer division exact enough.
		public const int RefreshTicks = 250;
		public const long Scale = 1000000;
		public const long MaxStock = 1000000000;

		/// <summary>
		/// value x stock / (stock + stockHalf) / (distBase + distance), then x dangerHalf / (dangerHalf + danger). Higher is better. A field with no known
		/// value or stock scores 0 (it keeps its place by distance among other zeros). Equal fields: the nearer one scores higher.
		/// </summary>
		public static long Score(int valuePerUnit, long stock, int distCells, int danger, int distBase, int stockHalf, int dangerHalf)
		{
			if (valuePerUnit <= 0 || stock <= 0)
				return 0;

			stock = Math.Min(stock, MaxStock);
			var score = valuePerUnit * Scale;
			score = score * stock / (stock + Math.Max(1, stockHalf));
			score /= Math.Max(1, distBase) + Math.Max(0, distCells);
			if (danger > 0)
				score = score * Math.Max(1, dangerHalf) / (Math.Max(1, dangerHalf) + (long)danger);

			return score;
		}

		/// <summary>The mean value of one unit of a field that may hold several resource types: credits of the full field / units of the full field.</summary>
		public static int MeanValue(long credits, long units) => units <= 0 || credits <= 0 ? 0 : (int)Math.Min(int.MaxValue, credits / units);

		/// <summary>Stage S2a, the crawl: the learned weight of the resource value in a field's worth (percent; 0 = cells only, 100 = the value of one unit, which is the income per harvester load, 200 = that value counts double).</summary>
		public const string CrawlWeightKnob = "field.crawl_value_weight_pct";
		public const int MinCrawlWeight = 0;
		public const int MaxCrawlWeight = 200;
		public const int MaxWorthPermille = 10000;

		/// <summary>The mean value of one unit against the cheapest resource of the map, in per mille (1000 = the cheapest; never below it, capped at <see cref="MaxWorthPermille"/>).</summary>
		public static int WorthPermille(int meanValue, int baseValue) =>
			baseValue <= 0 || meanValue <= baseValue ? 1000 : (int)Math.Min(MaxWorthPermille, (long)meanValue * 1000 / baseValue);

		/// <summary>
		/// A field's worth for the crawl: its resource cells scaled by the value of what lies on them. The base is the cheapest entry of ResourceValues, so the
		/// numbers rise on a one-resource map too when that resource is not the cheapest; the ORDER there is unchanged (the score is linear in the value).
		/// Weight 0 gives the cell count for every field.
		/// </summary>
		public static int Worth(int cells, int worthPermille, int weightPercent)
		{
			if (cells <= 0)
				return cells;

			var extra = (long)(Math.Clamp(worthPermille, 1000, MaxWorthPermille) - 1000) * Math.Clamp(weightPercent, MinCrawlWeight, MaxCrawlWeight) / 100;
			return (int)Math.Min(int.MaxValue, cells * (1000 + extra) / 1000);
		}

		/// <summary>
		/// One field per group: of the entries that share a group (>= 0), only the first keeps its place; the others move behind every first, in their
		/// order. Entries of no group (-1) are their own field. Stable; the input is not modified.
		/// </summary>
		public static List<T> OnePerGroupFirst<T>(IReadOnlyList<T> ordered, Func<T, int> group)
		{
			var result = new List<T>(ordered.Count);
			var later = new List<T>();
			var seen = new HashSet<int>();
			foreach (var item in ordered)
			{
				var g = group(item);
				if (g < 0 || seen.Add(g))
					result.Add(item);
				else
					later.Add(item);
			}

			result.AddRange(later);
			return result;
		}

		/// <summary>
		/// Reorders a refinery claim order in place. Entries whose field is open (no refinery stands on its resource patch and none is on the way) come first:
		/// by <paramref name="score"/>, highest first (null = their order as it was; equal scores keep their order), one entry per patch before a second of the
		/// same patch. The entries of fields that are not open follow in their old order, and a tier 1 among them becomes tier 2: it is a second refinery.
		/// Nothing is added or removed.
		/// </summary>
		public static void Reorder(List<int> order, Func<int, bool> open, Func<int, int> group, Func<int, long> score, int[] tiers)
		{
			if (order.Count == 0)
				return;

			var first = new List<(int Anchor, long Score, int Pos)>(order.Count);
			var rest = new List<int>();
			for (var i = 0; i < order.Count; i++)
			{
				var a = order[i];
				if (open(a))
					first.Add((a, score == null ? 0 : score(a), i));
				else
				{
					rest.Add(a);
					if (tiers != null && a >= 0 && a < tiers.Length && tiers[a] == 1)
						tiers[a] = 2;
				}
			}

			if (score != null)
				first.Sort((x, y) => x.Score != y.Score ? y.Score.CompareTo(x.Score) : x.Pos.CompareTo(y.Pos));

			order.Clear();
			foreach (var entry in OnePerGroupFirst(first, e => group(e.Anchor)))
				order.Add(entry.Anchor);

			order.AddRange(rest);
		}

		/// <summary>
		/// A stable partition in place: the entries whose field is safe first, the unsafe ones last (behind the served fields too), each part in its order.
		/// With no safe entry the order stays as it is. One caller reads only the first entry and refuses every refinery when that one is unsafe.
		/// </summary>
		public static void SafeFirst(List<int> order, Func<int, bool> safe)
		{
			List<int> unsafeLast = null;
			var kept = 0;
			for (var i = 0; i < order.Count; i++)
			{
				var a = order[i];
				if (safe(a))
					order[kept++] = a;
				else
					(unsafeLast ??= new List<int>()).Add(a);
			}

			if (unsafeLast == null)
				return;

			order.RemoveRange(kept, order.Count - kept);
			order.AddRange(unsafeLast);
		}
	}
}
