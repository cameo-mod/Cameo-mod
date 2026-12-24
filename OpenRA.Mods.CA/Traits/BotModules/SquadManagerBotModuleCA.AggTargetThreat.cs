#region Copyright & License Information
/**
 * Copyright (c) OpenRA Developers and Contributors (see AUTHORS).
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("AGG-TARGET-THREAT-01: use seen and shared remembered defence when ranking AggTeam targets.")]
		public readonly bool AggTargetThreat = false;
	}

	public static partial class AblationIds
	{
		public const string AggTargetThreat01 = "agg_target_threat_01";
	}

	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateAggTargetThreat;
		bool AggTargetThreatOn => Info.AggTargetThreat && !ablateAggTargetThreat.Off(Player, AblationIds.AggTargetThreat01);
#if CAMEO_DEV_LOGGING
		bool aggTargetThreatLogged;
		int aggTargetThreatLogTick;
		uint aggTargetThreatLogId;
		int aggTargetThreatLogSeen;
		int aggTargetThreatLogShared;
		int aggTargetThreatLogOwn;
		int aggTargetThreatLogResult;
#endif
	}

	internal static class AggTargetThreatPolicy
	{
		// Approximation: a scout mark or stale snapshot can lose up to the target's own value.
		internal static int Select(bool enabled, int seen, int shared, int own) =>
			enabled ? Math.Max(seen, Math.Max(0, shared - Math.Max(0, own))) : seen;
	}
}
