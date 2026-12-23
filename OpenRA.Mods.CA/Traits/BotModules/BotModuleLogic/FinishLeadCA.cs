#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// FINISH-LEAD-01 (row finish_lead_01), the pure part. A team far ahead lost time between its waves: a pincer turn at the push, the gather minimum, the
	/// barrier wait of a lone seat and the pause after an order that got no squad (FINISH_LEAD_01_FINDINGS ae70b146, steps 1-3). While the lead holds these
	/// four waits are dropped. WAVE-MIN, the push bar and the engage line are not touched.
	/// </summary>
	public static class FinishLeadCA
	{
		public const string RatioKnob = "finish.lead_ratio_pct";
		public const int MinRatio = 150;
		public const int MaxRatio = 800;

		public const int NoPincer = 1;
		public const int GatherMin = 2;
		public const int SyncSolo = 4;
		public const int NoPause = 8;

		/// <summary>
		/// The lead: the team's army is at least <paramref name="ratioPercent"/> percent of the enemy army plus defence the bot has seen and remembers.
		/// Unknown numbers (no scan yet, no army snapshot, no enemy fact, an enemy total of 0) are never a lead.
		/// </summary>
		public static bool Holds(bool scanned, bool armyKnown, bool factsKnown, long ownArmy, long enemyArmy, long enemyDefence, int ratioPercent) =>
			scanned && armyKnown && factsKnown && AllInAhead.Army(ownArmy, enemyArmy, enemyDefence, Math.Clamp(ratioPercent, MinRatio, MaxRatio));

		/// <summary>The gather minimum of an order: none while the lead holds and the arrived blob is a full wave.</summary>
		public static int GatherMinTicks(bool leadAndWave, int minTicks) => leadAndWave ? 0 : minTicks;

		/// <summary>The seats the barrier waits for: none when the lead holds for a full live wave and the team has one bot seat (it would wait for its own late units).</summary>
		public static int SyncWaited(bool lead, int seats, int waited) => lead && seats <= 1 ? 0 : waited;

		/// <summary>The tick the pause before the next order counts from: an order that got no squad starts no new pause while the lead holds.</summary>
		public static int CancelTick(bool lead, string cancel, int before, int after) => lead && cancel == "no_squads" ? before : after;
	}

	// Row off = the four waits as before.
	public static partial class AblationIds
	{
		public const string FinishLead01 = "finish_lead_01";
	}
}
