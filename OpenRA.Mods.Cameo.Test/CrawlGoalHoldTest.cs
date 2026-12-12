#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;
using Claim = OpenRA.Mods.Cameo.Traits.BotModules.CrawlGoalHold.Claim;
using Facts = OpenRA.Mods.Cameo.Traits.BotModules.CrawlGoalHold.Facts;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S2 part a: the pure rules of D4 (a committed goal is kept until reached or truly blocked; no "beaten") and D7 (one owner per goal in a team),
	// with checklist 02 C7 (a newer ally claim never evicts the first committer) and C8 (a reached goal keeps its claim until the refinery stands).
	[TestFixture]
	public sealed class CrawlGoalHoldTest
	{
		static Facts Live(bool crawlable = true) => new(true, null, false, false, crawlable, false, false, false);

		[Test]
		public void ALiveCrawlableGoalIsKeptWhateverElseScores()
		{
			// The judge has no score input at all: no challenger can take a committed goal.
			Assert.That(CrawlGoalHold.Release(Live()), Is.Null);
			foreach (var parameter in typeof(Facts).GetConstructors()[0].GetParameters())
				Assert.That(parameter.Name.ToLowerInvariant(), Does.Not.Contain("score").And.Not.Contain("margin"), "D4: Beaten is removed");
		}

		[Test]
		public void ReachedIsAnOwnRefineryFlushNotAnAllysReach()
		{
			Assert.That(CrawlGoalHold.Release(new Facts(true, null, true, false, true, false, false, false)), Is.EqualTo("reached"));
			Assert.That(CrawlGoalHold.Release(new Facts(false, CrawlLostCause.ServedOwn, false, false, false, false, false, false)), Is.EqualTo("reached"), "lost_served_own is success, not churn");
			Assert.That(CrawlGoalHold.Release(new Facts(true, null, false, true, true, false, false, false)), Is.EqualTo("team_served"), "C7 (c): an ally refinery flush on the field");
			Assert.That(CrawlGoalHold.Release(new Facts(true, null, true, true, true, false, false, false)), Is.EqualTo("reached"), "own first");
			Assert.That(CrawlGoalHold.IsServed("reached") && CrawlGoalHold.IsServed("team_served"), Is.True);
			Assert.That(CrawlGoalHold.IsServed("blocked_no_path"), Is.False);
		}

		[Test]
		public void AGoneFieldKeepsItsCause()
		{
			Assert.That(CrawlGoalHold.Release(new Facts(false, CrawlLostCause.Depleted, false, false, true, false, false, false)), Is.EqualTo("lost_depleted"));
			Assert.That(CrawlGoalHold.Release(new Facts(false, CrawlLostCause.CrawlParked, false, false, true, false, false, false)), Is.EqualTo("lost_crawl_parked"));
			Assert.That(CrawlGoalHold.Release(new Facts(false, null, false, false, true, false, false, false)), Is.EqualTo("lost_not_scored"));
		}

		[Test]
		public void TrulyBlockedEndsTheGoalInAFixedOrder()
		{
			Assert.That(CrawlGoalHold.Release(new Facts(true, null, false, false, true, true, true, true)), Is.EqualTo("blocked_no_path"));
			Assert.That(CrawlGoalHold.Release(new Facts(true, null, false, false, true, true, false, true)), Is.EqualTo("blocked_no_forward"));
			Assert.That(CrawlGoalHold.Release(new Facts(true, null, false, false, true, false, false, true)), Is.EqualTo("contested_parked"));
			Assert.That(CrawlGoalHold.Release(Live(crawlable: false)), Is.EqualTo("unreachable"));
		}

		[Test]
		public void FirstCommitWinsAndTheSameTickGoesToTheLowerSeat()
		{
			Assert.That(CrawlGoalHold.Outranks(100, 5, 200, 1), Is.True);
			Assert.That(CrawlGoalHold.Outranks(200, 1, 100, 5), Is.False);
			Assert.That(CrawlGoalHold.Outranks(100, 1, 100, 5), Is.True);
			Assert.That(CrawlGoalHold.Outranks(100, 5, 100, 1), Is.False);
			Assert.That(CrawlGoalHold.Outranks(100, 3, 100, 3), Is.False, "a claim never outranks itself");
		}

		// C7 pins (a) and (b).
		[Test]
		public void AnOlderAllyClaimEvictsMeANewerOneDoesNot()
		{
			var older = new Claim(7, 4, 900, 1400);
			var newer = new Claim(7, 4, 1100, 1400);
			Assert.That(CrawlGoalHold.AllyClaimEvicts(older, 1000, 2, 1500, 1500), Is.True, "(a) the ally committed first");
			Assert.That(CrawlGoalHold.AllyClaimEvicts(newer, 1000, 2, 1500, 1500), Is.False, "(b) I committed first: the first committer keeps the field");
			Assert.That(CrawlGoalHold.AllyClaimEvicts(new Claim(7, 1, 1000, 1400), 1000, 2, 1500, 1500), Is.True, "same tick, lower seat");
			Assert.That(CrawlGoalHold.AllyClaimEvicts(new Claim(7, 4, 1000, 1400), 1000, 2, 1500, 1500), Is.False, "same tick, higher seat");
			Assert.That(CrawlGoalHold.AllyClaimEvicts(older, 1000, 2, 2900, 1500), Is.False, "a lapsed claim evicts nobody");
		}

		[Test]
		public void AClaimLapsesWithoutRouteProgressAndThenAlliesMayPick()
		{
			var claim = new Claim(7, 4, 900, 1000);
			Assert.That(CrawlGoalHold.Lapsed(claim, 2499, 1500), Is.False);
			Assert.That(CrawlGoalHold.Lapsed(claim, 2500, 1500), Is.True);
			Assert.That(CrawlGoalHold.AllyClaimBlocksPick(claim, 2499, 1500), Is.True, "a held field is skipped at the pick, whoever is older");
			Assert.That(CrawlGoalHold.AllyClaimBlocksPick(claim, 2500, 1500), Is.False);
			Assert.That(CrawlGoalHold.IsTakeAfterLapse(claim, 2500, 1500), Is.True);

			// The knob is clamped to its bounds: a wild learned value cannot make claims eternal or instant.
			Assert.That(CrawlGoalHold.Lapsed(claim, 1000 + 749, 1), Is.False);
			Assert.That(CrawlGoalHold.Lapsed(claim, 1000 + 750, 1), Is.True);
			Assert.That(CrawlGoalHold.Lapsed(claim, 1000 + 3000, 999999), Is.True);
			Assert.That(CrawlGoalHold.ClampStaleTicks(CrawlGoalHold.StalePriorTicks), Is.EqualTo(1500));

			// No overflow at the edges of the tick range.
			Assert.That(CrawlGoalHold.Lapsed(new Claim(7, 4, 0, int.MinValue), int.MaxValue, 1500), Is.True);
		}

		// Review W1 (binding): a lapse is terminal for the claim's rank, so a field never has two owners and never flips back.
		[Test]
		public void ProgressAfterALapseNeverOutranksTheTaker()
		{
			var mine = new Claim(7, 2, 900, 1000);
			Assert.That(CrawlGoalHold.Lapsed(mine, 2500, 1500), Is.True);

			// An ally takes the lapsed field at 2600.
			var taker = new Claim(7, 4, 2600, 2600);
			Assert.That(CrawlGoalHold.AllyClaimBlocksPick(mine, 2600, 1500), Is.False, "the taker's pick was free");
			Assert.That(CrawlGoalHold.AllyClaimEvicts(taker, mine, 2650, 1500), Is.True, "my lapsed claim yields to the ally that holds the field");

			// I make progress at 2700 all the same: my claim is fresh, not the old one.
			var after = CrawlGoalHold.AfterProgress(mine, 2700, 1500);
			Assert.That(after.CommitTick, Is.EqualTo(2700));
			Assert.That(after.LastProgressTick, Is.EqualTo(2700));
			Assert.That(CrawlGoalHold.AllyClaimEvicts(after, taker, 2700, 1500), Is.False, "my progress after the lapse does not evict the taker");
			Assert.That(CrawlGoalHold.AllyClaimEvicts(taker, after, 2700, 1500), Is.True, "the taker is the one owner");

			// Progress before the lapse keeps the commit tick.
			var kept = CrawlGoalHold.AfterProgress(mine, 2499, 1500);
			Assert.That(kept.CommitTick, Is.EqualTo(900));
			Assert.That(kept.LastProgressTick, Is.EqualTo(2499));
			Assert.That(CrawlGoalHold.AllyClaimEvicts(new Claim(7, 4, 1100, 2499), kept, 2499, 1500), Is.False, "C7 (b) with my claim in hand");
			Assert.That(CrawlGoalHold.AllyClaimEvicts(new Claim(7, 4, 800, 2499), kept, 2499, 1500), Is.True, "C7 (a) with my claim in hand");

			// A served-pending claim is past its crawl: progress does not touch it.
			var pending = new Claim(7, 2, 900, 1000, servedPendingUntil: 5000);
			Assert.That(CrawlGoalHold.AfterProgress(pending, 4000, 1500).CommitTick, Is.EqualTo(900));
			Assert.That(CrawlGoalHold.TeamTaken, Is.EqualTo("team_taken"));
		}

		// C8 pin.
		[Test]
		public void AReachedGoalKeepsItsClaimUntilTheRefineryStandsOrTheWaitEnds()
		{
			var pending = new Claim(7, 4, 900, 1000, servedPendingUntil: 5000);
			Assert.That(CrawlGoalHold.ServedPending(pending, 4999), Is.True);
			Assert.That(CrawlGoalHold.Lapsed(pending, 4999, 1500), Is.False, "stale by the clock, held by the window");
			Assert.That(CrawlGoalHold.AllyClaimBlocksPick(pending, 4999, 1500), Is.True, "an ally pick skips a served_pending field");
			Assert.That(CrawlGoalHold.AllyClaimBlocksPick(pending, 5000, 1500), Is.False, "the wait ended: the claim drops like any stale claim");
			Assert.That(CrawlGoalHold.ServedPending(new Claim(7, 4, 900, 1000), 1001), Is.False, "-1 = not in the window");
		}
	}
}
