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
	internal static class CrawlFieldLookahead
	{
		const int CandidateLimit = 8;
		const int Horizon = 3;

		internal static bool Eligible(int hops, bool inShortRange, bool reservedByMcv) =>
			!reservedByMcv && (hops <= 0 || inShortRange);

		internal static int ShortRange(int cap, int reach, int step, int mcvMinHops) =>
			(int)Math.Min(Math.Max(0, cap), Math.Max(0, reach) + (long)Math.Max(0, step) * Math.Max(0, (long)mcvMinHops - 1));

		// Estimate a branching crawl from the existing frontier and already served sites.
		// The production queue still validates each actual building footprint before placement.
		internal static ExpansionPlannerBotModule.FieldScore? First(
			IReadOnlyList<ExpansionPlannerBotModule.FieldScore> candidates, int reach, int step)
		{
			var count = Math.Min(candidates.Count, CandidateLimit);
			if (count == 0)
				return null;

			var horizon = Math.Min(count, Horizon);
			var plan = new int[horizon];
			var legs = new int[count, count];
			for (var i = 0; i < count; i++)
				for (var j = 0; j < count; j++)
					legs[i, j] = ExpansionPlannerBotModule.Hops((candidates[i].Center - candidates[j].Center).Length, reach, step);

			var bestFirst = 0;
			var bestValue = double.NegativeInfinity;
			Search(0, 0, 0, 0);
			return candidates[bestFirst];

			void Search(int depth, int selected, long elapsed, double value)
			{
				if (depth == horizon)
				{
					if (value > bestValue)
					{
						bestFirst = plan[0];
						bestValue = value;
					}

					return;
				}

				for (var i = 0; i < count; i++)
				{
					var bit = 1 << i;
					if ((selected & bit) != 0)
						continue;

					var links = candidates[i].Hops;
					for (var j = 0; j < depth; j++)
						links = Math.Min(links, legs[plan[j], i]);

					// Count a refinery as one step; don't make an in-reach refinery free.
					var finish = elapsed + links + 1;
					plan[depth] = i;
					Search(depth + 1, selected | bit, finish, value + candidates[i].Score / finish);
				}
			}
		}
	}
}
