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
	/// <summary>
	/// BWM step 5 slice 6, S6-4 (row fog_defence_centre, Orchestrator ruling 2026-12-19): where a defence centre is set when an own actor is hit. "Firing reveals the shooter" works the way
	/// a human sees it: the human sees "under attack" at the damaged own unit or building, and sees the attacker only while it is visible. So the centre is the position of the DAMAGED own
	/// actor, and the attacker's position is used only when the attacker is visible to the bot at that moment. One helper for the defence-centre update and for the protection squad's
	/// target, so the two can no longer disagree. Row off = the attacker's position, as before.
	/// </summary>
	public static class DefenceCentreCA
	{
		/// <summary>The attacker is in the world and the bot's player can see it now (the same CanBeViewedByPlayer test the squad manager's IsNotHiddenUnit uses).</summary>
		public static bool AttackerSeen(Actor attacker, Player viewer) =>
			attacker != null && attacker.IsInWorld && attacker.CanBeViewedByPlayer(viewer);

		/// <summary>Pure rule, for tests: the attacker's cell when it is seen, else the damaged actor's cell.</summary>
		public static CPos Pick(bool attackerSeen, CPos victim, CPos attacker) => attackerSeen ? attacker : victim;

		/// <summary>The cell the defence centre takes, or null when there is none (an unseen attacker and a damaged actor with no cell). Row off = the attacker's cell, today's rule.</summary>
		public static CPos? CentreFor(bool fogHonest, Actor victim, Actor attacker, Player viewer)
		{
			if (!fogHonest || AttackerSeen(attacker, viewer))
				return attacker.Location;

			return victim != null && victim.OccupiesSpace != null ? victim.Location : null;
		}
	}
}
