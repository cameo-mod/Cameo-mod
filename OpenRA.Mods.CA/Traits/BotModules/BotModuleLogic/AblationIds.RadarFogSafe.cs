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
	// ARCH-018 row (radar_fog_safe). Reviewers: Fable (fog honesty), Sol (determinism).
	public static partial class AblationIds
	{
		// The radar contacts module admits an actor the player cannot see now only from its frozen record
		// (valid, not hidden; snapshot cell, owner and class). It never reads the live actor or HasRenderables there.
		// Off = the pre-ARCH-018 live predicate.
		public const string RadarFogSafe = "radar_fog_safe";
	}
}
