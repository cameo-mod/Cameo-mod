#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("RAID-PATH-THREAT-01 (bug tier RAID-R06-01/02; row raid_path_threat; needs RaidHarvEnabled): the explored-only raid route is searched with a per-cell cost of k x the remembered threat at the cell (the merged fog-memory grid) plus k x the package value for a cell near a recent raid incident (fading to zero over the learned raid.incident_decay), so a short corridor through a remembered defence loses to a longer clear one. After the search the whole route is risk-gated on every 4th cell (the RaidLanes sampler), not only on the waypoints, and the raid holds at the first failing cell. Off = the old route, waypoints gated only.")]
		public readonly bool RaidPathThreat = false;

		[Desc("RAID-PATH-THREAT-01: PRIOR of the learned knob raid.path_threat_k in thousandths (path cost units per unit of remembered threat; bounds 0..4000, non-negative; 0 = the threat does not steer the search, the post-search gate still holds).")]
		public readonly int RaidPathThreatKMilli = 100;
	}
}
