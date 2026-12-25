#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// DEFENCE-ON-FIRST-SIGHT-01: whether this bot has seen any enemy, from its own fog-honest memory. Implemented by the master-AI module over its observation
	/// table; read by the base builder, which must not name that class (the assemblies stay apart).
	/// </summary>
	public interface IBotFirstSightProvider
	{
		/// <summary>False when the provider does not observe through fog and so cannot tell; <paramref name="seen"/> is then false.</summary>
		bool TryGetEnemySeen(out bool seen);
	}
}
