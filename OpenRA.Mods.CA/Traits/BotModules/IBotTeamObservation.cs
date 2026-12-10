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
	/// BOT-WORLD-MODEL-01 step 4 (layer L1, neutral): the enemies one team can see this tick, scanned once per team and read by every bot of it.
	/// Fog honest: an enemy is in the set only because at least one member can view it now (Actor.CanBeViewedByPlayer). Nothing about an enemy's personality
	/// or internal state is read, so the same contract works against human players.
	/// </summary>
	public interface IBotTeamObservation
	{
		/// <summary>The switch is on, this bot is a registered member of its team's board AND the board served this tick (a pass over the work budget is declined whole, never shown
		/// partly: S23 item 5 (c)(d)). Readers keep their own scan when false, so a missing board can never read as "no enemies".</summary>
		bool Armed { get; }

		/// <summary>World tick of the last completed pass. A read of <see cref="VisibleEnemies"/> or <see cref="IsVisibleTo"/> always completes the pass for the current tick first.</summary>
		int Tick { get; }

		/// <summary>Enemy actors (any owner that is an enemy of at least one member) that at least one member can view now, in actor-id order. Read only; stable until the next pass.</summary>
		IReadOnlyList<Actor> VisibleEnemies { get; }

		/// <summary>Per-member overlay: whether <paramref name="member"/> itself can view <paramref name="enemy"/> (detection, cloak and jamming differ per player). The answer is as of the pass (the first read of the tick): a member that reads after another player's shroud update sees at most one tick old visibility. That is still fog honest (it never shows more than the member saw one tick ago) and DEV verify lines that differ for this reason are a known class (overlay as of the pass).</summary>
		bool IsVisibleTo(Actor enemy, OpenRA.Player member);
	}
}
