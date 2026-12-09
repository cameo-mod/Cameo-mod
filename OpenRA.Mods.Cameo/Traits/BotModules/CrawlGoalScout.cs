#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// CRAWL-LEARN-01 F6c SCOUT THE GOAL (Orchestrator ruling on F6, 12-09; ablation row crawl_goal_scout). The 12-09 playtest crawled toward the middle gold for the whole game and never SAW it: enemy_seen_buildings was 0
	/// in all 36 rows while the USER settled it at t=5994, so the observed-presence row (F6b) had nothing to read. The committed goal's field is therefore looked at: when none of its sample cells has been in the
	/// bot's own vision for the learned number of ticks, the field's centre is published as scout interest through the existing scout seam (IBotScoutInterestProvider), so the scout module sends a scout there. Fog-honest:
	/// only the bot's own vision is read (its Shroud), never an enemy's state. Pure and world-free, for the tests.
	/// </summary>
	public static class CrawlGoalScout
	{
		/// <summary>The learned knob's registry name (tools/ai/learnables.yaml): the ticks a field may stay out of the bot's vision before it is scouted.</summary>
		public const string StaleKnob = "crawl.goal_stale_ticks";

		public const int MinStaleTicks = 300;
		public const int MaxStaleTicks = 12000;

		public static int ClampStaleTicks(int ticks) => Math.Clamp(ticks, MinStaleTicks, MaxStaleTicks);

		/// <summary>Whether the field is stale: never seen (<paramref name="lastSeenTick"/> negative) or last seen <paramref name="staleTicks"/> ticks ago or more.</summary>
		public static bool Stale(int lastSeenTick, int nowTick, int staleTicks) => lastSeenTick < 0 || nowTick - lastSeenTick >= staleTicks;

		/// <summary>Ticks since the field was last seen; -1 when it never was.</summary>
		public static int AgeTicks(int lastSeenTick, int nowTick) => lastSeenTick < 0 ? -1 : Math.Max(0, nowTick - lastSeenTick);

		/// <summary>The cells whose vision counts as seeing the field: its centre and the four cells <paramref name="offsetCells"/> away along the axes (a field is wider than one cell).</summary>
		public static CPos[] SamplePoints(CPos center, int offsetCells)
		{
			var o = Math.Max(0, offsetCells);
			return new[]
			{
				center,
				new CPos(center.X + o, center.Y),
				new CPos(center.X - o, center.Y),
				new CPos(center.X, center.Y + o),
				new CPos(center.X, center.Y - o),
			};
		}
	}
}
