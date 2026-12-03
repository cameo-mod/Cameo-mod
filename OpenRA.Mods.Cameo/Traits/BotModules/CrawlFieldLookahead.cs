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
	internal sealed class CrawlRefineryWait
	{
		int field = -1;
		int since;

		internal bool Observe(int reachedField, int tick, int limit)
		{
			if (field != reachedField)
			{
				field = reachedField;
				since = tick;
			}

			return field >= 0 && tick - since >= Math.Max(1, limit);
		}
	}

	internal static class CrawlFieldLookahead
	{
		const int CandidateLimit = 8;
		const int Horizon = 3;

		internal static bool Eligible(int hops, bool inShortRange, bool reservedByMcv) =>
			!reservedByMcv && (hops <= 0 || inShortRange);

		internal static int ShortRange(int cap, int reach, int step, int mcvMinHops) =>
			(int)Math.Min(Math.Max(0, cap), Math.Max(0, reach) + (long)Math.Max(0, step) * Math.Max(0, (long)mcvMinHops - 1));

		// Keep every still-eligible waypoint in order. A zero-hop head stays at the
		// front until the caller's field census removes it as served or invalid.
		internal static ExpansionPlannerBotModule.FieldScore[] Replan(
			IReadOnlyList<ExpansionPlannerBotModule.FieldScore> candidates, IReadOnlyList<int> previous, int reach, int step)
		{
			var shortlist = new List<ExpansionPlannerBotModule.FieldScore>(CandidateLimit);
			foreach (var id in previous)
			{
				foreach (var field in candidates)
					if (field.Index == id)
					{
						shortlist.Add(field);
						break;
					}

				if (shortlist.Count == Horizon)
					return shortlist.ToArray();
			}

			var retained = shortlist.Count;
			foreach (var field in candidates)
			{
				if (!shortlist.Exists(f => f.Index == field.Index))
					shortlist.Add(field);
				if (shortlist.Count == CandidateLimit)
					break;
			}

			var count = shortlist.Count;
			if (count == 0)
				return Array.Empty<ExpansionPlannerBotModule.FieldScore>();

			var horizon = Math.Min(count, Horizon);
			var plan = new int[horizon];
			var best = new ExpansionPlannerBotModule.FieldScore[horizon];
			var legs = new int[count, count];
			for (var i = 0; i < count; i++)
				for (var j = 0; j < count; j++)
					legs[i, j] = ExpansionPlannerBotModule.Hops((shortlist[i].Center - shortlist[j].Center).Length, reach, step);

			var bestValue = double.NegativeInfinity;
			Search(0, 0, 0, 0);
			return best;

			void Search(int depth, int selected, long elapsed, double value)
			{
				if (depth == horizon)
				{
					if (value > bestValue)
					{
						for (var i = 0; i < horizon; i++)
							best[i] = shortlist[plan[i]];
						bestValue = value;
					}

					return;
				}

				var first = depth < retained ? depth : retained;
				var end = depth < retained ? depth + 1 : count;
				for (var i = first; i < end; i++)
				{
					var bit = 1 << i;
					if ((selected & bit) != 0)
						continue;

					var links = shortlist[i].Hops;
					for (var j = 0; j < depth; j++)
						links = Math.Min(links, legs[plan[j], i]);

					// Count a refinery as one step; don't make an in-reach refinery free.
					var finish = elapsed + links + 1;
					plan[depth] = i;
					Search(depth + 1, selected | bit, finish, value + shortlist[i].Score / finish);
				}
			}
		}
	}
}
