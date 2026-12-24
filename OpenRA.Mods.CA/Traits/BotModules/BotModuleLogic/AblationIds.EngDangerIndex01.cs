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
	// ENG-CAPTURE-PERF-01 (ENG_CAPTURE_PERF_01_FABLE_01). Owner: Fable.
	public static partial class AblationIds
	{
		// The engineer's danger value of a cell and its guard count are read from one list of armed, judged actors built once per world tick (binned by position),
		// instead of one world scan per cell and per target. Same values. Off = the scans as before.
		public const string EngDangerIndex = "er_danger_index";
	}
}
