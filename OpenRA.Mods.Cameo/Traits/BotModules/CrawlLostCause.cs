#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// CRAWL_FULL_COMMIT_DESIGN_02 slice S1 (section 7, the "lost" split; log only). The goal judge calls a committed goal "lost" when its field is not among the scored fields of the plan
	/// (<see cref="CrawlGoal.Judge"/>, <c>!present</c>). The scoring loop drops a field for one of a few reasons; this names the one that dropped the committed goal, so the DEV row
	/// <c>crawl_goal_lost</c> can say which. Pure and world-free: the planner notes the branch it took, nothing here decides anything.
	/// A field held by an enemy and a lost base do not appear: the scoring loop has no such branch today (an enemy on a field lowers its score, and with no own building the plan idles before the judge).
	/// </summary>
	public static class CrawlLostCause
	{
		/// <summary>The field is gone from the resource map, or its first-seen value is zero.</summary>
		public const string Depleted = "lost_depleted";

		/// <summary>An own refinery already serves the field (in its region, or within the claim radius of its centre): the goal was in fact served.</summary>
		public const string ServedOwn = "lost_served_own";

		/// <summary>The field is parked (an MCV lease stall, a refused site): the planner's own park.</summary>
		public const string Parked = "lost_parked";

		/// <summary>The crawl route to the field kept losing links and is parked (crawl safety S3).</summary>
		public const string CrawlParked = "lost_crawl_parked";

		/// <summary>An outranking ally's broadcast claim takes the field (TC-2c).</summary>
		public const string TakenAlly = "lost_taken_ally";

		/// <summary>The loop noted no drop of this field in this plan (it was never scored for another reason).</summary>
		public const string NotScored = "lost_not_scored";

		/// <summary>The cause of the "taken" branch (ExpansionPlannerBotModule.FieldTaken): a zero value is a depleted field, anything else an own refinery.</summary>
		public static string OfTaken(int value) => value <= 0 ? Depleted : ServedOwn;

		/// <summary>The cause to log for <paramref name="goalField"/> at <paramref name="tick"/>: the noted one when the note is for this field and this plan, else <see cref="NotScored"/>.</summary>
		public static string Resolve(int notedField, int notedTick, string notedCause, int goalField, int tick) =>
			notedCause != null && notedField == goalField && notedTick == tick ? notedCause : NotScored;
	}
}
