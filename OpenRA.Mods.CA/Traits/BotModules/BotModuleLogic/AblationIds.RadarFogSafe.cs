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
		// The radar dot admission keeps the renderer's own predicate. Under the row only its portrait term changes: the
		// sim-side form (frozen record valid, fogged, not shrouded) replaces the render-tick FrozenActor.HasRenderables.
		// Off = the classic HasRenderables term.
		public const string RadarFogSafe = "radar_fog_safe";
	}
}
