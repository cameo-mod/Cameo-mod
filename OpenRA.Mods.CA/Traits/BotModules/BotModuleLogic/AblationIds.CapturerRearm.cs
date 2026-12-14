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
	// ENG-REARM-01 row (PT1214-ENG, USER 12-12 "no engineers = a regression"). Owner: Sonnet.
	// ub_capturer_rearm off = a capturer type counts as a first copy once only (the old flag: "this bot never ordered it"); the old behaviour exactly.
	public static partial class AblationIds
	{
		public const string CapturerRearm = "ub_capturer_rearm";
	}
}
