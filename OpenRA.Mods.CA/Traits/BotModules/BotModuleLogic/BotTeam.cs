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
	/// TEAM-SEATS-01: who is on a bot's team. <c>Player.IsAlliedWith(other)</c> is not that test: the engine answers Ally for every player that is spectating,
	/// and a DEFEATED player is spectating, so a defeated enemy read as a team member (6v6 of 2026-12-22, decision 261bd2a0: both teams shared one team
	/// board from the first defeat on). The team is what the alliance masks say; the win state is not an input, so a defeated ally stays on the team and a
	/// defeated enemy never joins it. Every site keeps its own alive filter.
	/// </summary>
	public static class BotTeam
	{
		/// <summary>The rule itself, pure for the tests: me, or a combatant my alliance mask holds.</summary>
		public static bool Same(bool isMe, bool otherNonCombatant, bool alliedByMask) => isMe || (!otherNonCombatant && alliedByMask);

		public static bool SameTeam(OpenRA.Player me, OpenRA.Player other) =>
			me != null && other != null && Same(me == other, other.NonCombatant, me.AlliedPlayersMask.Overlaps(other.PlayerMask));

		/// <summary>An enemy combatant of me by the masks, alive or fallen. The engine's relation answers Ally for a defeated player, so it cannot count the fallen (ALLIN-DEFEAT-TRIGGER-01).</summary>
		public static bool Opposes(bool otherNonCombatant, bool enemyByMask) => !otherNonCombatant && enemyByMask;

		public static bool IsEnemyTeam(OpenRA.Player me, OpenRA.Player other) =>
			me != null && other != null && me != other && Opposes(other.NonCombatant, me.EnemyPlayersMask.Overlaps(other.PlayerMask));
	}
}
