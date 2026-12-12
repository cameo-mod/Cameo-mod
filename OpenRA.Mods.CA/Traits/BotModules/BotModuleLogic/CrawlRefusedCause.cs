#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// CRAWL FULL COMMIT S1-b (checklist 02, C6; log only): the cause of a cell the crawl's forward search refused, one cause per refused cell, taken from the first failing test of the
	/// placement chain the search already runs. Pure: no world access here. The counts are written only in a DEV build while the crawl decision log is active; otherwise
	/// <see cref="BaseBuilderQueueEvalCA.CrawlSearchStats.RefusedCauses"/> stays null, the rows carry no cause field and no extra query runs.
	/// C6 names seven causes (own, ally, enemy, terrain, resource, spacing, other). Two more are kept apart so that "other" stays small: neutral (a tree, rock or civilian building on the
	/// footprint) and area (not adjacent to buildable area). Spacing is the search's own gap counter and area includes its adjacency counter, so the nine row fields add up to
	/// refused_place + refused_far + refused_gap.
	/// The owner causes (own, ally, enemy, neutral) can name an occupant the bot cannot see. They are for the DEV read only: no decision and no learner (CRAWL-LEARN included) may take
	/// these row fields as an input.
	/// </summary>
	public static class CrawlRefusedCause
	{
		public const int Other = 0;
		public const int Own = 1;
		public const int Ally = 2;
		public const int Enemy = 3;
		public const int Neutral = 4;
		public const int Terrain = 5;
		public const int Resource = 6;
		public const int Area = 7;
		public const int Kinds = 8;

		/// <summary>An actor or building stands on a footprint tile: whose it is. First hit wins: own, ally, enemy, else neutral.</summary>
		public static int OfOccupant(bool own, bool ally, bool enemy) => own ? Own : ally ? Ally : enemy ? Enemy : Neutral;

		/// <summary>No occupant: the ground refuses (on a resource = resource, else terrain), else the cell is not adjacent to buildable area, else other.</summary>
		public static int OfGround(bool terrainRefuses, bool onResource, bool notAdjacent) =>
			terrainRefuses ? (onResource ? Resource : Terrain) : notAdjacent ? Area : Other;

		/// <summary>Count one refused cell into its cause. Touches no counter the search decides with. No counts array (release, log off) or an unknown cause = nothing or other.</summary>
		public static void Count(BaseBuilderQueueEvalCA.CrawlSearchStats stats, int cause)
		{
			var causes = stats?.RefusedCauses;
			if (causes == null || causes.Length < Kinds)
				return;

			causes[cause > Other && cause < Kinds ? cause : Other]++;
		}

		/// <summary>The cause fields of a search row; no counts array = the row is returned as it was.</summary>
		public static BotDecisionLine Append(BotDecisionLine line, BaseBuilderQueueEvalCA.CrawlSearchStats stats)
		{
			var causes = stats?.RefusedCauses;
			if (causes == null || causes.Length < Kinds)
				return line;

			return line
				.Int("refused_own", causes[Own])
				.Int("refused_ally", causes[Ally])
				.Int("refused_enemy", causes[Enemy])
				.Int("refused_neutral", causes[Neutral])
				.Int("refused_terrain", causes[Terrain])
				.Int("refused_resource", causes[Resource])
				.Int("refused_spacing", stats.RejectedGap)
				.Int("refused_area", causes[Area] + stats.RejectedFar)
				.Int("refused_other", causes[Other]);
		}
	}
}
