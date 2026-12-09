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
	// QUEUE-BUSY-02 (ChatGPT S10 triage row 7, R_CHATGPT_S10_FABLE_01 A3): the rescue pick ranks by need and admits a first copy with the planner's first-copy reserve.
	// Row off = QUEUE-BUSY-01 as it was: cheapest first, the S10 reserve for every rescued type.
	public static partial class AblationIds
	{
		public const string QueueBusy02 = "queue_busy_02";
	}
}
