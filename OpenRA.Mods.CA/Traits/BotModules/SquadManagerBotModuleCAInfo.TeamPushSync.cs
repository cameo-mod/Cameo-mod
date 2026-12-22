#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("TEAM-PUSH-SYNC-01 master flag (switch row team_push_sync_01). A due team push first calls every seat's joinable pool to the rally and waits for the slowest seat,",
			"then every seat starts its gathered units on one shared world tick. Off = each squad starts on its own next pass, as before. Inert without the team lead.")]
		public readonly bool TeamPushSync = false;

		[Desc("Learned as team.push_sync_barrier_ticks (rank 466). The longest wait for the slowest seat after the push became due. Range 100-1200.")]
		public readonly int TeamPushSyncBarrierTicks = 600;

		[Desc("Learned as team.push_sync_arrive_percent (rank 467). A seat is ready when this share of its committed units stands at the rally. Range 70-100.")]
		public readonly int TeamPushSyncArrivePercent = 90;

		[Desc("Not a behaviour value: how far ahead of the push decision the shared start tick is set, and the time each seat has to scan and pick targets in slices.")]
		public readonly int TeamPushSyncLeadTicks = 10;

		[Desc("Work budget, not a behaviour value: the most pool units one seat calls to the rally per tick. The rest follow on the next ticks.")]
		public readonly int TeamPushSyncCallUnitsPerTick = 40;
	}
}
