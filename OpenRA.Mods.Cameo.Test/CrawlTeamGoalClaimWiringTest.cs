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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;
using Claim = OpenRA.Mods.Cameo.Traits.BotModules.CrawlGoalHold.Claim;
using Facts = OpenRA.Mods.Cameo.Traits.BotModules.CrawlGoalHold.Facts;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S2 part c: the planner is wired to the D7 rules (one owner per goal) behind the row crawl_team_goal_claim, with checklist 02 C7 and C8.
	// The pure claim rules are pinned in CrawlGoalHoldTest; this file pins the wiring (source text) and walks the cases the wiring must produce through the same pure calls.
	[TestFixture]
	public sealed class CrawlTeamGoalClaimWiringTest
	{
		const int Stale = CrawlGoalHold.StalePriorTicks;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Team() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlTeamGoalClaim.cs");

		static string Hold() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlGoalHold.cs");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		[Test]
		public void TheRowIsOffInCodeArmedInTheGenericYamlRegisteredAndItsKnobIsLearned()
		{
			Assert.That(AblationIds.CrawlTeamGoalClaim, Is.EqualTo("crawl_team_goal_claim"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_team_goal_claim"));
			Assert.That(Planner(), Does.Contain("public readonly bool CrawlTeamGoalClaim = false;"), "off in code");
			Assert.That(Team(), Does.Contain("bool CrawlTeamGoalClaimOn => Info.CrawlTeamGoalClaim && CrawlGoalHoldOn && !ablateCrawlTeamGoalClaim.Off(player, AblationIds.CrawlTeamGoalClaim);"));

			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tCrawlTeamGoalClaim: true\n"));
			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_team_goal_claim: [crawl_goal_hold]"));
			Assert.That(switches, Does.Contain("\n  crawl_team_goal_claim: restraint"));
			Assert.That(switches, Does.Contain("      CrawlTeamGoalClaim: true"));

			// The stale lapse is a learned value with a prior, never a fixed number (USER 12-12: everything learnable).
			Assert.That(Planner(), Does.Contain("public readonly int CrawlTeamClaimStaleTicks = 1500;"));
			Assert.That(Team(), Does.Contain("RefineryLearn.Resolve(RefineryKnobs, CrawlGoalHold.StaleKnob, CrawlGoalHold.ClampStaleTicks(Info.CrawlTeamClaimStaleTicks),"));
			var registry = Source("packaging/learnables.yaml");
			var row = Section(registry, "\n    crawl.team_claim_stale_ticks:", "\n    crawl.contest_line_permille:");
			Assert.That(row, Does.Contain("bounds: min=750,max=3000,safety_floor=750,unit=ticks"));
			Assert.That(row, Does.Contain("prior: 1500"));
			Assert.That(CrawlGoalHold.StaleKnob, Is.EqualTo("crawl.team_claim_stale_ticks"));
		}

		[Test]
		public void TheClaimIsSyncedOncePerPlanAfterTheGoalIsSettled()
		{
			Assert.That(Planner(), Does.Contain("Target = ChooseTarget(scores);\n\t\t\tCommitCrawlGoalAtPick();\n\t\t\tSyncCrawlTeamGoalClaim();"));
			Assert.That(Planner().Split(new[] { "SyncCrawlTeamGoalClaim();" }, StringSplitOptions.None).Length - 1, Is.EqualTo(1), "one call, in the plan; nothing per tick");

			var sync = Section(Team(), "void SyncCrawlTeamGoalClaim()", "// DEV rows of design D7");
			Assert.That(sync, Does.Contain("mine = new CrawlGoalHold.Claim(goalIndex, Seat, tick, tick, -1, stale);"), "a new goal is committed now, with the owner's stale value (review N1)");
			Assert.That(sync, Does.Contain("else if (dist < teamGoalBestDist)\n\t\t\t{\n\t\t\t\tteamGoalBestDist = dist;\n\t\t\t\tmine = CrawlGoalHold.AfterProgress(mine, tick, stale);"),
				"route progress = the frontier came nearer to the goal; a pause, a refusal or a clock hold refreshes nothing");
			Assert.That(sync, Does.Not.Contain("crawlProgressTick"), "the stall clock is reset by holds and pauses, so it is not the progress input");
			Assert.That(sync, Does.Not.Contain("SharedRandom").And.Not.Contain("Random"), "no random draw");
		}

		[Test]
		public void RowOffNothingIsPublishedFilteredOrTaken()
		{
			var team = Team();
			Assert.That(Section(team, "FieldScore[] WithoutAllyGoals(", "CrawlGoalHold.Claim MyGoalClaim("), Does.Contain("if (!CrawlTeamGoalClaimOn || candidates.Length == 0)\n\t\t\t\treturn candidates;"));
			Assert.That(Section(team, "bool TeamGoalTaken(int goalIndex)", "void ReleaseTeamTakenGoal("), Does.Contain("if (!CrawlTeamGoalClaimOn)\n\t\t\t\treturn false;"));
			Assert.That(Section(team, "IReadOnlyList<CPos> GoalClaimCenters(", "int heldReachedField"), Does.Contain("|| !CrawlTeamGoalClaimOn)\n\t\t\t\treturn teamClaimCenters;"));
			Assert.That(Section(team, "void SyncCrawlTeamGoalClaim()", "// DEV rows of design D7"), Does.Contain("if (!CrawlTeamGoalClaimOn)\n\t\t\t{\n\t\t\t\tif (teamGoalPublished)"));
			Assert.That(Hold(), Does.Contain("allyRefineryFlush: present && CrawlTeamGoalClaimOn && AllyRefineryServes(goal.Center),"));
		}

		[Test]
		public void ThePickSkipsAFieldAnAllyHoldsButNeverMyOwnCommittedGoal()
		{
			Assert.That(Planner(), Does.Contain("crawlCandidates = WithoutAllyGoals(crawlCandidates);"));
			var filter = Section(Team(), "FieldScore[] WithoutAllyGoals(", "CrawlGoalHold.Claim MyGoalClaim(");
			Assert.That(filter, Does.Contain("f.Index != crawlCommitIndex && TryAllyGoalHolder(registry, f.Index, tick, stale, out var holder)"));
			Assert.That(filter, Does.Contain("CrawlGoalHold.AllyClaimBlocksPick(holder, tick, stale)"));

			var ally = new Claim(7, 2, 1000, 1000);
			Assert.That(CrawlGoalHold.AllyClaimBlocksPick(ally, 1000 + Stale - 1, Stale), Is.True, "a claim with recent progress holds the field");
			Assert.That(CrawlGoalHold.AllyClaimBlocksPick(ally, 1000 + Stale, Stale), Is.False, "7b: it lapses exactly at lastProgress + stale");
		}

		[Test]
		public void C7TheFirstCommitterKeepsTheFieldAndTheJudgeUsesTheTwoClaimForm()
		{
			var held = Section(Hold(), "FieldScore? KeepHeldGoal(", "string HoldReleaseReason(");
			var taken = held.IndexOf("if (TeamGoalTaken(goalIndex))", StringComparison.Ordinal);
			Assert.That(taken, Is.GreaterThan(0));
			Assert.That(taken, Is.LessThan(held.IndexOf("var facts = new CrawlGoalHold.Facts(", StringComparison.Ordinal)), "the team rule is asked before the goal is judged");
			Assert.That(Section(Team(), "bool TeamGoalTaken(int goalIndex)", "void ReleaseTeamTakenGoal("),
				Does.Contain("CrawlGoalHold.AllyClaimEvicts(holder, MyGoalClaim(registry, goalIndex, tick), tick, stale);"), "review W1: the form with my own claim in hand");
			Assert.That(Team(), Does.Contain("RecordCrawlGoal(\"crawl_goal_release\", CrawlGoalHold.TeamTaken,"));

			var mine = new Claim(7, 3, 2000, 2400);

			// (a) an ally claim older than mine takes my goal
			Assert.That(CrawlGoalHold.AllyClaimEvicts(new Claim(7, 5, 1900, 2400), mine, 2500, Stale), Is.True);

			// (b) an ally claim newer than mine does not; the same tick goes to the lower seat
			Assert.That(CrawlGoalHold.AllyClaimEvicts(new Claim(7, 1, 2100, 2400), mine, 2500, Stale), Is.False);
			Assert.That(CrawlGoalHold.AllyClaimEvicts(new Claim(7, 2, 2000, 2400), mine, 2500, Stale), Is.True, "equal tick, lower seat");
			Assert.That(CrawlGoalHold.AllyClaimEvicts(new Claim(7, 4, 2000, 2400), mine, 2500, Stale), Is.False, "equal tick, higher seat");

			// (c) an ally refinery standing at my goal ends it as team_served
			Assert.That(CrawlGoalHold.Release(new Facts(true, null, false, true, true, false, false, false)), Is.EqualTo("team_served"));
		}

		[Test]
		public void C7ANewerAlliedSiteClaimNoLongerMakesMyGoalIneligible()
		{
			var goal = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlGoal.cs");
			var eligible = Section(goal, "bool CrawlGoalEligible(", "bool CrawlGoalAdmits(");
			Assert.That(eligible, Does.Contain("var teamClaimCenters = GoalClaimCenters(field.Index, claimCenters);"), "the plan snapshot and the fresh read of the spend check go through the same filter");

			var centers = Section(Team(), "IReadOnlyList<CPos> GoalClaimCenters(", "int heldReachedField");
			Assert.That(centers, Does.Contain("if (field < 0 || field != crawlCommitIndex || teamGoalOlderAllySites == null || !CrawlTeamGoalClaimOn)\n\t\t\t\treturn teamClaimCenters;"), "only my committed goal");
			Assert.That(centers, Does.Contain("!teamGoalOlderAllySites.Contains(key.Site) && !registry.Claims.ContainsKey((player, key.Site))"), "newer = not there at my commit, and not a site of mine");
			Assert.That(centers, Does.Contain("var centers = teamClaimCenters ?? LiveExpansionClaimCenters();"), "a null list is read live first");
			Assert.That(Section(Team(), "void SyncCrawlTeamGoalClaim()", "// DEV rows of design D7"), Does.Contain("teamGoalOlderAllySites = AllySiteClaims(registry);"), "the snapshot is taken at my commit");
		}

		[Test]
		public void N1TheLapseOfAClaimIsJudgedWithItsOwnersStaleValue()
		{
			// The owner published 2500; a reader whose own learned value is 1000 must not see the claim as lapsed at 1500 ticks without progress.
			var owners = new Claim(7, 2, 1000, 1000, -1, 2500);
			Assert.That(CrawlGoalHold.StaleOf(owners, 1000), Is.EqualTo(2500));
			Assert.That(CrawlGoalHold.Lapsed(owners, 2500, 1000), Is.False);
			Assert.That(CrawlGoalHold.AllyClaimBlocksPick(owners, 2500, 1000), Is.True);
			Assert.That(CrawlGoalHold.Lapsed(owners, 3500, 1000), Is.True, "it lapses at the owner's value for every reader");
			Assert.That(CrawlGoalHold.Lapsed(owners, 3500, 3000), Is.True);

			// No value published (an old claim): the reader's own value, clamped as before.
			var plain = new Claim(7, 2, 1000, 1000);
			Assert.That(CrawlGoalHold.StaleOf(plain, Stale), Is.EqualTo(Stale));
			Assert.That(CrawlGoalHold.StaleOf(new Claim(7, 2, 1000, 1000, -1, 99999), Stale), Is.EqualTo(CrawlGoalHold.MaxStaleTicks), "a published value is clamped too");

			// Progress keeps the published value, before and after a lapse.
			Assert.That(CrawlGoalHold.AfterProgress(owners, 2000, 1000).StaleTicks, Is.EqualTo(2500));
			Assert.That(CrawlGoalHold.AfterProgress(owners, 9000, 1000).StaleTicks, Is.EqualTo(2500));
			Assert.That(CrawlGoalHold.AfterProgress(owners, 9000, 1000).CommitTick, Is.EqualTo(9000), "W1: a lapse stays terminal for the rank");

			Assert.That(Team(), Does.Contain(": new CrawlGoalHold.Claim(goalIndex, Seat, tick, tick, -1, TeamClaimStaleLearned);"), "my unpublished claim carries my value too");
		}

		[Test]
		public void ReviewNotesN2N4N7()
		{
			// N2: the filtered centres are cached per tick, field, input list and registry size.
			var centers = Section(Team(), "IReadOnlyList<CPos> GoalClaimCenters(", "int heldReachedField");
			Assert.That(centers, Does.Contain("if (goalCentersTick == tick && goalCentersField == field && goalCentersCount == registry.Claims.Count && ReferenceEquals(goalCentersIn, teamClaimCenters))\n\t\t\t\treturn goalCentersOut;"));

			// N4: the parity hold ends the own-queue run, so its frozen ticks are not charged twice.
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlGoal.cs"),
				Does.Contain("crawlProgressTick = crawlParityHold.Freeze(crawlProgressTick, world.WorldTick, CrawlMaxPauseTicks());\n\t\t\t\tcrawlStarveClock.NotHeld();"));

			// N7: a claim names its field by the resource-map index, which is one grid only while ai.yaml defines ONE ResourceMapBotModule.
			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml.Split(new[] { "\n\tResourceMapBotModule:" }, StringSplitOptions.None).Length - 1, Is.EqualTo(1), "a second definition would give bots different field indexes");
		}

		[Test]
		public void C8AReachedGoalKeepsItsClaimUntilTheRefineryStandsOrTheWaitEnds()
		{
			var sync = Section(Team(), "void SyncCrawlTeamGoalClaim()", "// DEV rows of design D7");
			Assert.That(Team(), Does.Contain("registry.ServedGoalClaims[player] = new CrawlGoalHold.Claim(ended.Field, ended.Seat, ended.CommitTick, ended.LastProgressTick, until, ended.StaleTicks);"));

			// Review B1 (R_CRAWL_S2CD): the plan that reaches a goal usually commits the next one. The served-pending move comes BEFORE the new claim replaces the old one.
			var move = sync.IndexOf("if (had)\n\t\t\t\t\tKeepReachedClaimServedPending(registry, mine, tick);", StringComparison.Ordinal);
			var giveBack = sync.IndexOf("RecordCrawlGoalReleased(CrawlGoalHold.TeamTaken);", StringComparison.Ordinal);
			var replace = sync.IndexOf("mine = new CrawlGoalHold.Claim(goalIndex, Seat, tick, tick, -1, stale);", StringComparison.Ordinal);
			Assert.That(move, Is.GreaterThanOrEqualTo(0), "a new commit in the same plan keeps the reached goal's claim");
			Assert.That(move, Is.LessThan(giveBack), "also when the new commit is given back");
			Assert.That(move, Is.LessThan(replace), "before the new claim is built");
			Assert.That(sync, Does.Contain("KeepReachedClaimServedPending(registry, mine, tick);\n\t\t\t\tregistry.GoalClaims.Remove(player);\n\t\t\t\treturn;"), "and when nothing new is committed");
			Assert.That(sync, Does.Contain("(!CrawlGoalHold.ServedPending(served, tick) || resourceMap.GetIndice(served.Field)?.PlayerRefineryCount > 0))\n\t\t\t\tregistry.ServedGoalClaims.Remove(player);"),
				"it drops at the refinery or at the end of the window");
			Assert.That(Team(), Does.Contain("if (crawlRefineryParkedUntil.TryGetValue(field, out var until) && tick < until)\n\t\t\t\treturn until;"), "the window is the refinery-wait park (G-REF-2)");
			Assert.That(Team(), Does.Contain("for (var slot = 0; slot < 2; slot++)"), "an ally's pick reads both slots");
			Assert.That(Hold(), Does.Contain("if (reason == CrawlGoalHold.Reached)\n\t\t\t\tNoteHeldGoalReached(goalIndex);"));

			// served-pending holds the field past the stale lapse, and stops holding it when the window ends
			var served = new Claim(7, 2, 1000, 1000, servedPendingUntil: 9000);
			Assert.That(CrawlGoalHold.AllyClaimBlocksPick(served, 1000 + Stale + 500, Stale), Is.True);
			Assert.That(CrawlGoalHold.AllyClaimBlocksPick(served, 9000, Stale), Is.False);
		}

		[Test]
		public void AStalledOwnerLosesItsRankAndTheLapseAndTheTakeAreLogged()
		{
			// 7b: the owner stalls; at lastProgress + stale its claim holds nothing, and an ally that then commits is the owner.
			var owner = new Claim(7, 1, 1000, 1200);
			var lapseTick = 1200 + Stale;
			Assert.That(CrawlGoalHold.Lapsed(owner, lapseTick - 1, Stale), Is.False);
			Assert.That(CrawlGoalHold.Lapsed(owner, lapseTick, Stale), Is.True);
			var taker = new Claim(7, 4, lapseTick, lapseTick);
			Assert.That(CrawlGoalHold.AllyClaimEvicts(taker, owner, lapseTick + 10, Stale), Is.True, "review W1: the lapsed owner yields although its commit is older");

			// progress after the lapse cannot bring the old rank back
			var back = CrawlGoalHold.AfterProgress(owner, lapseTick + 20, Stale);
			Assert.That(back.CommitTick, Is.EqualTo(lapseTick + 20));
			Assert.That(CrawlGoalHold.AllyClaimEvicts(taker, back, lapseTick + 30, Stale), Is.True);

			// 7c: both DEV rows exist, DEV only
			var team = Team();
			Assert.That(team, Does.Contain(".Str(\"decision\", \"team_claim_lapse\")"));
			Assert.That(team, Does.Contain(".Str(\"decision\", \"team_claim_take\")"));
			var rows = team.Substring(team.IndexOf("// DEV rows of design D7", StringComparison.Ordinal));
			Assert.That(rows.Split(new[] { "[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]" }, StringSplitOptions.None).Length - 1, Is.EqualTo(2));
			Assert.That(rows.Split(new[] { "#if CAMEO_DEV_LOGGING" }, StringSplitOptions.None).Length - 1, Is.EqualTo(2));
			var sync = Section(team, "void SyncCrawlTeamGoalClaim()", "// DEV rows of design D7");
			Assert.That(sync, Does.Contain("RecordTeamClaimLapse(mine, stale, tick);"));
			Assert.That(sync, Does.Contain("RecordTeamClaimTake(goalIndex, lapsed, tick);"));
		}

		[Test]
		public void GoalClaimsLiveBesideTheSiteClaimsAndAreNotSaved()
		{
			var expand = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.TeamExpand.cs");
			Assert.That(expand, Does.Contain("public readonly Dictionary<OpenRA.Player, CrawlGoalHold.Claim> GoalClaims = new();"));
			Assert.That(expand, Does.Contain("public readonly Dictionary<OpenRA.Player, CrawlGoalHold.Claim> ServedGoalClaims = new();"));
			Assert.That(expand, Does.Not.Contain("SavedGoalClaim"), "not saved: the owner publishes again at its next plan");
			Assert.That(Team(), Does.Not.Contain("registry.Claims[").And.Not.Contain("registry.Claims.Add").And.Not.Contain("registry.Claims.Remove"), "the MCV site claims are read, never written");
		}
	}
}
