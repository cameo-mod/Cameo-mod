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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL D7 on the team claim board (row crawl_goal_claim_board): the claim rules the planner relies on, walked on the pure table with string owners, and the wiring pinned as source text.
	[TestFixture]
	public sealed class CrawlGoalBoardTest
	{
		const int Stale = 1500;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Board() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlGoalBoard.cs");

		static readonly string Me = new("me".ToCharArray());
		static readonly string Ally = new("ally".ToCharArray());

		[Test]
		public void TheClaimLapsesByExpiryAndProgressRenewsIt()
		{
			var table = new ClaimTable<string>();
			var key = TeamClaimKeys.CrawlPlan(7);
			Assert.That(table.TryClaim(key, Me, 1000, 1000 + Stale), Is.EqualTo(ClaimOutcome.Taken));
			Assert.That(table.TryClaim(key, Me, 2000, 2000 + Stale), Is.EqualTo(ClaimOutcome.Renewed), "route progress renews");
			Assert.That(table.Holder(key, 3499), Is.SameAs(Me));
			Assert.That(table.Holder(key, 3500), Is.Null, "no progress for the stale lapse: the claim holds nothing (7b)");
			Assert.That(table.TryClaim(key, Ally, 3500, 3500 + Stale), Is.EqualTo(ClaimOutcome.Taken), "an ally may take the lapsed field");
			Assert.That(table.TryClaim(key, Me, 3600, 3600 + Stale), Is.EqualTo(ClaimOutcome.Refused), "my late progress cannot take it back: a lapse is terminal (W1)");
		}

		[Test]
		public void TheFirstClaimantKeepsTheFieldAndAReachedGoalKeepsItsKeyForTheWait()
		{
			var table = new ClaimTable<string>();
			var key = TeamClaimKeys.CrawlPlan(3);
			Assert.That(table.TryClaim(key, Ally, 500, 500 + Stale), Is.EqualTo(ClaimOutcome.Taken));
			Assert.That(table.TryClaim(key, Me, 500, 500 + Stale), Is.EqualTo(ClaimOutcome.Refused), "the same tick goes to the member planned first; the other gives the goal back");

			Assert.That(table.TryClaim(key, Ally, 900, 900 + 300), Is.EqualTo(ClaimOutcome.Renewed), "served-pending: the key stays for the refinery wait");
			Assert.That(table.Holder(key, 1199), Is.SameAs(Ally));
			Assert.That(table.Holder(key, 1200), Is.Null, "the wait is over: the key frees itself");
			Assert.That(table.Release(key, Me), Is.False, "owner-qualified: I cannot release an ally's key");
		}

		[Test]
		public void ADefeatedOwnersKeyIsRemovedByTheNextClaimantOnly()
		{
			var table = new ClaimTable<string>();
			var key = TeamClaimKeys.CrawlPlan(9);
			table.TryClaim(key, Ally, 100, 100 + Stale);
			Assert.That(table.ReleaseWhere(key, Me, owner => owner == Me), Is.False, "the predicate says the holder is not gone");
			Assert.That(table.ReleaseWhere(key, Ally, owner => true), Is.False, "never the excepted owner's own claim");
			Assert.That(table.ReleaseWhere(key, Me, owner => ReferenceEquals(owner, Ally)), Is.True, "a defeated holder's key is removed");
			Assert.That(table.TryClaim(key, Me, 101, 101 + Stale), Is.EqualTo(ClaimOutcome.Taken));
			Assert.That(table.ReleaseWhere("none", Me, owner => true), Is.False, "no claim, nothing removed");
			Assert.That(table.ReleaseWhere(key, Me, null), Is.False, "no predicate");
		}

		[Test]
		public void TwoKeysPerMemberStayInsideTheBound()
		{
			var table = new ClaimTable<string>();
			for (var i = 0; i < 500; i++)
			{
				table.TryClaim(TeamClaimKeys.CrawlPlan(i), Me, 1000 + i, 1000 + i + 40);
				table.TryClaim(TeamClaimKeys.CrawlPlan(i + 1000), Ally, 1000 + i, 1000 + i + 40);
			}

			Assert.That(table.Count, Is.LessThanOrEqualTo(ClaimTable<string>.MaxClaims));
		}

		[Test]
		public void TheWiringIsPinnedAndTheRowIsRegistered()
		{
			var board = Board();
			Assert.That(board, Does.Contain("bool CrawlGoalBoardOn => Info.UseCrawlGoalClaimBoard && CrawlTeamGoalClaimOn && !ablateCrawlGoalBoard.Off(player, AblationIds.CrawlGoalClaimBoard) && TeamClaims() != null;"));
			Assert.That(board, Does.Not.Contain("Random"), "no random draw");
			Assert.That(board, Does.Contain("holder.WinState == WinState.Undefined"), "a defeated holder is as good as none");
			Assert.That(board, Does.Contain("board.ReleaseDefeatedHolder(player, key)"), "and the next claimant removes its key (slice 7 N1)");
			Assert.That(board, Does.Contain("board.LiveCount(tick) == 0"), "a pick with no live claim costs nothing");
			Assert.That(board, Does.Contain("tick + stale"), "every goal claim is short: the learned stale lapse, renewed on progress only");

			// B1: the reached goal keeps its key served-pending BEFORE the new claim.
			var endGoal = board.IndexOf("EndBoardGoal(board, tick);\n\n\t\t\t\tvar outcome = board.TryClaim(", StringComparison.Ordinal);
			Assert.That(endGoal, Is.GreaterThan(0), "the reached goal is ended before the new claim is made");
			Assert.That(board, Does.Contain("RecordCrawlGoalReleased(CrawlGoalHold.TeamTaken);"), "a refused claim gives the goal back as team_taken");

			var team = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlTeamGoalClaim.cs");
			Assert.That(team, Does.Contain("if (CrawlGoalBoardOn)\n\t\t\t\treturn WithoutAllyGoalsOnBoard(TeamClaims(), candidates);"));
			Assert.That(team, Does.Contain("if (CrawlGoalBoardOn)\n\t\t\t\treturn TeamGoalTakenOnBoard(TeamClaims(), goalIndex);"));
			Assert.That(team, Does.Contain("if (CrawlGoalBoardOn)\n\t\t\t{\n\t\t\t\tSyncCrawlGoalOnBoard(TeamClaims());\n\t\t\t\treturn;\n\t\t\t}"));

			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("public readonly bool UseCrawlGoalClaimBoard = false;"), "off in code");

			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, Regex.Escape("\t\tUseCrawlGoalClaimBoard: true")).Count, Is.EqualTo(1), "armed once");

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("  crawl_goal_claim_board: neutral"), "the class row");
			Assert.That(switches, Does.Contain("  crawl_goal_claim_board: [crawl_team_goal_claim, bwm_team_claims]"), "the needs row");
			Assert.That(switches, Does.Contain("    ExpansionPlannerBotModule:\n      UseCrawlGoalClaimBoard: true"), "the group maps to the Info field");

			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.LatchLoad.cs"), Does.Contain("ablateCrawlGoalBoard.Off(player, AblationIds.CrawlGoalClaimBoard);"), "latched at load");
		}
	}
}
