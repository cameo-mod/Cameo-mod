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
	/// <summary>BOT-DISGUISE-02: what a computer player last saw of an enemy that can wear a disguise.</summary>
	public interface IBotLastSeenDisguise
	{
		/// <summary>True for the player's running bot.</summary>
		bool Watching { get; }

		/// <summary>Whether the target passed for a friend the last time this player had it in sight. False for one never seen.</summary>
		bool LastSawFooled(Actor target);
	}
}
