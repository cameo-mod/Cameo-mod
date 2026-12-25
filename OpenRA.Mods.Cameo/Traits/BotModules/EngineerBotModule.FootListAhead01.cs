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

using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class EngineerBotModuleInfo
	{
		[Desc("ENGINEER-FOOT-LIST-AHEAD-01 (row engineer_foot_list_ahead_01): when the next capture visit is at most FootListAheadTicks away and the judged",
			"target list (FootCandidateCost) would be older than FootCandidateTicks at that visit, the list is rebuilt now. The visit then reads a list that is",
			"at most FootListAheadTicks old; no capture visit and no engineer start is moved. Only while the bot owns a capturer without a job.",
			"Needs FootCandidateCost. False = the list is rebuilt inside the visit that finds it too old, as before.")]
		public readonly bool FootListAhead = false;

		[Desc("ENGINEER-FOOT-LIST-AHEAD-01: how many ticks before a due capture visit the list may be rebuilt (25 = 1 second).")]
		public readonly int FootListAheadTicks = 25;
	}

	/// <summary>ENGINEER-FOOT-LIST-AHEAD-01, pure and testable without a world.</summary>
	public static class EngineerFootListAhead
	{
		/// <summary>True = rebuild now: the visit is not due yet, it is due within `aheadTicks`, and the list built at `built` would not be fresh at `due`.</summary>
		public static bool Due(int now, int due, int aheadTicks, int built, int listTicks) =>
			due > now && due - now <= aheadTicks && !EngineerFootCandidates.Fresh(due, built, listTicks);
	}

	public partial class EngineerBotModule
	{
		// Called at every engineer visit, before the capture period is asked. A visit that fires (due <= visitTick) never rebuilds here.
		void FootListAhead(int visitTick)
		{
			if (!Info.FootListAhead || !FootCandidateCostOn || capturingTypes.Count == 0 ||
				!EngineerFootListAhead.Due(visitTick, captureTicks.Due, Info.FootListAheadTicks, footJudgedTick, Info.FootCandidateTicks))
				return;

			// No capturer without a job = the general pass will not read the list: no walk.
			if (!world.ActorsHavingTrait<Captures>().Any(a => a.Owner == player && a.IsInWorld && !a.IsDead && !assigned.ContainsKey(a) &&
				capturingTypes.Contains(a.Info.Name.ToLowerInvariant())))
				return;

			// The same walk and the same judgement as the visit would make: FootJudgedOf rebuilds for every owner when the list is not fresh.
			footJudgedTick = -1;
			FootJudgedOf(null);
		}
	}
}
