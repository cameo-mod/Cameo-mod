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
	// F7 CAPTURE-01 (FIX_PLAN_20261209B): the engineer priority pass tries every candidate, not only the first min(capturers, candidates). Owner: Haiku.
	public static partial class AblationIds
	{
		// Off = the old priority pass: at most min(capturers, candidates) attempts per evaluation, so a nearer candidate that fails shadows a farther one (the far oil derrick).
		public const string EngPriorityAllCandidates = "eng_prio_all_candidates";
	}
}
