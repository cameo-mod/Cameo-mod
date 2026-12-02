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
using System.Linq;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// Bounded follow-through for newly operational remote refineries. Inputs are
	// own actors and the bot's observed-threat provider; it never queries enemies.
	internal sealed class ExpansionRefineryDefence
	{
		internal readonly record struct Refinery(uint Id, CPos Cell, CPos Approach, bool Operational);
		sealed class Episode { public int Started = -1; public int Claims; }
		readonly Dictionary<uint, Episode> episodes = new();
		int cursor;
		const int MaxChecksPerPlan = 8;
		const int MaxClaimsPerRefinery = 2;

		internal (uint Id, CPos Cell)? Select(IReadOnlyList<Refinery> refineries, int now, int lifetime,
			int coverRadius, int minCover, IReadOnlyList<(CPos Cell, int Value)> defences, Func<CPos, int> observedThreat)
		{
			var ordered = refineries.OrderBy(r => r.Id).ThenBy(r => r.Approach.X).ThenBy(r => r.Approach.Y).ToArray();
			var live = ordered.Select(r => r.Id).ToHashSet();
			foreach (var id in episodes.Keys.Where(id => !live.Contains(id)).ToArray())
				episodes.Remove(id);
			foreach (var r in ordered)
			{
				if (!episodes.TryGetValue(r.Id, out var episode))
					episodes.Add(r.Id, episode = new Episode());
				if (r.Operational && episode.Started < 0)
					episode.Started = now;
			}

			if (ordered.Length == 0 || lifetime <= 0 || minCover <= 0)
				return null;

			var start = cursor % ordered.Length;
			var limit = Math.Min(MaxChecksPerPlan, ordered.Length);
			for (var i = 0; i < limit; i++)
			{
				var index = (start + i) % ordered.Length;
				var r = ordered[index];
				var e = episodes[r.Id];
				if (!r.Operational || e.Started < 0 || now < e.Started || now - e.Started >= lifetime || e.Claims >= MaxClaimsPerRefinery)
					continue;

				if (Math.Max(observedThreat(r.Cell), observedThreat(r.Approach)) <= 0)
					continue;

				var radiusSq = (long)coverRadius * coverRadius;
				var cover = defences.Where(d => (d.Cell - r.Approach).LengthSquared <= radiusSq).Sum(d => (long)d.Value);
				if (cover >= minCover)
					continue;

				cursor = (index + 1) % ordered.Length;
				return (r.Id, r.Approach);
			}

			cursor = (start + limit) % ordered.Length;
			return null;
		}

		internal void Claimed(uint id)
		{
			if (episodes.TryGetValue(id, out var e) && e.Claims < MaxClaimsPerRefinery)
				e.Claims++;
		}
	}
}
