#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// HARASS-LANES S1+S2 (USER playtest 12-12: the early raids took the same route every game; design 47b71876, S0 be8f7576). The switch defaults to false
	// (@classic keeps it); the personalities arm it in ai.yaml (arm-all rule). Every theta, T and eps below is a learnable PRIOR (learning is S3); only the
	// clamps (eps >= 0.05, T in [0.25, 4], |theta| <= 5) are fixed safety values.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("HARASS-LANES S1+S2 (release switch; the DEV row is raid_lanes_pick). On: Guerrilla, Harass and InfantryRush squads and the TankSneak play pick their lane from one " +
			"static lane set per (own start, enemy start), built once at the first bot tick, with a seeded softmax-with-floor pick over generic lane features. Off = the old routes.")]
		public readonly bool RaidLanesPick = false;

		[Desc("HARASS-LANES: abstract steps at each end of a route that later lane searches may reuse (structural prior, not behaviour).")]
		public readonly int RaidLaneEndRadius = 1;

		[Desc("HARASS-LANES: a candidate lane sharing at least this percent of its buckets with a kept lane is dropped (structural prior).")]
		public readonly int RaidLaneOverlapMaxPct = 50;

		[Desc("HARASS-LANES: at most this many lanes per start pair (structural prior, budget-capped).")]
		public readonly int RaidLaneMax = 6;

		[Desc("HARASS-LANES: PRIOR of theta_len in hundredths (score weight of length over the shortest lane; clamped to |5|).")]
		public readonly int RaidLaneThetaLen = -100;

		[Desc("HARASS-LANES: PRIOR of theta_edge in hundredths (score weight of the fraction of the lane near the map edge; clamped to |5|).")]
		public readonly int RaidLaneThetaEdge = 50;

		[Desc("HARASS-LANES S2: PRIOR of the smallest edge fraction (percent of the lane near the map edge) a static lane needs to join the TankSneak arc candidates (clamp 0-100; 0 = every lane, theta_edge alone decides).")]
		public readonly int RaidLaneSneakEdgeMinPct = 50;

		[Desc("HARASS-LANES: PRIOR of theta_exposure in hundredths (score weight of the remembered threat along the lane; clamped to |5|).")]
		public readonly int RaidLaneThetaExposure = -150;

		[Desc("HARASS-LANES: PRIOR of theta_main in hundredths (score weight of the overlap with the main army's last route; clamped to |5|).")]
		public readonly int RaidLaneThetaMain = -50;

		[Desc("HARASS-LANES: PRIOR of theta_repeat in hundredths (score weight of the decayed count of own raids on the lane; clamped to |5|).")]
		public readonly int RaidLaneThetaRepeat = -100;

		[Desc("HARASS-LANES: PRIOR of theta_ally in hundredths (score weight of the decayed count of allied raids on the lane; clamped to |5|).")]
		public readonly int RaidLaneThetaAlly = -50;

		[Desc("HARASS-LANES: PRIOR of the softmax temperature T in hundredths (clamped to 0.25-4).")]
		public readonly int RaidLaneTemperature = 100;

		[Desc("HARASS-LANES: PRIOR of the exploration floor eps in percent (every lane keeps at least eps/K; clamped to at least 5, the fixed safety floor).")]
		public readonly int RaidLaneExploreFloorPct = 10;

		[Desc("HARASS-LANES: PRIOR of the half-life in ticks of the own and allied raid recency.")]
		public readonly int RaidLaneRecencyHalfLifeTicks = 4500;

		[Desc("HARASS-LANES: the reference locomotor of the static lane geometry (the squad's own locomotor drops the waypoints it cannot enter). Empty or absent = the first ground locomotor.")]
		public readonly string RaidLaneLocomotor = "tracked";

		[Desc("HARASS-LANES: a lane cell within this many cells of the map bounds counts as edge (structural).")]
		public readonly int RaidLaneEdgeCells = 6;

		[Desc("HARASS-LANES: ticks the remembered-threat exposure of a lane is cached for (perf bound, at least 50).")]
		public readonly int RaidLaneExposureCacheTicks = 50;
	}
}
