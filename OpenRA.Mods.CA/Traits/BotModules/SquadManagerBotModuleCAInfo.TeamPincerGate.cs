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
	// TEAM-CLUSTER-01 slice team_pincer (design notes 03 D, 04 B, 05). Off in code and in classic; the arm in the generic yaml comes with the wiring
	// commit, not with this one (the pure core changes nothing in a game). Every value below is the prior of a learnable.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("TEAM-CLUSTER-01 (row team_pincer; needs the one launcher, WAVE-MIN and the gate tables): a committed team force that can fill two or more prongs",
			"is split over the entrance gates of the target, with a rear raid of fast units and air support timed to the first contact.",
			"Off in code and classic = the team order as before.")]
		public readonly bool TeamPincerGateEnabled = false;

		[Desc("team_pincer prior (learnable team_cluster.min_prong_value, clamp 250..4000): the least value of one prong, per mille of the wave bar value.")]
		public readonly int TeamPincerMinProngPermille = 1000;

		[Desc("team_pincer prior (learnable team_cluster.prong_bias, clamp 500..2000): shifts the prong count, per mille.")]
		public readonly int TeamPincerProngBiasPermille = 1000;

		[Desc("team_pincer prior (learnable team_cluster.gate_eta_slack, clamp 10..1000): how much longer than to its nearest entrance a seat may travel to open another one, per mille.")]
		public readonly int TeamPincerGateSlackPermille = 250;

		[Desc("team_pincer prior (learnable team_cluster.raider_share, clamp 10..500): the share of the committed value that raids the rear, per mille.")]
		public readonly int TeamPincerRaiderSharePermille = 150;

		[Desc("team_pincer prior (learnable team_cluster.stage_hops, clamp 1..3): zones before the entrance at which a prong stages.")]
		public readonly int TeamPincerStageHops = 1;

		[Desc("team_pincer prior (learnable team_cluster.staged_share, clamp 500..1000): the part of its awarded value a prong must report staged, per mille.")]
		public readonly int TeamPincerStagedSharePermille = 800;

		[Desc("team_pincer prior (learnable team_cluster.stage_timeout, clamp 250..6000): ticks after the staging time at which the go is decided on what is staged.")]
		public readonly int TeamPincerStageTimeoutTicks = 1500;

		[Desc("team_pincer prior (learnable team_cluster.stage_slack, clamp 10..1000): the margin on the longest travel to staging, per mille.")]
		public readonly int TeamPincerStageSlackPermille = 250;

		[Desc("team_pincer prior (learnable team_cluster.stage_backoff, clamp 250..12000): ticks before a target is staged against again, doubled per failure.")]
		public readonly int TeamPincerStageBackoffTicks = 1500;

		[Desc("team_pincer prior (learnable team_cluster.air_hold_distance, clamp 8..60): cells from the target at which aircraft hold.")]
		public readonly int TeamPincerAirHoldCells = 20;

		[Desc("team_pincer prior (learnable team_cluster.air_lead_ratio, clamp 500..2000): the air lead as a ratio of the flight time, per mille.")]
		public readonly int TeamPincerAirLeadPermille = 1000;

		[Desc("team_pincer prior (learnable team_cluster.air_contact_timeout, clamp 100..3000): ticks after the predicted contact at which waiting aircraft return.")]
		public readonly int TeamPincerAirContactTimeoutTicks = 750;

		[Desc("Perf bounds, not behaviour knobs: a prong reports what it has staged every so many ticks, and a report older than the second value counts as nothing.")]
		public readonly int TeamPincerReportTicks = 25;
		public readonly int TeamPincerReportMaxAgeTicks = 75;
	}
}
