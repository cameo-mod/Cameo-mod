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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class RaidLaunch01Test
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		static int Count(string text, string part)
		{
			var count = 0;
			for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
				count++;

			return count;
		}

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
			var end = text.IndexOf(to, start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), to);
			return text[start..end];
		}

		[TestCase(249, 2, false)]
		[TestCase(250, 1, false)]
		[TestCase(250, 2, true)]
		[TestCase(3000, 5, true)]
		public void SmallGroupLeavesAfterTheShortWait(int waited, int units, bool leaves)
		{
			Assert.That(RaidLaunchCA.Quick(waited, units, RaidLaunchCA.QuickTicksPrior, RaidLaunchCA.QuickMinPrior), Is.EqualTo(leaves));
		}

		[TestCase(0, 0, true)]
		[TestCase(12, 0, true)]
		[TestCase(-8, 8, true)]
		[TestCase(9, 9, false)]
		[TestCase(0, -13, false)]
		public void PlanIsKeptWhileTheTargetMovesLittle(int dx, int dy, bool same)
		{
			Assert.That(RaidLaunchCA.SameGoal(dx, dy, RaidLaunchCA.DriftPrior), Is.EqualTo(same));
			Assert.That(RaidLaunchCA.SameGoal(int.MaxValue, int.MaxValue, RaidLaunchCA.DriftMax), Is.False);
		}

		[Test]
		public void EdgeRouteIsLeftOncePerStrikePlan()
		{
			Assert.That(RaidLaunchCA.MayLeaveEdge(true, true, false, 3, 8), Is.True);
			Assert.That(RaidLaunchCA.MayLeaveEdge(false, true, false, 3, 8), Is.False, "switch off");
			Assert.That(RaidLaunchCA.MayLeaveEdge(true, false, false, 3, 8), Is.False, "the way home keeps its route");
			Assert.That(RaidLaunchCA.MayLeaveEdge(true, true, true, 3, 8), Is.False, "once per plan");
			Assert.That(RaidLaunchCA.MayLeaveEdge(true, true, false, 8, 8), Is.False, "no edge points left: the straight leg failed");
			Assert.That(RaidLaunchCA.MayLeaveEdge(true, true, false, 0, 0), Is.False, "no edge route at all");
			Assert.That(RaidLaunchCA.Late(600, RaidLaunchCA.PlanTicksPrior), Is.False);
			Assert.That(RaidLaunchCA.Late(601, RaidLaunchCA.PlanTicksPrior), Is.True);
		}

		[Test]
		public void PriorsLieInsideTheirBounds()
		{
			foreach (var (prior, min, max) in new[]
			{
				(RaidLaunchCA.QuickMinPrior, RaidLaunchCA.QuickMinMin, RaidLaunchCA.QuickMinMax),
				(RaidLaunchCA.QuickTicksPrior, RaidLaunchCA.QuickTicksMin, RaidLaunchCA.QuickTicksMax),
				(RaidLaunchCA.HoldPrior, RaidLaunchCA.HoldMin, RaidLaunchCA.HoldMax),
				(RaidLaunchCA.DriftPrior, RaidLaunchCA.DriftMin, RaidLaunchCA.DriftMax),
				(RaidLaunchCA.PlanTicksPrior, RaidLaunchCA.PlanTicksMin, RaidLaunchCA.PlanTicksMax),
			})
				Assert.That(prior, Is.InRange(min, max));

			Assert.That(RaidLaunchCA.QuickMinMin, Is.GreaterThanOrEqualTo(2), "a raid is never one unit");
			Assert.That(RaidLaunchCA.QuickTicksMin, Is.GreaterThanOrEqualTo(75), "not below the placement delay");
		}

		[Test]
		public void FormingAsksTheQuickRuleAfterTheHomeLoan()
		{
			var play = RepoFile(Bots + "SquadManagerBotModuleCA.SneakRaids.cs");
			var forming = Section(play, "void RaidTick(", "var leader = Leader();");
			var loan = forming.IndexOf("if (LendToHome(now, ctx))", StringComparison.Ordinal);
			var quick = forming.IndexOf("var quick = !ready && QuickLaunch(now, ids.Count);", StringComparison.Ordinal);
			Assert.That(loan, Is.GreaterThanOrEqualTo(0));
			Assert.That(quick, Is.GreaterThan(loan), "units lent to the home defence never count as a quick group");
			Assert.That(forming, Does.Contain("if (!ready && (!quick || (planned.Count == 0 && UnderCap(Math.Max(0, budget - before)))))"),
				"no new member while a route plan is in work: a new leader would start the plan again");
			Assert.That(Count(forming, "GrowInsteadOfEnd(full)"), Is.EqualTo(2), "a small group without a target grows, on both launch paths");
			Assert.That(forming, Does.Contain("if (!site.HasValue && sharedTried.Count == 0 && GrowInsteadOfEnd(full))\n\t\t\t\t\t\t\t\t\t\treturn;"));
			Assert.That(Count(forming, "FormHoldTicks"), Is.EqualTo(2));
			Assert.That(Count(play, "QuickLaunch("), Is.EqualTo(2));
		}

		[Test]
		public void RouteKeepsItsPlanAndLeavesTheEdge()
		{
			var route = RepoFile(Bots + "SquadManagerBotModuleCA.SneakRaidSharedRoute.cs");
			var find = Section(route, "SafeRouteCA.Result FindSharedRaidRoute(", "var result = FindSharedRaidRoute(");
			Assert.That(find, Does.Contain("if (planned.Count == 0 || !SamePlan(key) || (leader.Location - planned[0]).LengthSquared > 49)").And.Not.Contain("planKey != key"));
			Assert.That(Count(find, "BeginPlanClock(now);"), Is.EqualTo(1));
			Assert.That(Count(find, "LeaveEdgeWhenLate(now, approach);"), Is.EqualTo(1));
			Assert.That(Count(find, "if (!final && LeaveEdge(approach))"), Is.EqualTo(1));
			Assert.That(route, Does.Contain(".Int(\"via\", via).Int(\"ring\", corridor.Count).Bool(\"cut\", planCut)"));

			var rules = RepoFile(Bots + "SquadManagerBotModuleCA.RaidLaunch01.cs");
			Assert.That(rules, Does.Not.Contain("planKey.Reach"), "only the last leg reads the reach, with the current value");
			Assert.That(rules, Does.Contain("if (full || !m.RaidLaunchOn || quickOffAt == startTick)").And.Contain("if (!m.RaidLaunchOn || quickOffAt == startTick || !RaidLaunchCA.Quick("));
			Assert.That(Count(rules, "via = corridor.Count;"), Is.EqualTo(2), "leaving the edge only skips edge points; the cell test of a leg is not touched");
		}

		[Test]
		public void OffInCodeOnInTheSixGenericBots()
		{
			var rules = RepoFile(Bots + "SquadManagerBotModuleCA.RaidLaunch01.cs");
			Assert.That(rules, Does.Contain("public readonly bool RaidLaunchQuick = false;"));
			Assert.That(rules, Does.Contain("bool RaidLaunchOn => Info.RaidLaunchQuick && MoreRaidsOn && !ablateRaidLaunch.Off(Player, AblationIds.RaidLaunch);"));

			var ai = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(Count(ai, "RaidLaunchQuick: true\n"), Is.EqualTo(6));
			Assert.That(Count(ai, "RaidLaunchQuick:"), Is.EqualTo(6));
			Assert.That(Count(ai, "RaidLendHome: true\n\t\tRaidLaunchQuick: true\n"), Is.EqualTo(6));
		}

		[Test]
		public void EveryLimitHasALearnableRow()
		{
			var rows = RepoFile("tools/ai/learnables.yaml");
			foreach (var knob in new[] { RaidLaunchCA.QuickMinKnob, RaidLaunchCA.QuickTicksKnob, RaidLaunchCA.HoldKnob, RaidLaunchCA.DriftKnob, RaidLaunchCA.PlanTicksKnob })
				Assert.That(Count(rows, "        knob: " + knob + "\n"), Is.EqualTo(1), knob);

			Assert.That(Count(rows, "        switch: raid_launch_01\n"), Is.EqualTo(5));
		}
	}
}
