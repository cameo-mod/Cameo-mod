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
	// YARD-REFRESH-01 (CRASH_ROOT_01 G1-G3, ChatGPT S2 triage). YardRefresh off = the planner's own-yard list and the ExpandContext cache change only at the 250-tick replan walk (the pre-fix behaviour).
	public static partial class AblationIds
	{
		public const string YardRefresh = "yard_refresh";
	}
}
