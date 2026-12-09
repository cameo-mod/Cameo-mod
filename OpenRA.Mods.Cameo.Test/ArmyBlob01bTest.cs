#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>ARMY-BLOB-01 F1b (row tl_push_progress): the order rally is never inside the own base; a pushed blob that stops advancing is re-planned.</summary>
	[TestFixture]
	public sealed class ArmyBlob01bTest
	{
		static WPos Cell(int x, int y) => new(x * 1024 + 512, y * 1024 + 512, 0);

		static readonly WPos[] Base = { Cell(0, 0) };

		[Test]
		public void ARallyInsideTheBaseMovesTowardTheTargetUntilItIsClear()
		{
			Assert.That(TeamLeadPush.InBase(Cell(10, 0), Base, 10), Is.True);
			Assert.That(TeamLeadPush.InBase(Cell(11, 0), Base, 10), Is.False);

			Assert.That(TeamLeadPush.RallyOutOfBase(Cell(2, 0), Cell(40, 0), Base, 10, 50), Is.EqualTo(Cell(11, 0)), "the first point clear of the base");
			Assert.That(TeamLeadPush.RallyOutOfBase(Cell(20, 0), Cell(40, 0), Base, 10, 50), Is.EqualTo(Cell(20, 0)), "already clear: unchanged");
			Assert.That(TeamLeadPush.RallyOutOfBase(Cell(2, 0), Cell(8, 0), Base, 10, 50), Is.EqualTo(Cell(2, 0)), "a target inside the base is a defence: unchanged");
			Assert.That(TeamLeadPush.RallyOutOfBase(Cell(2, 0), Cell(16, 0), Base, 10, 50), Is.EqualTo(Cell(9, 0)), "never past the cap: half way");
			Assert.That(TeamLeadPush.RallyOutOfBase(Cell(2, 0), Cell(40, 0), Array.Empty<WPos>(), 10, 50), Is.EqualTo(Cell(2, 0)), "no allied building: no base");
		}

		[Test]
		public void ProgressIsANewBestByTheStepOrAFightAndARetargetRestartsTheTrack()
		{
			var order = new TeamLeadOrder(1, "a", Cell(0, 0), Cell(50, 0), 0, 0);
			Assert.That(TeamLeadPush.Note(order, 20000, false, 100, 3), Is.True, "the first report starts the track");
			Assert.That(order.PushProgressTick, Is.EqualTo(100));

			Assert.That(TeamLeadPush.Note(order, 18000, false, 200, 3), Is.False, "less than 3 cells closer");
			Assert.That(order.PushProgressTick, Is.EqualTo(100));
			Assert.That(TeamLeadPush.Note(order, 18000, true, 250, 3), Is.True, "a fight counts");
			Assert.That(order.PushBestDist, Is.EqualTo(20000), "a fight does not move the best");
			Assert.That(TeamLeadPush.Note(order, 20000 - 3 * 1024, false, 300, 3), Is.True, "3 cells closer");
			Assert.That(order.PushBestDist, Is.EqualTo(20000 - 3 * 1024));

			order.Retarget(Cell(10, 10), 5);
			Assert.That(TeamLeadPush.Note(order, 99999, false, 400, 3), Is.True, "a new target starts a new track");
			Assert.That(order.PushBestDist, Is.EqualTo(99999));
			Assert.That(order.PushProgressTick, Is.EqualTo(400));
		}

		[Test]
		public void AStallIsNoProgressForTheWholeWindowFromThePushOrTheLastProgress()
		{
			Assert.That(TeamLeadPush.Stalled(1601, 100, -1, 1500), Is.True, "nothing reported: counted from the push");
			Assert.That(TeamLeadPush.Stalled(1600, 100, -1, 1500), Is.False);
			Assert.That(TeamLeadPush.Stalled(2000, 100, 600, 1500), Is.False, "progress restarts the window");
			Assert.That(TeamLeadPush.Stalled(9000, -1, -1, 1500), Is.False, "not pushed");
			Assert.That(TeamLeadPush.Stalled(9000, 100, -1, 0), Is.False, "0 = never");
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Bots = "mods/CA/Traits/BotModules/";

		[Test]
		public void F1bIsOffInCodeArmedInTheSixGenericBlocksAndWired()
		{
			Assert.That(AblationIds.TeamLeadPushProgress, Is.EqualTo("tl_push_progress"));
			var info = Source(Bots + "SquadManagerBotModuleCAInfo.ArmyBlob.cs");
			Assert.That(info, Does.Contain("public readonly bool TeamLeadPushProgress = false;"));
			Assert.That(info, Does.Contain("public readonly int TeamLeadPushStallTicks = 1500;"));
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tTeamLeadPushProgress: true\n").Count, Is.EqualTo(6), "armed in the six generic blocks, not in classic");

			var blob = Source(Bots + "SquadManagerBotModuleCA.ArmyBlob.cs");
			Assert.That(blob, Does.Contain("internal bool TeamLeadPushProgressOn => TeamLeadOn && Info.TeamLeadPushProgress && !ablateTlPushProgress.Off(Player, AblationIds.TeamLeadPushProgress);"));
			Assert.That(blob, Does.Contain("&& !a.Info.HasTraitInfo<LineBuildInfo>())"), "walls are not the base");
			Assert.That(blob, Does.Contain("PathExistsForLocomotor(mobile.Locomotor, sample.Location, cell))\n\t\t\t\treturn rally;"), "no reachable cell = the old rally");
			Assert.That(blob, Does.Contain("var mobile = sample?.TraitOrDefault<Mobile>();\n\t\t\t// Code Monkey FIX (F1b 2d59e4487): no ground sample = the moved point cannot be checked; an unchecked point is never the rally.\n" +
				"\t\t\tif (mobile == null)\n\t\t\t\treturn rally;\n"), "no ground sample = the old rally");
			Assert.That(blob, Does.Contain("moved = map.CenterOfCell(cell);\n\t\t\tTlPushLog(\"rally_out_of_base\""), "only a checked cell is the moved rally");

			var lead = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(lead, Does.Contain("if (TeamLeadPushProgressOn)\n\t\t\t\trally = TeamLeadRallyOutOfBase(rally, target);\n\t\t\tvar order = teamLeadTeam.Issue(teamLeadKey, rally, target, targetActorId, now);"),
				"after the mid rally, before the order is issued");

			var pipe = Source(Bots + "SquadManagerBotModuleCA.Pipeline02.cs");
			Assert.That(pipe, Does.Contain("if (TeamLeadPushProgressOn)\n\t\t\t\tTeamLeadNotePushProgress(s, order, state is GroundUnitsAttackState);"));
			Assert.That(pipe, Does.Contain("ArmyCloseOrder(order, now, reason);\n\t\t\t// ARMY-BLOB-01 F1b (tl_push_progress): a blob that neither advanced nor fought in the stall window is re-planned (the leader publishes the next order).\n\t\t\telse if (TeamLeadPushStalled(order, now))\n\t\t\t\tArmyCloseOrder(order, now, \"done_stalled\");"));
		}

		static int Count(string text, string what) => Regex.Matches(text, Regex.Escape(what)).Count;

		[Test]
		public void ThePathQueryOfTheRallyRunsOnlyWhenAnOrderIsIssuedNeverPerTick()
		{
			// Perf gate (Orchestrator/Code Monkey on F1b): PathExistsForLocomotor is reached only from TeamLeadIssue, and an issue needs no open order.
			var blob = Source(Bots + "SquadManagerBotModuleCA.ArmyBlob.cs");
			Assert.That(Count(blob, "PathExistsForLocomotor("), Is.EqualTo(1), "one path query in the F1 partial");
			var rally = blob.Substring(blob.IndexOf("WPos TeamLeadRallyOutOfBase(WPos rally, WPos target)", StringComparison.Ordinal));
			rally = rally.Substring(0, rally.IndexOf("void TeamLeadNotePushProgress(", StringComparison.Ordinal));
			var query = rally.IndexOf("PathExistsForLocomotor(", StringComparison.Ordinal);
			Assert.That(query, Is.GreaterThan(0), "the query is inside TeamLeadRallyOutOfBase");
			Assert.That(rally.IndexOf("if (moved == rally)\n\t\t\t\treturn rally;", StringComparison.Ordinal), Is.InRange(0, query), "a rally already out of the base never queries");
			Assert.That(rally.IndexOf("if (mobile == null)\n\t\t\t\treturn rally;", StringComparison.Ordinal), Is.InRange(0, query), "no ground sample never queries");

			// The one caller of the rally move, over every SquadManager partial: TeamLeadIssue, right before the order is created.
			var all = string.Join("\n", Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "source", Bots), "SquadManagerBotModuleCA*.cs")
				.OrderBy(f => f, StringComparer.Ordinal).Select(f => File.ReadAllText(f).Replace("\r\n", "\n")));
			Assert.That(Count(all, "TeamLeadRallyOutOfBase("), Is.EqualTo(2), "the definition and one call");
			var issue = all.Substring(all.IndexOf("TeamLeadOrder TeamLeadIssue(WPos from, WPos target, uint targetActorId, int now)", StringComparison.Ordinal));
			issue = issue.Substring(0, issue.IndexOf("\n\t\t}\n", StringComparison.Ordinal));
			Assert.That(issue, Does.Contain("rally = TeamLeadRallyOutOfBase(rally, target);\n\t\t\tvar order = teamLeadTeam.Issue(teamLeadKey, rally, target, targetActorId, now);"));

			// TeamLeadIssue has two callers, both gated on no open order: the leader's publish (team check cadence) and the leader squad's try-issue.
			Assert.That(Count(all, "TeamLeadIssue("), Is.EqualTo(3), "the definition and two calls");
			var publish = all.Substring(all.IndexOf("void TeamLeadPublish(TeamLeadTeam team, int now)", StringComparison.Ordinal));
			Assert.That(publish.IndexOf("if (now < initialAttackDelay || TeamLeadOpenOrder() != null)", StringComparison.Ordinal),
				Is.InRange(0, publish.IndexOf("var order = TeamLeadIssue(home, target, targetId, now);", StringComparison.Ordinal)), "publish issues only with no open order");
			Assert.That(all, Does.Contain("if (order == null && teamLeadIsLeader && !goesOn)\n\t\t\t\torder = TeamLeadTryIssue(s, now);"), "try-issue only with no open order");
			Assert.That(Count(all, "TeamLeadTryIssue("), Is.EqualTo(2), "the definition and that one call");
		}
	}
}
