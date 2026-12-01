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
using System.Linq;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// Tracks the post-deploy handoff from an observed expansion MCV lease to the new own yard.
	/// Unmatched or ambiguous observations stay unbound; they never guess a resource field.
	/// </summary>
	internal sealed class ExpansionYardRefineryHandoff
	{
		public readonly record struct Yard(uint ActorId, CPos Location);
		public readonly record struct Lease(uint ActorId, CPos FieldCenter, int EndedTick);
		public readonly record struct Match(uint YardId, uint McvId, CPos FieldCenter);

		readonly HashSet<uint> observedYards = new();
		readonly Dictionary<uint, int> fieldByYard = new();
		readonly Dictionary<uint, Lease> pendingLeases = new();
		bool censusStarted;

		/// <summary>The first census seeds starting yards; only later actor ids are returned as new yards.</summary>
		public List<Yard> ObserveYards(IReadOnlyList<Yard> liveYards)
		{
			var added = new List<Yard>();
			if (liveYards == null)
				return added;

			if (!censusStarted)
			{
				censusStarted = true;
				foreach (var yard in liveYards)
					observedYards.Add(yard.ActorId);

				return added;
			}

			foreach (var yard in liveYards)
				if (observedYards.Add(yard.ActorId))
					added.Add(yard);

			return added;
		}

		/// <summary>
		/// Pairs only a one-to-one yard/ended-lease relation inside the engine deploy radius.
		/// Ambiguous crossings are left unbound rather than assigning a neighbouring MCV's field.
		/// </summary>
		public static List<Match> MatchDeployments(IReadOnlyList<Yard> newYards, IReadOnlyList<Lease> endedLeases,
			int minDeployRadius, int maxDeployRadius)
		{
			var matches = new List<Match>();
			if (newYards == null || endedLeases == null || minDeployRadius < 0 || maxDeployRadius < minDeployRadius)
				return matches;

			var minRadiusSquared = (long)minDeployRadius * minDeployRadius;
			var radiusSquared = (long)maxDeployRadius * maxDeployRadius;
			var yardCandidates = new int[newYards.Count];	// lease index, or -1 if ambiguous/unmatched
			var leaseCandidateCounts = new int[endedLeases.Count];
			Array.Fill(yardCandidates, -1);
			for (var y = 0; y < newYards.Count; y++)
			{
				var count = 0;
				for (var l = 0; l < endedLeases.Count; l++)
				{
					var distanceSquared = (newYards[y].Location - endedLeases[l].FieldCenter).LengthSquared;
					if (distanceSquared < minRadiusSquared || distanceSquared > radiusSquared)
						continue;

					count++;
					yardCandidates[y] = l;
					leaseCandidateCounts[l]++;
				}

				if (count != 1)
					yardCandidates[y] = -1;
			}

			for (var y = 0; y < newYards.Count; y++)
			{
				var leaseIndex = yardCandidates[y];
				if (leaseIndex < 0 || leaseCandidateCounts[leaseIndex] != 1)
					continue;

				matches.Add(new Match(newYards[y].ActorId, endedLeases[leaseIndex].ActorId, endedLeases[leaseIndex].FieldCenter));
			}

			matches.Sort((a, b) => a.YardId.CompareTo(b.YardId));
			return matches;
		}

		/// <summary>Retains an ended lease briefly so a yard registered on a later planner visit can still be paired.</summary>
		public void NoteEndedLease(Lease lease) => pendingLeases[lease.ActorId] = lease;

		/// <summary>Match new yard ids against recent ended leases; ambiguity remains unbound.</summary>
		public List<Match> MatchPending(IReadOnlyList<Yard> newYards, int tick, int minDeployRadius, int maxDeployRadius, int lifetimeTicks)
		{
			foreach (var id in pendingLeases.Where(kv => tick - kv.Value.EndedTick > Math.Max(0, lifetimeTicks)).Select(kv => kv.Key).ToArray())
				pendingLeases.Remove(id);

			var matches = MatchDeployments(newYards, pendingLeases.Values.OrderBy(l => l.ActorId).ToArray(), minDeployRadius, maxDeployRadius);
			foreach (var match in matches)
				pendingLeases.Remove(match.McvId);

			return matches;
		}

		public void Bind(uint yardId, int resourceFieldId)
		{
			if (resourceFieldId >= 0)
				fieldByYard[yardId] = resourceFieldId;
		}

		public int? FieldFor(uint yardId) => fieldByYard.TryGetValue(yardId, out var field) ? field : null;

		/// <summary>A field handoff is reserved from every producer except the yard that owns it.</summary>
		public bool ReservedForOtherYard(int resourceFieldId, uint producerId) =>
			fieldByYard.Any(kv => kv.Key != producerId && kv.Value == resourceFieldId);

		public void RemoveMissingYards(IReadOnlyCollection<uint> liveYardIds)
		{
			var live = liveYardIds == null ? new HashSet<uint>() : new HashSet<uint>(liveYardIds);
			observedYards.RemoveWhere(id => !live.Contains(id));
			foreach (var id in fieldByYard.Keys.Where(id => !live.Contains(id)).ToArray())
				fieldByYard.Remove(id);
		}

		/// <summary>
		/// A pending/failed placement does not release the handoff. Only a field reported served by the
		/// planner retires it, so a failed placement can retry the same expansion field.
		/// </summary>
		public void RemoveServedFields(Func<int, bool> isServed)
		{
			if (isServed == null)
				return;

			foreach (var id in fieldByYard.Where(kv => isServed(kv.Value)).Select(kv => kv.Key).ToArray())
				fieldByYard.Remove(id);
		}
	}
}
