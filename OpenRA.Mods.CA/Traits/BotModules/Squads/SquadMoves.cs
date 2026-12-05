#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>UBA-SQUAD-01 S3: squad-to-squad moves as one membership move, engine-free so a test runs the same code as the manager.</summary>
	public static class SquadMoves
	{
		/// <summary>
		/// Part of a squad leaves it for a new squad that then enters the roster (the pincer split). The list writes and their
		/// order are those the split always made: each unit out of the source, into the new squad, then the squad into the
		/// roster. With the lease door on, the whole is one move, so no unit is released and claimed again on the way.
		/// </summary>
		public static void SplitOff<TSquad, T, TKey>(SquadLeaseDoor<TKey> door, SquadRoster<TSquad> roster,
			SquadMemberList<T, TKey> source, TSquad half, SquadMemberList<T, TKey> halfUnits, IReadOnlyList<T> leaving)
			where TKey : class
		{
			using (SquadLeaseDoor<TKey>.Move(door))
			{
				foreach (var u in leaving)
				{
					source.Remove(u);
					halfUnits.Add(u);
				}

				roster.Add(half);
			}
		}
	}
}
