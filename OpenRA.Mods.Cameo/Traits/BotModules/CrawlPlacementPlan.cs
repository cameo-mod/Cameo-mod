#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// CRAWL_FULL_COMMIT_DESIGN_02 slice S1 (section 7; checklist 01 C3), log only: the plan class of a placement the bot just ordered, in the words of design D1 and D3. S1 measures what
	/// today's code does, so that the 6v6 number "buildings go to the back while a goal is live" (H5) can be read per building; it places nothing. Pure, no world access.
	/// </summary>
	public static class CrawlPlacementPlan
	{
		public const string Link = "link";
		public const string BesideChain = "beside_chain";
		public const string RefineryField = "refinery_field";
		public const string RearFragile = "rear_fragile";
		public const string DefendRequest = "defend_request";
		public const string BaseNoGoal = "base_no_goal";
		public const string BaseRungFallback = "base_rung_fallback";
		public const string Other = "other";

		/// <summary>Written by no code yet: design D3's placement behind a contested segment arrives with slice S3. Kept here so the read-out knows the full list.</summary>
		public const string DensifyContested = "densify_contested";

		/// <summary>
		/// Log threshold only: design D6's prior for "a fight cell" (remembered enemy value at the cell). The behaviour value is the learnable that arrives with D6; the row also carries
		/// the raw threat, so the read-out can apply any other line.
		/// </summary>
		public const int FightMinValuePrior = FragileRearCA.FightMinValue;

		/// <summary>
		/// First hit wins. Not a building placement (a plug) = other. A crawl link = link. A claimed refinery = refinery_field. A defence the defence advisor placed (a protection request
		/// or a lane slot) = defend_request; a defence at the planner's front-defence cell = beside_chain. A fragile building = rear_fragile. Everything else went to the base:
		/// base_rung_fallback while a goal is committed (the case the USER rule forbids), base_no_goal otherwise.
		/// </summary>
		public static string Of(string type, bool placeBuilding, bool advisedDefence, bool refineryClaimed, bool fragile, bool goalCommitted, bool atFrontDefenceCell)
		{
			if (!placeBuilding)
				return Other;

			if (type == "BaseCrawl")
				return Link;

			if (type == "Refinery" && refineryClaimed)
				return RefineryField;

			if (advisedDefence)
				return DefendRequest;

			if (type == "Defense" && atFrontDefenceCell)
				return BesideChain;

			if (fragile || type == "Fragile")
				return RearFragile;

			return goalCommitted ? BaseRungFallback : BaseNoGoal;
		}

		public static bool FightCell(int threatAtCell) => threatAtCell >= FightMinValuePrior;

		public static BotDecisionLine Line(int seat, int tick, string module, string plan, string item, string type, CPos cell, int goal, bool paused, int threat, int aimDistance)
		{
			return BotDecisionLine.Begin("decision", tick, module)
				.Int("seat", seat)
				.Str("decision", "placement_plan")
				.Str("reason", plan)
				.Str("item", item ?? "")
				.Str("type", type ?? "")
				.Int("cx", cell.X)
				.Int("cy", cell.Y)
				.Str("plan", plan)
				.Int("goal", goal)
				.Bool("goal_paused", paused)
				.Int("fight_cell", FightCell(threat) ? 1 : 0)
				.Int("threat", threat)
				.Int("aim_distance", aimDistance);
		}
	}
}
