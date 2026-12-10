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
using OpenRA.Mods.CA;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// OBSERVATION-GAP P0 (OBSERVATION_GAP_P0_FABLE_DELTA_02 K3, DELTA_03 0cb456df N2/N3; ablation row scout_region_cooloff). A scout target region R assigned at tick tA
	/// is SERVED when the fog memory holds a building record in R with LastSeenTick &gt; tA (a live re-sighting) or FirstSeenTick &gt; tA (a first sight) within the scout's
	/// own vision reach, judged at the retarget (R_OBS_GAP_01 C2). A region that is not served goes onto a per-bot cool-off list for the learned scout.region_cooloff_ticks
	/// (a served one for RetargetTicks) and is skipped by the target pick until its cool-off ends; when every stale region is cooling, the pick takes the soonest-ending one
	/// that the normal pick's filters accept (N3, C3). Not a guarantee against every return to the pool: when the scout's own target is the only stale region left, the
	/// pick is -1 and the scout is returned once, as on master (R_OBS_GAP_01 N4). The list is keyed by region index and is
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

			// R_OBS_GAP_01 47cb4f3a C2: true for the learned cool-off of an unserved region (the window the N2 signals judge); false for the short
			// cool-off of a served region (RetargetTicks), which only stops the scout from bouncing straight back.
			public readonly bool Learned;

			public Window(int start, int end, bool learned = true)
			{
				Start = start;
				End = end;
				Learned = learned;
			}
		}

		/// <summary>The N2 outcome of one end of a look (DEV row only).</summary>
		public enum Signal { None, Down, Up }

		readonly Dictionary<int, Window> windows = new();

		public int Count => windows.Count;

		public static int ClampTicks(int ticks) => Math.Clamp(ticks, MinTicks, MaxTicks);

		/// <summary>
		/// The scan's retarget gate (the master rule, moved here unchanged so it can be driven by tests): an idle scout is retargeted at once, a moving one only
		/// once RetargetTicks have passed since its assignment. R_OBS_GAP_01 47cb4f3a C2: "served" is not an input, so it can never shorten the wait.
		/// </summary>
		public static bool RetargetDue(bool idle, int assignedTick, int retargetTicks, int tick)
		{
			if (idle)
				return true;

			var cooldown = new BotCooldown();
			cooldown.Start(assignedTick, retargetTicks);
			return cooldown.Ready(tick);
		}

		/// <summary>K3: one building record serves the region it lies in when it was seen live after the assignment or first seen after it.</summary>
		public static bool Serves(bool building, int firstSeenTick, int lastSeenTick, int assignedTick) =>
			building && (lastSeenTick > assignedTick || firstSeenTick > assignedTick);

		/// <summary>
		/// R_OBS_GAP_01 47cb4f3a C2: the scout itself is near the building: the building cell lies within the scout's vision radius (+1 cell for the footprint) of the
		/// scout. A building that another own or allied unit keeps in view is not "served" by a scout that is still far away.
		/// </summary>
		public static bool ScoutSaw(CPos scoutCell, CPos buildingCell, int visionCells)
		{
			var r = System.Math.Max(1, visionCells) + 1;
			return (buildingCell - scoutCell).LengthSquared <= r * r;
		}

		/// <summary>
		/// The served test over one remembered table (call once per enemy table; stops early when nothing more can change). A record serves region
		/// <paramref name="region"/> when it is a building in that region (<paramref name="indexOf"/>), seen live or first seen after the assignment (K3) and near the
		/// scout (C2). <paramref name="downFirstSeen"/> takes the first-seen tick of a serving building first seen inside the region's LEARNED cool-off window (N2 down).
		/// Returns true when the scan may stop (served, and no down candidate is still to be looked for).
		/// </summary>
		internal static bool ScanServed(IEnumerable<ObservedActor> records, Func<CPos, int> indexOf, int region, int assignedTick, CPos scoutCell, int visionCells,
			bool hasWindow, Window window, ref bool served, ref int downFirstSeen)
		{
			var lookForDown = hasWindow && window.Learned;
			foreach (var seen in records)
			{
				if (!Serves(seen.Building, seen.FirstSeenTick, seen.LastSeenTick, assignedTick) || !ScoutSaw(scoutCell, seen.Location, visionCells))
					continue;

				if (indexOf(seen.Location) != region)
					continue;

				served = true;
				if (!lookForDown)
					return true;

				if (DownSignal(window, seen.FirstSeenTick))
				{
					downFirstSeen = seen.FirstSeenTick;
					return true;
				}
			}

			return false;
		}

		/// <summary>
		/// The scout leaves its target region at its retarget (never earlier: served does not shorten RetargetTicks, C2). Served: any earlier window of the region is
		/// replaced by a short served cool-off of <paramref name="servedTicks"/> (not learned), so the scout cannot bounce straight back; a serving building first seen
		/// inside a LEARNED window is the N2 down signal. Not served: the N2 up signal when the region was re-assigned within 750 ticks after its learned window ended;
		/// then a learned cool-off of <paramref name="learnedTicks"/> starts now. <paramref name="previous"/> is the window that was replaced (default when none).
		/// </summary>
		public Signal EndLook(int region, int assignedTick, bool served, int downFirstSeen, int tick, int learnedTicks, int servedTicks, out Window previous)
		{
			var had = windows.TryGetValue(region, out previous);
			var learnedBefore = had && previous.Learned;
			if (served)
			{
				windows[region] = new Window(tick, tick + Math.Max(0, servedTicks), false);
				return learnedBefore && downFirstSeen >= 0 ? Signal.Down : Signal.None;
			}

			var signal = learnedBefore && UpSignal(previous, assignedTick) ? Signal.Up : Signal.None;
			windows[region] = new Window(tick, tick + Math.Max(0, learnedTicks), true);
			return signal;
		}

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

		/// <summary>The pick's exclusion set: the regions other scouts hold plus every region still cooling, except <paramref name="except"/> (-1 = none).
		/// Fills <paramref name="into"/> in place.</summary>
		public void FillExcluded(HashSet<int> into, IReadOnlySet<int> taken, int tick, int except = -1)
		{
			into.Clear();
			foreach (var region in taken)
				into.Add(region);

			foreach (var pair in windows)
				if (tick < pair.Value.End && pair.Key != except)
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
		/// The target pick with the cool-off: <paramref name="pick"/> (the module's own pick, unchanged, given an exclusion set) runs with the cooling regions excluded.
		/// When that finds nothing, the cooling regions are tried soonest-ending first (N3), and each one only through the SAME pick with every other cooling region
		/// excluded (R_OBS_GAP_01 47cb4f3a C3): the candidate is taken only when the normal pick would take it (stale, not taken, and in frontier mode not unroutable,
		/// not sector-blocked by another scout's cover). At most <paramref name="maxChecks"/> candidates are tried (the frontier prefilter bound), so the cost stays bounded.
		/// With an empty list the pick runs on <paramref name="taken"/> itself, exactly as without the row.
		/// N4: when the only stale region left is the scout's own target (in <paramref name="taken"/>), the result is -1 and the scout goes back to the pool, as on master;
		/// the next scan may claim it again for that region once its own target was dropped.
		/// </summary>
		public static int Pick(Func<HashSet<int>, int> pick, HashSet<int> taken, ScoutRegionCooloff cooloff, int tick, Func<int, bool> stale, HashSet<int> scratch,
			int maxChecks = int.MaxValue)
		{
			if (cooloff == null || cooloff.Count == 0)
				return pick(taken);

			cooloff.FillExcluded(scratch, taken, tick);
			var region = pick(scratch);
			if (region >= 0)
				return region;

			var candidates = cooloff.CoolingCandidates(tick, taken, stale);
			var checks = Math.Min(candidates.Count, Math.Max(1, maxChecks));
			for (var i = 0; i < checks; i++)
			{
				var candidate = candidates[i];
				cooloff.FillExcluded(scratch, taken, tick, candidate);
				if (pick(scratch) == candidate)
					return candidate;
			}

			return -1;
		}

		readonly List<int> candidateBuffer = new();

		/// <summary>The stale cooling regions no other scout holds, soonest-ending first (ties: lower index). Reused buffer, valid until the next call.</summary>
		public IReadOnlyList<int> CoolingCandidates(int tick, IReadOnlySet<int> taken, Func<int, bool> stale)
		{
			candidateBuffer.Clear();
			foreach (var pair in windows)
				if (pair.Value.End > tick && !taken.Contains(pair.Key) && stale(pair.Key))
					candidateBuffer.Add(pair.Key);

			candidateBuffer.Sort(CompareByEnd);
			return candidateBuffer;
		}

		int CompareByEnd(int a, int b)
		{
			var c = windows[a].End.CompareTo(windows[b].End);
			return c != 0 ? c : a.CompareTo(b);
		}
	}
}
