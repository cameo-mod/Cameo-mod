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
	// ARMY-LIVE-01 (CHATGPT_PLAYTEST_20261209_TRIAGE_01 row 1; playtest 12-09: a solo bot held its army, the team publish never opened an order).
	public static partial class AblationIds
	{
		// Off = no tl_publish decision rows (slice A: why the leader's TeamLeadPublish opened no order).
		public const string ArmyLivePublishWhy = "al_publish_why";
	}
}
