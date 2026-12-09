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
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// ARMY-BLOB-01 F1e E1 (row tl_contest_target; pending/ARMY_BLOB_01_F1E_DESIGN_01.md b04bfea8, Fable PASS C1, N1, N3; S12 E1 delta): the team leader consumes the published
	/// contest targets as a pick tier, re-checked on its own numbers, and issues nothing of its own.
	/// </summary>
	[TestFixture]
	public sealed class ArmyBlob01eE1Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		const string Bots = "mods/CA/Traits/BotModules/";
		const int Line = 1220;
		const int Fresh = 500;

		static BotContestTarget Target(int field, int tick, int enemy, params CPos[] cells) =>
			new(field, cells.Length > 0 ? cells[0] : new CPos(0, 0), new List<CPos>(cells), enemy, 3240, Line, tick);

		static TeamLeadContest.Pick Choose(IReadOnlyList<BotContestTarget> targets, int now, long own, long observed = 0, bool homeDefence = false, bool allIn = false, int line = Line) =>
			TeamLeadContest.Choose(targets, now, Fresh, new CPos(10, 10), own, _ => observed, line, homeDefence, allIn);

		[Test]
		public void APublishedTargetTheSeatOutmatchesIsTakenAtItsNearestObservedCell()
		{
			// S12 E1 (1) publish, (3) a free force, (4) the exact target is evaluated: the playtest case, field 7 at t=6500, enemy 2000, line 1220.
			var targets = new[] { Target(7, 6500, 2000, new CPos(40, 40), new CPos(30, 30), new CPos(50, 12)) };
			var pick = Choose(targets, 6600, own: 6000);
			Assert.That(pick.IsTaken, Is.True);
			Assert.That(pick.Index, Is.EqualTo(0));
			Assert.That(pick.Cell, Is.EqualTo(new CPos(30, 30)), "the observed enemy cell nearest the leader's home");
			Assert.That(pick.Enemy, Is.EqualTo(2000));
			Assert.That(EngageQuote.Needed(pick.Enemy, pick.Line), Is.EqualTo(2440));
		}

		[Test]
		public void TheGateUsesTheSeatsOwnReadyBlobNotThePlannersWholeArmy()
		{
			// Fable C1 / S11 R11: the planner counted 3240 (whole army); a ready blob of 2000 is below 1.22 x 2000 and skips the tier.
			var targets = new[] { Target(7, 6500, 2000, new CPos(30, 30)) };
			Assert.That(Choose(targets, 6600, own: 2000).Reason, Is.EqualTo(TeamLeadContest.BelowLine));
			Assert.That(Choose(targets, 6600, own: 2439).Reason, Is.EqualTo(TeamLeadContest.BelowLine), "one below the line");
			Assert.That(Choose(targets, 6600, own: 2440).Reason, Is.EqualTo(TeamLeadContest.Taken), "at the line it engages");
			Assert.That(Choose(targets, 6600, own: 0).Reason, Is.EqualTo(TeamLeadContest.NoOwn), "no order and no ready blob: nothing to judge (the old committed-value bug)");
		}

		[Test]
		public void TheEnemyIsTheLargerOfWhatTheSeatSeesThereAndWhatThePlannerObserved()
		{
			var targets = new[] { Target(7, 6500, 2000, new CPos(30, 30)) };
			var pick = Choose(targets, 6600, own: 4000, observed: 3500);
			Assert.That(pick.Enemy, Is.EqualTo(3500), "a stronger army seen at the field now counts");
			Assert.That(pick.Reason, Is.EqualTo(TeamLeadContest.BelowLine), "4000 < 1.22 x 3500");
			Assert.That(Choose(targets, 6600, own: 4000, observed: 1000).Enemy, Is.EqualTo(2000), "never a sum, never below the planner's observed strength");
		}

		[Test]
		public void AStaleOrSupersededOrUnsafeTargetIssuesNoOrder()
		{
			// S12 E1 (6).
			Assert.That(Choose(new[] { Target(7, 6000, 2000, new CPos(30, 30)) }, 6600, own: 9000).Reason, Is.EqualTo(TeamLeadContest.Stale), "600 ticks old > 500");
			Assert.That(Choose(new[] { Target(7, 6700, 2000, new CPos(30, 30)) }, 6600, own: 9000).Reason, Is.EqualTo(TeamLeadContest.Stale), "never from the future");
			Assert.That(Choose(new[] { Target(7, 6500, 2000) }, 6600, own: 9000).Reason, Is.EqualTo(TeamLeadContest.Stale), "no observed enemy cell: nothing to target");
			Assert.That(Choose(Array.Empty<BotContestTarget>(), 6600, own: 9000).Reason, Is.EqualTo(TeamLeadContest.NoTargets), "the field was withdrawn (yield): the planner publishes nothing");

			// Superseded: the same field has a newer verdict; the older entry is never chosen even when another field's entry is older still.
			var superseded = new[] { Target(7, 6550, 2000, new CPos(30, 30)), Target(7, 6580, 9000, new CPos(31, 31)), Target(4, 6500, 1000, new CPos(12, 12)) };
			var pick = Choose(superseded, 6600, own: 9000);
			Assert.That(pick.Index, Is.EqualTo(1), "the newest verdict for field 7");
			Assert.That(pick.Reason, Is.EqualTo(TeamLeadContest.BelowLine), "and on it the seat is below the line: no order");
			Assert.That(TeamLeadContest.Superseded(superseded, 0), Is.True);
			Assert.That(TeamLeadContest.Superseded(superseded, 1), Is.False);
			Assert.That(TeamLeadContest.Superseded(superseded, 2), Is.False);

			Assert.That(Choose(new[] { Target(7, 6500, 2000, new CPos(30, 30)) }, 6600, own: 9000, line: 0).Reason, Is.EqualTo(TeamLeadContest.NoLine), "a tierless seat has no verdict");
		}

		[Test]
		public void ActiveHomeDefenceWinsAndAnAllInGoesForTheMainTarget()
		{
			var targets = new[] { Target(7, 6500, 2000, new CPos(30, 30)) };
			Assert.That(Choose(targets, 6600, own: 9000, homeDefence: true).Reason, Is.EqualTo(TeamLeadContest.HomeDefence));
			Assert.That(Choose(targets, 6600, own: 9000, allIn: true).Reason, Is.EqualTo(TeamLeadContest.AllIn));
		}

		[Test]
		public void TheFreshestUsableTargetWinsAcrossFields()
		{
			var targets = new[] { Target(4, 6400, 1000, new CPos(12, 12)), Target(7, 6550, 2000, new CPos(30, 30)), Target(9, 6550, 500, new CPos(90, 90)) };
			Assert.That(TeamLeadContest.Freshest(targets, 6600, Fresh), Is.EqualTo(1), "freshest; a tie keeps the planner's order");
			Assert.That(TeamLeadContest.Fresh(6100, 6600, 500), Is.True);
			Assert.That(TeamLeadContest.Fresh(6099, 6600, 500), Is.False);
		}

		[Test]
		public void TheTierSitsAfterTheFocusAndBeforeThePlainPickInBothPickPaths()
		{
			var lead = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var pick = lead[lead.IndexOf("bool TeamLeadPickTarget(WPos from, int now, out WPos target, out uint actorId)", StringComparison.Ordinal)..];
			var focus = pick.IndexOf("if (TeamLeadFocusTarget(from, now, out target, out actorId))", StringComparison.Ordinal);
			var contest = pick.IndexOf("if (TeamLeadContestPick(from, now, out target, out actorId))\n\t\t\t\treturn true;", StringComparison.Ordinal);
			var plain = pick.IndexOf("var mainTarget = EffectiveMainTarget();", StringComparison.Ordinal);
			Assert.That(focus, Is.GreaterThan(0));
			Assert.That(contest, Is.GreaterThan(focus));
			Assert.That(plain, Is.GreaterThan(contest));

			// CONSOLIDATE-02 Q6 path (TargetPick order Focus, Visible, Frozen, Hunt): the tier opens the Visible case, so it still comes after Focus.
			var main = Source(Bots + "SquadManagerBotModuleCA.TargetPick.cs");
			Assert.That(main, Does.Contain("case TargetTier.Visible:\n\t\t\t\t\t{\n\t\t\t\t\t\t// ARMY-BLOB-01 F1e E1 (tl_contest_target): after the focus tier, a published contest target the seat outmatches on its own numbers comes first.\n"
				+ "\t\t\t\t\t\tif (TeamLeadContestPick(from, now, out picked, out pickedId))\n\t\t\t\t\t\t\treturn true;\n"));
			Assert.That(TargetPick.Order(TargetPurpose.Main)[0], Is.EqualTo(TargetTier.Focus));
			Assert.That(TargetPick.Order(TargetPurpose.Main)[1], Is.EqualTo(TargetTier.Visible));
		}

		[Test]
		public void TheGateJudgesTheReadyBlobAtPublishAndTheCommittedValueAtPromotion()
		{
			// Fable C1: no order exists at publish, so the gate reads the ready blob; the rally promotion has an order and reads what it committed. Every other pick skips the tier.
			var lead = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(lead, Does.Contain("teamLeadContestOwn = why == TeamLeadCA.PublishWhy.Ready ? readyBlob.Value : -1;\n\t\t\tvar picked = TeamLeadPickOrderTarget(home, now, out var target, out var targetId);"));
			Assert.That(lead, Does.Contain("teamLeadContestOwn = -1;\n\t\t\tteamLeadAllInPicking = false;"));
			Assert.That(lead, Does.Contain("teamLeadContestOwn = order.AllIn ? -1 : value;\n\t\t\tif (!TeamLeadPickOrderTarget(AggTeamHomePos(), now, out var target, out var targetId))"),
				"an all-in rally order skips the tier (Fable F1: TeamLeadPromoteRally does not set teamLeadAllInPicking)");
			Assert.That(Regex.Matches(lead, Regex.Escape("teamLeadContestOwn = value;")).Count, Is.EqualTo(0), "no unguarded promotion own value");
			Assert.That(lead, Does.Contain("}\n\n\t\t\tteamLeadContestOwn = -1;\n\t\t\tteamLeadTeam?.NoteTarget(target, now);"));

			var contest = Source(Bots + "SquadManagerBotModuleCA.ContestTarget.cs");
			Assert.That(contest, Does.Contain("long teamLeadContestOwn = -1;"));
			Assert.That(contest, Does.Contain("if (!TeamLeadContestTargetOn || teamLeadContestOwn < 0)\n\t\t\t\treturn false;"), "the engaged retarget and other picks skip the tier");
		}

		[Test]
		public void TheConsumerIssuesNothingItselfAndStaysFogHonest()
		{
			// S12 E1 (5): a taken target goes through the existing order path (TeamLeadPickOrderTarget -> the F1a blocking check -> TeamLeadIssue: gather, UBA leases, bars).
			var contest = Source(Bots + "SquadManagerBotModuleCA.ContestTarget.cs");
			foreach (var issuing in new[] { "QueueOrder", "IssueOrder", "TeamLeadIssue(", "TryClaim", "new Order(" })
				Assert.That(contest, Does.Not.Contain(issuing), issuing);

			var all = string.Empty;
			foreach (var f in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "source", Bots), "SquadManagerBotModuleCA*.cs"))
				all += File.ReadAllText(f).Replace("\r\n", "\n");
			Assert.That(Regex.Matches(all, Regex.Escape("TeamLeadContestPick(")).Count, Is.EqualTo(3), "the definition and the two pick paths");

			Assert.That(contest, Does.Contain("if (a.IsDead || !a.IsInWorld || !a.CanBeViewedByPlayer(Player) || a.Owner == null || Player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy)"),
				"an actor is taken only when viewable now, visibility before the owner");
			Assert.That(contest, Does.Contain("var homeDefence = StalemateUrgency?.StalemateHomeThreat == true;"), "active home defence wins");
			Assert.That(contest, Does.Contain("cell => TeamLeadObservedEnemyAt(World.Map.CenterOfCell(cell)), line, homeDefence, teamLeadAllInPicking);"), "the F1d fog-honest reading, the shared line");
			Assert.That(contest, Does.Contain("var line = TeamLeadEngageLinePermille();"), "the one knob army.engage_line_permille (S11)");
		}

		[Test]
		public void E1IsOffInCodeArmedInTheSixGenericBlocksAndRegistered()
		{
			Assert.That(AblationIds.TeamLeadContestTarget, Is.EqualTo("tl_contest_target"));
			Assert.That(Source(Bots + "SquadManagerBotModuleCAInfo.ArmyBlob.cs"), Does.Contain("public readonly bool TeamLeadContestTarget = false;"));
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tTeamLeadContestTarget: true\n").Count, Is.EqualTo(6), "armed in the six generic blocks, not in classic");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.ContestTarget.cs"),
				Does.Contain("internal bool TeamLeadContestTargetOn => TeamLeadOn && Info.TeamLeadContestTarget && !ablateTlContestTarget.Off(Player, AblationIds.TeamLeadContestTarget);"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  tl_contest_target: capability "));
			Assert.That(switches, Does.Contain("\n  tl_contest_target:                 # ARMY-BLOB-01 F1e E1."));
			Assert.That(switches, Does.Contain("\n    SquadManagerBotModuleCA:\n      TeamLeadContestTarget: true\n"));
		}
	}
}
