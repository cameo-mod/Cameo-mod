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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S1 (section 7, the "lost" split; log only). The pure cause rules, and source pins: every branch of the scoring loop that drops a field notes its cause,
	// the row is written only on a "lost" verdict, and nothing of it decides anything.
	[TestFixture]
	public sealed class CrawlLostCauseTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		[Test]
		public void ATakenFieldWithNoValueIsDepletedElseServedByAnOwnRefinery()
		{
			Assert.That(CrawlLostCause.OfTaken(0), Is.EqualTo(CrawlLostCause.Depleted));
			Assert.That(CrawlLostCause.OfTaken(-3), Is.EqualTo(CrawlLostCause.Depleted));
			Assert.That(CrawlLostCause.OfTaken(1), Is.EqualTo(CrawlLostCause.ServedOwn));
		}

		[Test]
		public void TheNoteCountsOnlyForTheSameFieldAndTheSamePlan()
		{
			Assert.That(CrawlLostCause.Resolve(4, 1000, CrawlLostCause.Parked, 4, 1000), Is.EqualTo(CrawlLostCause.Parked));
			Assert.That(CrawlLostCause.Resolve(5, 1000, CrawlLostCause.Parked, 4, 1000), Is.EqualTo(CrawlLostCause.NotScored), "another field's note");
			Assert.That(CrawlLostCause.Resolve(4, 750, CrawlLostCause.Parked, 4, 1000), Is.EqualTo(CrawlLostCause.NotScored), "an older plan's note");
			Assert.That(CrawlLostCause.Resolve(4, 1000, null, 4, 1000), Is.EqualTo(CrawlLostCause.NotScored), "no note");
		}

		[Test]
		public void TheCauseNamesAreDistinct()
		{
			var names = new[]
			{
				CrawlLostCause.Depleted, CrawlLostCause.ServedOwn, CrawlLostCause.Parked, CrawlLostCause.CrawlParked, CrawlLostCause.TakenAlly, CrawlLostCause.NotScored,
			};

			Assert.That(names, Is.Unique);
			foreach (var name in names)
				Assert.That(name, Does.StartWith("lost_"));
		}

		[Test]
		public void EveryDropOfTheScoringLoopNotesItsCause()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			var loop = Section(planner, "for (var i = 0; i < resourceMap.GetIndicesLength(); i++)", "SlowCallMark(SlowMarkFields);");
			Assert.That(loop, Does.Contain("if (!FieldPresent(field != null, field?.ResourceCellsCount ?? 0, initialCells.ContainsKey(i)))\n\t\t\t\t{\n\t\t\t\t\tNoteCrawlGoalDrop(i, CrawlLostCause.Depleted);\n\t\t\t\t\tHoldCrawlGoalDrop(i, CrawlLostCause.Depleted);\n\t\t\t\t\tcontinue;"));
			Assert.That(loop, Does.Contain("owned += value > 0 ? 1 : 0;\n\t\t\t\t\tNoteCrawlGoalDrop(i, CrawlLostCause.OfTaken(value));\n\t\t\t\t\tHoldCrawlGoalDrop(i, CrawlLostCause.OfTaken(value));\n\t\t\t\t\tcontinue;"));
			Assert.That(loop, Does.Contain("world.WorldTick < until)\n\t\t\t\t{\n\t\t\t\t\tNoteCrawlGoalDrop(i, CrawlLostCause.Parked);\n\t\t\t\t\tHoldCrawlGoalDrop(i, CrawlLostCause.Parked);\n\t\t\t\t\tcontinue;"));
			Assert.That(loop, Does.Contain("world.WorldTick < lossUntil)\n\t\t\t\t{\n\t\t\t\t\tNoteCrawlGoalDrop(i, CrawlLostCause.CrawlParked);\n\t\t\t\t\tHoldCrawlGoalDrop(i, CrawlLostCause.CrawlParked);\n\t\t\t\t\tcontinue;"));
			Assert.That(loop, Does.Contain("NoteCrawlGoalAllyYield(i, center, allyClaims);\n\t\t\t\tif (YieldToAllyClaim(allyClaims, world.Map.CenterOfCell(center), player.ClientIndex, Info.AllyClaimRadiusCells))"),
				"the ally note sits in front of the yield it mirrors");

			// Five drops, five notes: a new `continue` in the loop needs its own cause.
			Assert.That(loop.Split(new[] { "continue;" }, StringSplitOptions.None).Length - 1, Is.EqualTo(5));
			Assert.That(loop.Split(new[] { "NoteCrawlGoal" }, StringSplitOptions.None).Length - 1, Is.EqualTo(5));
		}

		[Test]
		public void TheRowFollowsALostReleaseOnlyAndIsDevOnly()
		{
			var goal = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlGoal.cs");
			var keep = Section(goal, "FieldScore? KeepCommittedGoal(", "// The goal is committed at the pick");
			Assert.That(keep, Does.Contain("margin, pick);\n\t\t\tif (verdict == CrawlGoalVerdict.Lost)\n\t\t\t\tRecordCrawlGoalLost(goalIndex);\n\n\t\t\tcrawlCommitIndex = -1;"),
				"after the release row, before the commit is cleared");

			var lost = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlLostCause.cs");
			foreach (var method in new[] { "void NoteCrawlGoalDrop(", "void NoteCrawlGoalAllyYield(", "void RecordCrawlGoalLost(" })
				Assert.That(lost, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\t" + method), method + " compiles away in a release build");

			Assert.That(lost, Does.Contain(".Str(\"decision\", \"crawl_goal_lost\")"));

			// Observation only: the partial writes its own three fields and one log row, nothing else.
			foreach (var forbidden in new[] { "QueueOrder", "parkedUntil[", "crawlCommitIndex =", "Random", "TakeCash", "GiveCash" })
				Assert.That(lost, Does.Not.Contain(forbidden), forbidden);
		}
	}
}
