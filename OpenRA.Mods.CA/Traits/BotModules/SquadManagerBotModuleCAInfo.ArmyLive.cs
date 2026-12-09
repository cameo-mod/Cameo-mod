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

namespace OpenRA.Mods.CA.Traits
{
	// ARMY-LIVE-01 (triage d82c1e94 row 1). Every switch defaults to false; each has its own DEV ablation row (AblationIds.ArmyLive*).
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("ARMY-LIVE-01 slice A (DEV row al_publish_why). On: the team leader writes a change-only tl_publish decision row with the reason its " +
			"TeamLeadPublish opened no order (initial delay, order open, republish hold, below the bars, cadence, rally floor, no target) and the blob and bars. " +
			"Diagnostic only: decisions are unchanged, and nothing is written while the decision log is off.")]
		public readonly bool ArmyLivePublishWhy = false;
	}
}
