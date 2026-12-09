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
	// LATCH-SCOPE-01 (playtest 12-09, triage #3): one unplaceable item (not a refinery, not a defence) waits for itself only; the saturation latch no longer holds the whole queue.
	// Row off = the queue-wide saturation latch as before.
	public static partial class AblationIds
	{
		public const string LatchScope01 = "latch_scope_01";
	}
}
