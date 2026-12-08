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
		readonly Dictionary<uint, (Yard Yard, int ObservedTick)> pendingYards = new();
		readonly Dictionary<uint, (int Count, int LastTick)> placementFailures = new();
		readonly Dictionary<uint, int> unserviceableSince = new();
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

		/// <summary>Retain newly registered yards briefly so an MCV lease ending on a later visit can still match.</summary>
		public void NoteNewYards(IReadOnlyList<Yard> newYards, int tick)
		{
			foreach (var yard in newYards ?? Array.Empty<Yard>())
				pendingYards[yard.ActorId] = (yard, tick);
		}

		/// <summary>Match recent yards and ended leases in either observation order; ambiguity remains unbound.</summary>
		public List<Match> MatchPending(int tick, int minDeployRadius, int maxDeployRadius, int lifetimeTicks)
		{
			foreach (var id in pendingLeases.Where(kv => tick - kv.Value.EndedTick > Math.Max(0, lifetimeTicks)).Select(kv => kv.Key).ToArray())
				pendingLeases.Remove(id);
			foreach (var id in pendingYards.Where(kv => tick - kv.Value.ObservedTick > Math.Max(0, lifetimeTicks)).Select(kv => kv.Key).ToArray())
				pendingYards.Remove(id);

			var yards = pendingYards.Values.Select(v => v.Yard).OrderBy(y => y.ActorId).ToArray();
			var matches = MatchDeployments(yards, pendingLeases.Values.OrderBy(l => l.ActorId).ToArray(), minDeployRadius, maxDeployRadius);
			foreach (var match in matches)
			{
				pendingLeases.Remove(match.McvId);
				pendingYards.Remove(match.YardId);
			}

			return matches;
		}

		public void Bind(uint yardId, int resourceFieldId)
		{
			if (resourceFieldId >= 0 && !ReservedForOtherYard(resourceFieldId, yardId))
				fieldByYard[yardId] = resourceFieldId;
		}

		/// <summary>EXP-REF-TXN-01: an exact transform pairing takes its yard and MCV out of the distance matcher's lists.</summary>
		public void Consume(uint yardId, uint mcvId)
		{
			pendingYards.Remove(yardId);
			pendingLeases.Remove(mcvId);
		}

		/// <summary>EXP-REF-TXN-01: failed producer-bound placement offers since the last commit.</summary>
		public int FailureCount(uint yardId) => placementFailures.TryGetValue(yardId, out var failure) ? failure.Count : 0;

		public int? FieldFor(uint yardId) => fieldByYard.TryGetValue(yardId, out var field) ? field : null;

		/// <summary>A field handoff is reserved from every producer except the yard that owns it.</summary>
		public bool ReservedForOtherYard(int resourceFieldId, uint producerId) =>
			fieldByYard.Any(kv => kv.Key != producerId && kv.Value == resourceFieldId);

		/// <summary>
		/// The reservation as a producer meets it. It keeps the field from the queues of OTHER YARDS only. A producer that is no yard is a shared queue (the player
		/// actor under the Single and Hybrid queue types, the lobby default): it is the only queue there is, so a reservation against it would lock the field for
		/// good (found 12-08; on master since the handoff was written).
		/// </summary>
		public bool ReservedAgainst(int resourceFieldId, uint producerId, bool producerIsYard) =>
			producerIsYard && ReservedForOtherYard(resourceFieldId, producerId);

		public void PlacementFailed(uint yardId, int tick)
		{
			if (!fieldByYard.ContainsKey(yardId))
				return;

			var count = placementFailures.TryGetValue(yardId, out var previous) ? previous.Count + 1 : 1;
			placementFailures[yardId] = (count, tick);
			unserviceableSince.Remove(yardId);
		}

		public void PlacementCommitted(uint yardId)
		{
			placementFailures.Remove(yardId);
			unserviceableSince.Remove(yardId);
		}

		public bool PlacementRetriesExhausted(uint yardId, int tick, int maxFailures, int parkTicks) =>
			placementFailures.TryGetValue(yardId, out var failure)
			&& failure.Count >= Math.Max(1, maxFailures)
			&& tick - failure.LastTick >= Math.Max(0, parkTicks);

		/// <summary>Retires a field after it has stayed unclaimable for a full park window without a pending placement.</summary>
		public bool UnserviceableFor(uint yardId, int tick, int parkTicks)
		{
			if (!fieldByYard.ContainsKey(yardId))
				return false;

			if (!unserviceableSince.TryGetValue(yardId, out var since))
				unserviceableSince[yardId] = since = tick;

			return tick - since >= Math.Max(1, parkTicks);
		}

		public void ClaimAvailable(uint yardId) => unserviceableSince.Remove(yardId);

		public bool Retire(uint yardId)
		{
			unserviceableSince.Remove(yardId);
			placementFailures.Remove(yardId);
			return fieldByYard.Remove(yardId);
		}

		public void RemoveMissingYards(IReadOnlyCollection<uint> liveYardIds)
		{
			var live = liveYardIds == null ? new HashSet<uint>() : new HashSet<uint>(liveYardIds);
			observedYards.RemoveWhere(id => !live.Contains(id));
			foreach (var id in pendingYards.Keys.Where(id => !live.Contains(id)).ToArray())
				pendingYards.Remove(id);
			foreach (var id in fieldByYard.Keys.Where(id => !live.Contains(id)).ToArray())
				Retire(id);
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
				Retire(id);
		}
	}
}
