#region Copyright & License Information
/*
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	public enum BotRegionObservationStatus
	{
		Unavailable,
		ObservedClear,
		RememberedThreat,
		UnexploredOrStale
	}

	public enum BotRegionObservationSource
	{
		None,
		Own,
		Team
	}

	/// <summary>
	/// A status from the observation owner, not a threat score or a safety verdict.
	/// LastObservedTick is null when no positive observation is available; generation is owner-specific.
	/// </summary>
	public readonly record struct BotRegionObservation(
		BotRegionObservationStatus Status, BotRegionObservationSource Source, int? LastObservedTick, int Generation)
	{
		public static BotRegionObservation Unavailable => new(BotRegionObservationStatus.Unavailable, BotRegionObservationSource.None, null, 0);

		/// <summary>Partial team service is never an own-only view. A solo fallback is available only when no relevant enemy is board-served.</summary>
		public static BotRegionObservationSource ChooseSource(bool teamArmed, bool everyEnemyCovered, bool ownAvailable, bool anyEnemyBoardServed) =>
			teamArmed && everyEnemyCovered ? BotRegionObservationSource.Team
				: ownAvailable && !anyEnemyBoardServed ? BotRegionObservationSource.Own : BotRegionObservationSource.None;

		/// <summary>
		/// Converts owner-supplied evidence to a status. CompleteClearFootprint must represent positive
		/// observation of the full required footprint, not zero threat. Remembered threats do not expire here.
		/// </summary>
		public static BotRegionObservation FromEvidence(BotRegionObservationSource source, int generation,
			bool available, bool rememberedThreat, int? lastThreatTick, bool completeClearFootprint,
			int? lastClearTick, int now, int freshnessTicks)
		{
			if (!available || source == BotRegionObservationSource.None)
				return Unavailable;

			if (rememberedThreat)
				return new(BotRegionObservationStatus.RememberedThreat, source, lastThreatTick, generation);

			if (completeClearFootprint && lastClearTick is int tick && tick >= 0 && tick <= now
				&& freshnessTicks >= 0 && (long)now - tick <= freshnessTicks)
				return new(BotRegionObservationStatus.ObservedClear, source, tick, generation);

			return new(BotRegionObservationStatus.UnexploredOrStale, source, lastClearTick, generation);
		}
	}

	/// <summary>Owner-supplied revisions for every fact whose change invalidates evidence; these are not hashes.</summary>
	public readonly record struct BotRegionObservationViewKey(BotRegionObservationSource Source, int Generation,
		long FootprintRevision, long OwnershipRevision, long EnemySetRevision, long GridRevision);

	/// <summary>Owner-fed sector view. It never collects vision or elects a team writer.</summary>
	public sealed class BotRegionObservationView
	{
		readonly record struct Evidence(bool Available, bool RememberedThreat, int? LastThreatTick,
			bool CompleteClearFootprint, int? LastClearTick);

		readonly Dictionary<int, Evidence> sectors = new();
		readonly int capacity;
		BotRegionObservationViewKey key;
		bool hasKey;

		public BotRegionObservationView(int capacity) { this.capacity = Math.Max(0, capacity); }

		public void SetKey(BotRegionObservationViewKey newKey)
		{
			if (hasKey && key == newKey)
				return;

			sectors.Clear();
			key = newKey;
			hasKey = true;
		}

		public bool TryRecord(int sectorId, bool available, bool rememberedThreat, int? lastThreatTick,
			bool completeClearFootprint, int? lastClearTick)
		{
			if (!sectors.ContainsKey(sectorId) && sectors.Count >= capacity)
				return false;

			sectors[sectorId] = new(available, rememberedThreat, lastThreatTick, completeClearFootprint, lastClearTick);
			return true;
		}

		public bool TryGet(int sectorId, int now, int freshnessTicks, out BotRegionObservation observation)
		{
			if (sectors.TryGetValue(sectorId, out var evidence))
			{
				observation = BotRegionObservation.FromEvidence(key.Source, key.Generation, hasKey && evidence.Available, evidence.RememberedThreat,
					evidence.LastThreatTick, evidence.CompleteClearFootprint, evidence.LastClearTick, now, freshnessTicks);
				return observation.Status != BotRegionObservationStatus.Unavailable;
			}

			observation = BotRegionObservation.Unavailable;
			return false;
		}

		/// <summary>Out-of-grid cells and unsupported indices never fall through to a sector.</summary>
		public bool TryGetCell(CPos cell, Func<CPos, bool> contains, Func<CPos, int> indexOf,
			int now, int freshnessTicks, out BotRegionObservation observation)
		{
			observation = BotRegionObservation.Unavailable;
			if (contains == null || indexOf == null || !contains(cell))
				return false;

			var index = indexOf(cell);
			return index >= 0 && TryGet(index, now, freshnessTicks, out observation);
		}
	}
}
