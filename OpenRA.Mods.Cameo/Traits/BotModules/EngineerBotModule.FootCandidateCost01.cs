#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class EngineerBotModuleInfo
	{
		[Desc("ENGINEER-FOOT-CAPTURE-COST-01 (row engineer_foot_capture_cost_01): the general capture pass judges every capture-capable actor of the",
			"world once and reads that list again for up to FootCandidateTicks. A new target, or a change of owner, is seen that much later at most.",
			"Everything after the list is live at every visit: capture eligibility, full, dormant, claims, escort, guard, route and danger tests.",
			"False = the world is judged at every visit, as before.")]
		public readonly bool FootCandidateCost = false;

		[Desc("ENGINEER-FOOT-CAPTURE-COST-01: the longest age, in ticks, of the judged list (250 = 10 seconds). 0 = judge at every visit.")]
		public readonly int FootCandidateTicks = 250;
	}

	/// <summary>ENGINEER-FOOT-CAPTURE-COST-01: when the judged list may be read again. Free of world state so it can be tested.</summary>
	public static class EngineerFootCandidates
	{
		/// <summary>True while a list built at <paramref name="built"/> is at most <paramref name="ticks"/> old. Never built, or 0 ticks = false.</summary>
		public static bool Fresh(int now, int built, int ticks) => built >= 0 && ticks > 0 && now >= built && now - built <= ticks;

		/// <summary>The kept entries of one owner that still exist, in their kept order.</summary>
		public static IEnumerable<T> Living<TOwner, T>(Dictionary<TOwner, List<T>> byOwner, TOwner owner, System.Func<T, bool> exists)
		{
			if (owner == null || !byOwner.TryGetValue(owner, out var list))
				yield break;

			foreach (var entry in list)
				if (exists(entry))
					yield return entry;
		}
	}

	public partial class EngineerBotModule
	{
		readonly Dictionary<OpenRA.Player, List<Actor>> footJudged = new();
		int footJudgedTick = -1;
#if CAMEO_DEV_LOGGING
		int footJudgedReuses; // ENGINEER-FOOT-CAPTURE-TIMING-01 (DEV only)
#endif

		bool FootCandidateCostOn => Info.FootCandidateCost;

		// The same test as the general pass used per visit, for every owner at once: capture-capable type first, then the fog judgement.
		// World order is kept inside each owner's list, so the later stable sort sees the same order as before.
		IEnumerable<Actor> FootJudgedOf(OpenRA.Player owner)
		{
			if (!EngineerFootCandidates.Fresh(world.WorldTick, footJudgedTick, Info.FootCandidateTicks))
			{
#if CAMEO_DEV_LOGGING
				var footJudgedStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
				foreach (var list in footJudged.Values)
					list.Clear();

				foreach (var a in world.Actors)
				{
					if ((Info.PerfCapturePrefilter && !a.Info.HasTraitInfo<CaptureManagerInfo>()) || !Judge(a, out var judged) || judged == null)
						continue;

					if (!footJudged.TryGetValue(judged, out var list))
						footJudged[judged] = list = new List<Actor>();

					list.Add(a);
				}

				footJudgedTick = world.WorldTick;
#if CAMEO_DEV_LOGGING
				// ENGINEER-FOOT-CAPTURE-TIMING-01 (DEV only): one line per rebuild of the judged list.
				if (world.WorldTick > 10 && OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"ENG-FOOT-JUDGED-01 seat={player.InternalName} tick={world.WorldTick} rebuild_us={(System.Diagnostics.Stopwatch.GetTimestamp() - footJudgedStart) * 1000000L / System.Diagnostics.Stopwatch.Frequency} owners={footJudged.Count} actors={footJudged.Values.Sum(l => l.Count)} reused_visits={footJudgedReuses}");

				footJudgedReuses = 0;
#endif
			}
#if CAMEO_DEV_LOGGING
			else
				footJudgedReuses++;
#endif

			return EngineerFootCandidates.Living(footJudged, owner, static a => !a.IsDead && a.IsInWorld);
		}
	}
}
