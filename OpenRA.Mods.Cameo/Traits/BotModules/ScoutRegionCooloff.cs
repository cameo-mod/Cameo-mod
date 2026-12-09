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
	/// <summary>
	/// OBSERVATION-GAP P0 (OBSERVATION_GAP_P0_FABLE_DELTA_02 K3, DELTA_03 0cb456df N2/N3; ablation row scout_region_cooloff). A scout target region R assigned at tick tA
	/// is SERVED when the fog memory holds a building record in R with LastSeenTick &gt; tA (a live re-sighting) or FirstSeenTick &gt; tA (a first sight). A region that is not
	/// served when the scout is retargeted goes onto a per-bot cool-off list for the learned scout.region_cooloff_ticks and is skipped by the target pick until its cool-off
	/// ends; when every stale region is cooling, the pick takes the one whose cool-off ends first (N3: never the claim/return loop). The list is keyed by region index and is
	/// cleared with the module's other region caches. The two outcome signals of the knob (N2) are judged here: DOWN = a cooled region later served by a building first seen
	/// inside its cool-off window, UP = a region re-assigned within <see cref="UpSignalWindowTicks"/> after its cool-off ended and again not served.
	/// World-free: only region indices, ticks and the record fields the caller passes in. Fog-honest by construction (the caller reads BotFogMemory only).
	/// </summary>
	public sealed class ScoutRegionCooloff
	{
		/// <summary>The learned knob's registry name (tools/ai/learnables.yaml); prior ScoutBotModuleInfo.RegionCooloffTicks (3000).</summary>
		public const string Knob = "scout.region_cooloff_ticks";
		public const int MinTicks = 750;
		public const int MaxTicks = 9000;

		/// <summary>N2 up signal: a re-assignment this soon after the cool-off ended that is again not served says the cool-off was too short.</summary>
		public const int UpSignalWindowTicks = 750;

		public readonly struct Window
		{
			public readonly int Start;
			public readonly int End;

			public Window(int start, int end)
			{
				Start = start;
				End = end;
			}
		}

		readonly Dictionary<int, Window> windows = new();

		public int Count => windows.Count;

		public static int ClampTicks(int ticks) => Math.Clamp(ticks, MinTicks, MaxTicks);

		/// <summary>K3: one building record serves the region it lies in when it was seen live after the assignment or first seen after it.</summary>
		public static bool Serves(bool building, int firstSeenTick, int lastSeenTick, int assignedTick) =>
			building && (lastSeenTick > assignedTick || firstSeenTick > assignedTick);

		/// <summary>N2 down: the serving building was first seen while the region was cooling (something new appeared while we looked away).</summary>
		public static bool DownSignal(Window window, int firstSeenTick) => firstSeenTick >= window.Start && firstSeenTick < window.End;

		/// <summary>N2 up: the region was re-assigned within <see cref="UpSignalWindowTicks"/> after its cool-off ended (the caller only asks when it was again not served).</summary>
		public static bool UpSignal(Window window, int assignedTick) => assignedTick >= window.End && assignedTick - window.End <= UpSignalWindowTicks;

		public bool TryGet(int region, out Window window) => windows.TryGetValue(region, out window);

		public bool IsCooling(int region, int tick) => windows.TryGetValue(region, out var w) && tick < w.End;

		/// <summary>The region was not served by its retarget: it cools for <paramref name="ticks"/> from now (a running cool-off is replaced).</summary>
		public void Start(int region, int tick, int ticks) => windows[region] = new Window(tick, tick + Math.Max(0, ticks));

		/// <summary>The region was served: its cool-off record (running or ended) is dropped.</summary>
		public bool Forget(int region) => windows.Remove(region);

		/// <summary>N3: the list is keyed by region index, so a region-space change (backing switch, zone re-cut) drops it with the other caches.</summary>
		public void Clear() => windows.Clear();

		/// <summary>The pick's exclusion set: the regions other scouts hold plus every region still cooling. Fills <paramref name="into"/> in place.</summary>
		public void FillExcluded(HashSet<int> into, IReadOnlySet<int> taken, int tick)
		{
			into.Clear();
			foreach (var region in taken)
				into.Add(region);

			foreach (var pair in windows)
				if (tick < pair.Value.End)
					into.Add(pair.Key);
		}

		/// <summary>N3: among the regions still cooling that no other scout holds and that are stale, the one whose cool-off ends first (ties: lower index); -1 = none.</summary>
		public int SoonestCooling(int tick, IReadOnlySet<int> taken, Func<int, bool> stale)
		{
			var best = -1;
			var bestEnd = int.MaxValue;
			foreach (var pair in windows)
			{
				var region = pair.Key;
				var end = pair.Value.End;
				if (end <= tick || taken.Contains(region) || !stale(region))
					continue;

				if (end < bestEnd || (end == bestEnd && region < best))
				{
					best = region;
					bestEnd = end;
				}
			}

			return best;
		}

		/// <summary>
		/// The target pick with the cool-off: <paramref name="pick"/> (the module's own pick, unchanged) runs with the cooling regions excluded; when that finds nothing,
		/// the cooling region whose cool-off ends first is taken (N3), so a claimed scout always keeps an order while any stale region is left. With an empty list the
		/// pick runs on <paramref name="taken"/> itself, exactly as without the row.
		/// </summary>
		public static int Pick(Func<HashSet<int>, int> pick, HashSet<int> taken, ScoutRegionCooloff cooloff, int tick, Func<int, bool> stale, HashSet<int> scratch)
		{
			if (cooloff == null || cooloff.Count == 0)
				return pick(taken);

			cooloff.FillExcluded(scratch, taken, tick);
			var region = pick(scratch);
			return region >= 0 ? region : cooloff.SoonestCooling(tick, taken, stale);
		}
	}
}
