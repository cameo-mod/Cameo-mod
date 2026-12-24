#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// M2-e S3: a squad member list as the membership book sees it. A refused lease claim asks the list to drop the unit
	/// (<see cref="DeferRemoval"/>); the list does it at the end of its own write, never inside the book's callback.
	/// </summary>
	public interface ISquadMemberContainer<TKey>
	{
		void DeferRemoval(TKey key);
	}
}
