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
	/// A fog-honest hostile-strength reading around a cell, from whatever memory
	/// the provider owns (region memory, scout danger marks). 0 means unknown —
	/// never penalised. Consumed by <c>SquadManagerBotModuleCA</c>'s pre-commit
	/// risk gate (AI_FRANSBOT_RESEARCH.md 6c); providers live in OpenRA.Mods.Cameo
	/// and must not be referenced by name from this assembly.
	/// </summary>
	public interface IBotRegionThreatProvider
	{
		int RememberedAntiAir(CPos cell) => -1;

		int RememberedEnemyThreatAt(CPos cell);

		/// <summary>Map-valued contribution for a visible target; zero when unavailable or not seen.</summary>
		int VisibleTargetMapValue(Actor target) => 0;

		/// <summary>
		/// Optional positive-evidence observation. False means unavailable, never observed clear.
		/// Implementers must not treat a zero scalar threat or a last enemy sighting as a clear stamp.
		/// </summary>
		bool TryGetRegionObservation(CPos cell, out BotRegionObservation observation)
		{
			observation = BotRegionObservation.Unavailable;
			return false;
		}

		/// <summary>
		/// E4 addendum 03: the army-only form of the same read (the region's remembered army value, defences left out), for the fight quote's mobile
		/// term; the defences are counted on their own. The default 0 is "unknown, never penalised": a provider that cannot split its threat into army and
		/// defence answers 0 and stays out of the army-only read. <see cref="RememberedEnemyThreatAt"/> is unchanged.
		/// </summary>
		int RememberedArmyThreatAt(CPos cell) => 0;

		/// <summary>
		/// The same reading, counting only memory whose newest sighting is at most <paramref name="maxAgeTicks"/> old. A provider that keeps no sighting age answers with the plain
		/// reading, so a consumer of this member must never let it hold a decision for good on its own.
		/// </summary>
		int RememberedEnemyThreatAt(CPos cell, int maxAgeTicks) => RememberedEnemyThreatAt(cell);
	}

	/// <summary>
	/// The declared merge for the multi-provider <see cref="IBotRegionThreatProvider"/>
	/// seam (AR-5; ai_arch_audit R7): the maximum reading across ENABLED providers —
	/// the strongest remembered evidence wins. The providers publish overlapping
	/// estimates of the same underlying strength, so summing double-counts a region
	/// both memories observed. 0 stays "unknown — never penalised"; a disabled,
	/// null or absent provider contributes 0. Consumers must call this — never
	/// ad-hoc Sum/Max over the array.
	/// </summary>
	public static class BotRegionThreatMerge
	{
		/// <summary>
		/// Diagnostic selection only: first enabled provider which explicitly reports a status.
		/// This does not merge conflicting sources or prove a sector safe; gameplay consumers need
		/// a separately reviewed authoritative merge policy.
		/// </summary>
		public static bool TryFirstReportedObservation(this IEnumerable<IBotRegionThreatProvider> providers,
			CPos cell, out BotRegionObservation observation)
		{
			if (providers != null)
				foreach (var provider in providers)
					if (provider != null && provider.IsTraitEnabled() && provider.TryGetRegionObservation(cell, out observation))
						return true;

			observation = BotRegionObservation.Unavailable;
			return false;
		}

		/// <summary>Array form of the same enabled-provider maximum without an interface enumerator.</summary>
		public static int MergedThreatAt(this IBotRegionThreatProvider[] providers, CPos cell)
		{
			var threat = 0;
			if (providers == null)
				return threat;

			for (var i = 0; i < providers.Length; i++)
				if (providers[i] != null && providers[i].IsTraitEnabled())
					threat = Math.Max(threat, providers[i].RememberedEnemyThreatAt(cell));
			return threat;
		}

		public static int MergedThreatAt(this IEnumerable<IBotRegionThreatProvider> providers, CPos cell)
		{
			var threat = 0;
			if (providers == null)
				return threat;

			foreach (var provider in providers)
				if (provider != null && provider.IsTraitEnabled())
					threat = Math.Max(threat, provider.RememberedEnemyThreatAt(cell));

			return threat;
		}

		/// <summary>HARV-SAFE-01: the same merge (largest across ENABLED providers) of the aged reading <see cref="IBotRegionThreatProvider.RememberedEnemyThreatAt(CPos, int)"/>:
		/// only memory whose newest sighting is at most <paramref name="maxAgeTicks"/> old. A provider without sighting ages answers its plain reading, so a
		/// consumer must still give its decision a decay or an exit.</summary>
		public static int MergedThreatAt(this IEnumerable<IBotRegionThreatProvider> providers, CPos cell, int maxAgeTicks)
		{
			var threat = 0;
			if (providers == null)
				return threat;

			foreach (var provider in providers)
				if (provider != null && provider.IsTraitEnabled())
					threat = Math.Max(threat, provider.RememberedEnemyThreatAt(cell, maxAgeTicks));

			return threat;
		}

		/// <summary>E4 addendum 03: the army-only merge (largest across ENABLED providers, as <see cref="MergedThreatAt"/>). The existing merge is unchanged.</summary>
		public static int MergedArmyThreatAt(this IEnumerable<IBotRegionThreatProvider> providers, CPos cell)
		{
			var threat = 0;
			if (providers == null)
				return threat;

			foreach (var provider in providers)
				if (provider != null && provider.IsTraitEnabled())
					threat = Math.Max(threat, provider.RememberedArmyThreatAt(cell));

			return threat;
		}

		/// <summary>The same merge over the recency-bounded reading: memory older than <paramref name="maxAgeTicks"/> counts as unknown (0).</summary>
		public static int MergedRecentThreatAt(this IBotRegionThreatProvider[] providers, CPos cell, int maxAgeTicks)
		{
			var threat = 0;
			if (providers == null)
				return threat;

			for (var i = 0; i < providers.Length; i++)
			{
				var provider = providers[i];
				if (provider != null && provider.IsTraitEnabled())
					threat = Math.Max(threat, provider.RememberedEnemyThreatAt(cell, maxAgeTicks));
			}

			return threat;
		}
	}
}
