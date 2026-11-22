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
	// RR-DROP-FIX-01 rows (RR_DROP_FIX_01_DESIGN _01.._03). DEV ablation only; a release has no provider, so every row is ON.
	public static partial class AblationIds
	{
		/// <summary>Fix A: unit intervals are absolute due ticks. Off = the old per-call countdown.</summary>
		public const string RrUnitInterval = "rr_unit_interval";

		/// <summary>Fix B'': a starved external request may join a busy queue at depth + 1. Off = empty queue only.</summary>
		public const string RrRequestFirst = "rr_request_first";

		/// <summary>Fix A for BaseBuilder BuildingIntervals (its own commit).</summary>
		public const string RrBuildingInterval = "rr_building_interval";

		/// <summary>Census hit #3: the saturation-latch recovery probe counts elapsed world ticks. Off = one per call.</summary>
		public const string RrProbeInterval = "rr_probe_interval";

		/// <summary>Census hit #4: the new-base check (not enough water) counts elapsed world ticks. Off = one per call.</summary>
		public const string RrBasesInterval = "rr_bases_interval";

		/// <summary>Census hit #5: the initial attack-force delay counts elapsed world ticks. Off = one per call.</summary>
		public const string RrAttackDelay = "rr_attack_delay";

		/// <summary>Census hit #6: the harvester respond-to-attack cooldown counts elapsed world ticks. Off = one per visit.</summary>
		public const string RrRespondCooldown = "rr_respond_cooldown";

		/// <summary>Census hit #16: the combat-analysis weight decay counts elapsed world ticks. Off = one per visit.</summary>
		public const string RrDecayInterval = "rr_decay_interval";

		/// <summary>Census hits #8 to #14: the Fransbot scan timers count elapsed world ticks. Off = one per visit.</summary>
		public const string RrFransScan = "rr_frans_scan_interval";

		/// <summary>Census hit #17: the tactical-map bridge recheck counts elapsed world ticks. Off = one per visit.</summary>
		public const string RrTopologyRecheck = "rr_topology_recheck";
	}
}
