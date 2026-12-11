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

using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// SHARED-INDEX-01 (BOT-WORLD-MODEL-01 step 2, layer L2): the one own-asset index of a bot player, read by every module that used to walk the world for its own actors.
	/// Own actors only: nothing here is an enemy or an ally, so nothing here needs a visibility test.
	/// A reader must (1) check <see cref="Armed"/> and keep its old path when it is false, (2) skip an actor that is dead or not in the world (an actor killed this tick
	/// leaves the index when the world removes it, at the end of the tick), (3) not keep a list across ticks, and (4) key any cache it derives on <see cref="Version"/>.
	/// </summary>
	public interface IBotOwnAssets
	{
		/// <summary>The index is switched on, hooked to the world and seeded. False = the reader uses its own scan.</summary>
		bool Armed { get; }

		/// <summary>Changes with every add and remove.</summary>
		int Version { get; }

		/// <summary>SHARED-INDEX-02 slice 1: changes only when the list of a flagged class changed (a unit spawn leaves the building version alone). Several flags give
		/// the sum of their versions, which changes exactly when one of them does; None gives 0. The key for a cache derived from those classes alone.</summary>
		int VersionOf(OwnAssetClass classes);

		/// <summary>The own actors of ONE class, in actor-id order.</summary>
		IReadOnlyList<Actor> Of(OwnAssetClass single);

		int CountOf(OwnAssetClass single);
	}
}
