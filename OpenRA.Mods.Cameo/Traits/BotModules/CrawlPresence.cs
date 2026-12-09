#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>One enemy economy sighting the bot has OBSERVED (an enemy refinery from a valid frozen snapshot, or a harvester seen working), with the strength it stands for in threat units (credits).</summary>
	public readonly struct CrawlPresenceSighting
	{
		public CrawlPresenceSighting(CPos cell, int value)
		{
			Cell = cell;
			Value = value;
		}

		public CPos Cell { get; }

		public int Value { get; }
	}

	/// <summary>
	/// CRAWL-LEARN-01 F6b OBSERVED PRESENCE (Orchestrator FIX_PLAN_20261209B_01, F6; ablation row crawl_presence). The 12-09 playtest crawled toward the middle gold for the whole game while the USER built a refinery
	/// there (t=5994): the goal was kept until t=7750 and the bot never contested it. A field is worth less to the crawl (and to the rolling route) the more enemy economy the bot has SEEN on it: an observed enemy
	/// refinery or a harvester working there counts as threat at the field's centre, merged with the remembered region threat by the strongest reading (the providers publish overlapping estimates of the same
	/// strength, so it is never summed; 0 stays "unknown, never penalised"). Fog-honest: only what the bot's own observation table holds (visible-only harvester sightings, refineries from a valid frozen snapshot);
	/// a field the bot has not seen is never marked either way. Pure and world-free, for the tests.
	/// </summary>
	public static class CrawlPresence
	{
		/// <summary>The learned knob's registry name (tools/ai/learnables.yaml): the share, in per cent, of an observed sighting's value that counts as threat at the field.</summary>
		public const string WeightKnob = "crawl.presence_weight_pct";

		public const int MinWeightPct = 10;
		public const int MaxWeightPct = 400;

		public static int ClampWeightPct(int pct) => Math.Clamp(pct, MinWeightPct, MaxWeightPct);

		/// <summary>The threat the observed sightings put on the field: the sum of the values of the sightings within <paramref name="radiusCells"/> of its centre (Euclid), scaled by the weight. Never negative.</summary>
		public static int ThreatAt(CPos center, int radiusCells, IReadOnlyList<CrawlPresenceSighting> sightings, int weightPct)
		{
			if (sightings == null || sightings.Count == 0)
				return 0;

			var radius = Math.Max(0, radiusCells);
			var radiusSq = (long)radius * radius;
			long sum = 0;
			for (var i = 0; i < sightings.Count; i++)
			{
				var s = sightings[i];
				if (s.Value > 0 && (long)(s.Cell - center).LengthSquared <= radiusSq)
					sum += s.Value;
			}

			var scaled = sum * ClampWeightPct(weightPct) / 100;
			return (int)Math.Min(int.MaxValue, scaled);
		}

		/// <summary>The strongest of the remembered region threat and the observed presence (never the sum: both read the same underlying strength).</summary>
		public static int Merged(int providerThreat, int presenceThreat) => Math.Max(Math.Max(0, providerThreat), Math.Max(0, presenceThreat));

		/// <summary>Whether a harvester sighting is recent enough to count (a harvester seen long ago has moved on). A non-positive freshness window counts every sighting.</summary>
		public static bool Fresh(int lastSeenTick, int nowTick, int freshTicks) => freshTicks <= 0 || nowTick - lastSeenTick <= freshTicks;
	}
}
