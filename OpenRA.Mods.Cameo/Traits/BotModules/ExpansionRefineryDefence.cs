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
		sealed class Episode { public int Started = -1; public int Placements; public int Failures; }
		readonly Dictionary<uint, Episode> episodes = new();
		int cursor;
		const int MaxChecksPerPlan = 8;
		const int MaxPlacementsPerRefinery = 2;
		const int MaxFailuresPerRefinery = 3;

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
				if (!r.Operational || e.Started < 0 || now < e.Started || now - e.Started >= lifetime
					|| e.Placements >= MaxPlacementsPerRefinery || e.Failures >= MaxFailuresPerRefinery)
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

		internal void Resolved(uint id, bool placed)
		{
			if (!episodes.TryGetValue(id, out var e))
				return;
			if (placed)
				e.Placements = Math.Min(MaxPlacementsPerRefinery, e.Placements + 1);
			else
				e.Failures = Math.Min(MaxFailuresPerRefinery, e.Failures + 1);
		}
	}

	// Binds only a uniquely new queue instance; ambiguity is never credited as placement.
	internal sealed class ExpansionDefenceClaim
	{
		internal uint RefineryId { get; private set; }
		internal uint ProducerId { get; private set; }
		internal string Item { get; private set; }
		internal int Started { get; private set; }
		internal bool Active => Item != null;
		object bound;
		bool ambiguous;

		internal bool Begin(uint refinery, uint producer, string item, int tick, int sameNameBefore)
		{
			if (Active || sameNameBefore != 0)
				return false;
			RefineryId = refinery;
			ProducerId = producer;
			Item = item;
			Started = tick;
			bound = null;
			ambiguous = false;
			return true;
		}

		internal void Queued(uint producer, string item, object instance, IReadOnlyList<object> matches)
		{
			if (!Active || producer != ProducerId || item != Item || instance == null)
				return;
			if (bound != null && !ReferenceEquals(bound, instance))
				ambiguous = true;
			else if (matches.Count == 1 && ReferenceEquals(matches[0], instance))
				bound = instance;
			else
				ambiguous = true;
		}

		internal bool? Terminal(uint producer, string item, object instance, bool placed, bool competing)
		{
			if (!Active || producer != ProducerId || item != Item || bound == null || !ReferenceEquals(bound, instance))
				return null;
			var success = placed && !ambiguous && !competing;
			Item = null;
			bound = null;
			return success;
		}

		internal bool Expire(int now, int limit, bool sameNameStillQueued)
		{
			// An unknown or bound item may still be ours; never admit a second while it is queued.
			if (!Active || sameNameStillQueued || limit <= 0 || now < Started || now - Started < limit)
				return false;
			Item = null;
			bound = null;
			return true;
		}
	}
}
