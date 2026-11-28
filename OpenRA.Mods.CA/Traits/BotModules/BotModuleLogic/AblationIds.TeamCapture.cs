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
	// TEAM-HIVEMIND-01 slice 5 rows (arm the dormant TC-2e capture claims). Owner: Sonnet.
	// Off = the pre-change behaviour byte for byte: Info switch false is the release control, the row is the DEV ablation.
	public static partial class AblationIds
	{
		// TC-2e: yield a capture or contest target to an outranking ally's published claim (Engineer, GarrisonContest).
		public const string TeamCaptureClaims = "bf_team_capture_claims";

		// BF-2: prefer in-shard capture targets (deterministic cell hash mod team size).
		public const string TeamCaptureShard = "bf_capture_shard";
	}
}
