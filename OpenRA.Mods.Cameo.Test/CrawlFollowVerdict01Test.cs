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
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// FIELD-ORDER S2b step A (Orchestrator 12-23): the DEV row crawl_follow_verdict beside every crawl_refinery_follow row. Logging only; the pins hold the call, the patch lookup and the fields.
	[TestFixture]
	public sealed class CrawlFollowVerdict01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheVerdictRowFollowsEveryFollowRowAndReadsOnly()
		{
			var follow = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlRefineryFollow.cs");
			Assert.That(follow, Does.Contain("#if CAMEO_DEV_LOGGING\nusing"), "the whole file is DEV only");
			Assert.That(follow, Does.Contain("decisionHub.Decisions.Commit(CrawlRefineryFollow.Line(Seat, tick, ModuleId, slot, refinery.Info?.Name, state, blocker, detail));\n\t\t\t\tdecisionHub.Decisions.Commit(FollowVerdictLine(slot, tick, queued, producing, noCash, valueCap, lanesFull, busyItem, earlierStage, bank));"));
			Assert.That(Regex.Matches(follow, Regex.Escape("FollowVerdictLine(")).Count, Is.EqualTo(2), "the definition and one call");

			var start = follow.IndexOf("BotDecisionLine FollowVerdictLine(", StringComparison.Ordinal);
			var body = follow.Substring(start, follow.IndexOf("\n\t\t}\n", start, StringComparison.Ordinal) - start);
			Assert.That(body, Does.Contain("var patch = RefDemandZones ? ResourceFieldIdForAnchor(nearest) : slot.Field;"), "the same patch lookup as FollowClaimDetail (REFINERY-FIRST-01 B4)");
			Assert.That(body, Does.Contain(".Str(\"decision\", \"crawl_follow_verdict\")"));
			foreach (var field in new[] { "patch", "anchors", "demand", "out_of_radius", "unreachable", "zone_cap", "allied", "in_order", "no_site", "zone", "zone_in_radius", "zone_reachable", "frontier_touch", "yard_radius", "standing", "cap", "wanted", "claimable", "queued", "producing", "no_cash", "value_cap", "lanes_full" })
				Assert.That(body, Does.Contain(".Int(\"" + field + "\", "), field);

			Assert.That(body, Does.Contain(".Long(\"yard_dist_sq\", ").And.Contain(".Long(\"bank\", bank)").And.Contain(".Str(\"busy_item\", busyItem ?? \"\")").And.Contain(".Str(\"earlier_stage\", earlierStage ?? \"\")"));
			Assert.That(body, Does.Not.Contain("QueueOrder(").And.Not.Contain(" = true;").And.Not.Contain(".Add(").And.Not.Contain(".Remove("), "the row writes no planner state");
		}
	}
}
