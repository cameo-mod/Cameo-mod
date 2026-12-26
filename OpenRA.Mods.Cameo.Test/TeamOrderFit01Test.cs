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
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>TEAM-ORDER-FIT-01 (row team_order_fit_01): a held team order goes, takes another target or ends. The numbers are from the 12-bot game d83f02a3.</summary>
	[TestFixture]
	public sealed class TeamOrderFit01Test
	{
		const string Bots = "mods/CA/Traits/BotModules/";
		const int Stall = 750;
		const int BarMax = 3000;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static WPos Cell(int x, int y) => new(x * 1024, y * 1024, 0);

		static AttackNetCA.Verdict Judge(long value, long enemy, long all)
		{
			var verdict = AttackNetCA.Judge(false, true, true, AttackNetCA.Beats(value, enemy, AttackNetCA.Prior), true, true);
			return TeamOrderFitCA.LiftNeedsAll(verdict, AttackNetCA.Beats(value, all, AttackNetCA.Prior));
		}

		[Test]
		public void At22310TheBlobMeetsTheAttackedSeatNotAllSixEnemies()
		{
			const long All = 107706;
			const long Seat = 18000;
			Assert.That(Judge(36892, All, All), Is.EqualTo(AttackNetCA.Verdict.Short), "the old comparison: 61 units held for 3,000 ticks");
			var enemy = TeamOrderFitCA.SeatEnemy(Seat, 0, 0, All);
			Assert.That(enemy, Is.EqualTo(Seat));
			Assert.That(Judge(36892, enemy, All), Is.EqualTo(AttackNetCA.Verdict.Bars), "it goes by the ordinary bars");
			Assert.That(Judge(6810, enemy, All), Is.EqualTo(AttackNetCA.Verdict.Short), "a blob the seat beats still stays home");
		}

		[Test]
		public void TheUnitBarIsDroppedOnlyByABlobThatBeatsAllEnemies()
		{
			Assert.That(Judge(9000, 8000, 60000), Is.EqualTo(AttackNetCA.Verdict.Bars), "never a small group because one seat is weak");
			Assert.That(Judge(61000, 8000, 60000), Is.EqualTo(AttackNetCA.Verdict.Lift));
			Assert.That(AttackNetCA.Ready(AttackNetCA.Verdict.Bars, false, 5, 9000, 3, 6000), Is.False, "below the wave minimum it is not ready");
			Assert.That(Judge(9000, 8000, 8000), Is.EqualTo(AttackNetCA.Verdict.Lift), "one enemy seat: as before");
			Assert.That(TeamOrderFitCA.LiftNeedsAll(AttackNetCA.Verdict.Short, true), Is.EqualTo(AttackNetCA.Verdict.Short), "a hold is never turned into a go");
			Assert.That(TeamOrderFitCA.LiftNeedsAll(AttackNetCA.Verdict.Hold, true), Is.EqualTo(AttackNetCA.Verdict.Hold));
		}

		[Test]
		public void AnUnknownSeatIsNotAnEasyOne()
		{
			Assert.That(TeamOrderFitCA.SeatEnemy(0, 3000, 9000, 107706), Is.EqualTo(107706));
			Assert.That(TeamOrderFitCA.SeatEnemy(5000, 0, 8000, 5000), Is.EqualTo(5000), "one enemy seat: the same number");
			Assert.That(TeamOrderFitCA.SeatEnemy(0, 0, 0, 0), Is.EqualTo(0), "nothing known at all: AttackNetCA.Known decides as before");
		}

		[Test]
		public void AlliesOfTheAttackedSeatAtTheTargetCount()
		{
			const long All = 107706;
			const long Seat = 18000;
			Assert.That(Judge(36892, TeamOrderFitCA.SeatEnemy(Seat, 20000, 0, All), All), Is.EqualTo(AttackNetCA.Verdict.Short), "18,000 and 20,000 of an ally at the target: stay home");
			Assert.That(Judge(36892, TeamOrderFitCA.SeatEnemy(Seat, 0, 0, All), All), Is.EqualTo(AttackNetCA.Verdict.Bars), "the ally is far away");
			Assert.That(TeamOrderFitCA.SeatEnemy(Seat, 0, 41000, All), Is.EqualTo(41000), "never less than what is observed at the target");
			Assert.That(TeamOrderFitCA.SeatEnemy(Seat, 95000, 0, All), Is.EqualTo(All), "never above all enemies together");
			Assert.That(TeamOrderFitCA.SeatEnemy(Seat, -5, 0, All), Is.EqualTo(Seat));
		}

		[Test]
		public void ABlobThatBeatsAllEnemiesAlwaysPassesAtThePickedTarget()
		{
			// The lift is set before the second test, so the second test must never refuse a lifted order.
			foreach (var others in new long[] { 0, 20000, 500000 })
				foreach (var observed in new long[] { 0, 70000, 500000 })
					Assert.That(AttackNetCA.Beats(61000, TeamOrderFitCA.SeatEnemy(8000, others, observed, 60000), AttackNetCA.Prior), Is.True);
		}

		[Test]
		public void TheTestIsAskedAgainAtThePickedTarget()
		{
			var lead = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var from = lead.IndexOf("void TeamLeadPublish(TeamLeadTeam team, int now)", StringComparison.Ordinal);
			var mid = lead.IndexOf("void TeamLeadPromoteRally(", StringComparison.Ordinal);
			var publish = lead[from..mid];
			var again = publish.IndexOf("if (!TeamOrderFitPicked(readyBlob.Value, why == TeamLeadCA.PublishWhy.Ready, allIn != null, team.NetHoldStart, now, ref target, ref targetId))", StringComparison.Ordinal);
			Assert.That(again, Is.GreaterThan(publish.IndexOf("DefenceWonAim(why == ", StringComparison.Ordinal)));
			Assert.That(again, Is.LessThan(publish.IndexOf("team.NoteTarget(target, now);", StringComparison.Ordinal)));
			Assert.That(again, Is.LessThan(publish.IndexOf("var order = TeamLeadIssue(", StringComparison.Ordinal)));

			var promote = lead[mid..lead.IndexOf("void TeamLeadJoin(", StringComparison.Ordinal)];
			Assert.That(promote.IndexOf("var netHold = teamLeadTeam?.NetHoldStart ?? -1;", StringComparison.Ordinal), Is.InRange(0, promote.IndexOf("AttackNetReady(", StringComparison.Ordinal)),
				"the hold clock is read before the first test may end the episode");
			Assert.That(promote, Does.Contain("{\n\t\t\t\tteamLeadContestOwn = -1;\n\t\t\t\treturn;\n\t\t\t}"), "the contest value is given back before the return");
			Assert.That(promote.IndexOf("TeamOrderFitPicked(value, true, order.AllIn, netHold, now, ref target, ref targetId)", StringComparison.Ordinal),
				Is.InRange(0, promote.IndexOf("order.Promote(now, target, targetId);", StringComparison.Ordinal)));

			var net = Source(Bots + "SquadManagerBotModuleCA.AttackNet.cs");
			Assert.That(net, Does.Contain("AttackNetEnemy(now, out var enemy, out var seen, out var fresh, order.Target, order.TargetActorId);"), "the join asks at the order's target");
		}

		[Test]
		public void AHeldPushStopsWaitingForUnitsThatDoNotCome()
		{
			Assert.That(TeamOrderFitCA.Stalled(27063 + Stall - 1, 27063, 26000, Stall), Is.False);
			Assert.That(TeamOrderFitCA.Stalled(27063 + Stall, 27063, 26000, Stall), Is.True, "counted from the first hold");
			Assert.That(TeamOrderFitCA.Stalled(30000, 27063, 29500, Stall), Is.False, "a new best arrived value 500 ticks ago: units still come");
			Assert.That(TeamOrderFitCA.Stalled(30000, -1, 20000, Stall), Is.False, "not held");
			Assert.That(TeamOrderFitCA.Stalled(30000, 20000, -1, Stall), Is.False, "nothing tracked");

			Assert.That(TeamOrderFitCA.NeedUnits(24, 12, false), Is.EqualTo(24));
			Assert.That(TeamOrderFitCA.NeedUnits(24, 12, true), Is.EqualTo(12), "the wave minimum, never less");
			Assert.That(TeamOrderFitCA.NeedUnits(12, 12, true), Is.EqualTo(12));
			Assert.That(TeamOrderFitCA.NeedUnits(9, 12, true), Is.EqualTo(9), "never raised");
		}

		[Test]
		public void AnOrderThatFitsNothingEndsOnlyAfterAWholeRoundAndTheBarTime()
		{
			const int Held = 27063;
			Assert.That(TeamOrderFitCA.GivesUp(Held + BarMax, Held, Held, 1, BarMax, Stall), Is.True);
			Assert.That(TeamOrderFitCA.GivesUp(Held + BarMax - 1, Held, Held, 1, BarMax, Stall), Is.False, "the push-bar time is not over");
			Assert.That(TeamOrderFitCA.GivesUp(Held + BarMax, Held, Held, 0, BarMax, Stall), Is.False, "not every known target was tested");
			Assert.That(TeamOrderFitCA.GivesUp(Held + BarMax, Held, Held + BarMax - 100, 1, BarMax, Stall), Is.False, "the blob still grows");
			Assert.That(TeamOrderFitCA.GivesUp(Held + BarMax, -1, Held, 1, BarMax, Stall), Is.False, "never held");
		}

		[Test]
		public void ASeatOffersItsOutlyingBuildingFirstAndNeverOneBehindTheBase()
		{
			var rally = Cell(10, 50);
			var known = new List<(uint Id, WPos Pos)>
			{
				(1, Cell(60, 50)), (2, Cell(62, 48)), (3, Cell(64, 52)), (4, Cell(61, 53)),
				(5, Cell(45, 20)), // the outlying one on the near side
				(6, Cell(95, 52)), // behind the base
				(7, Cell(40, 49)), // nearest to the rally
			};

			var offers = new List<TeamOrderFitCA.Offer>();
			TeamOrderFitCA.AddOffers(offers, 9, known, rally);
			Assert.That(offers.Count, Is.EqualTo(2));
			Assert.That(offers[0], Is.EqualTo(new TeamOrderFitCA.Offer(5, Cell(45, 20), 9)));
			Assert.That(offers[1].Id, Is.EqualTo(7));

			offers.Clear();
			TeamOrderFitCA.AddOffers(offers, 9, new List<(uint, WPos)> { (3, Cell(64, 52)) }, rally);
			Assert.That(offers.Count, Is.EqualTo(1), "one known building is one offer");

			TeamOrderFitCA.AddOffers(offers, 10, new List<(uint, WPos)>(), rally);
			TeamOrderFitCA.AddOffers(offers, 10, null, rally);
			Assert.That(offers.Count, Is.EqualTo(1), "nothing known, nothing offered");
		}

		[Test]
		public void ARoundTestsEveryOfferOnceAndThenListsTheBuildingsAgain()
		{
			var fit = new TeamOrderFitCA.Track();
			Assert.That(fit.NeedsOffers, Is.True);
			fit.Offers.Add(new TeamOrderFitCA.Offer(1, WPos.Zero, 1));
			fit.Offers.Add(new TeamOrderFitCA.Offer(2, WPos.Zero, 1));
			fit.Offers.Add(new TeamOrderFitCA.Offer(3, WPos.Zero, 2));
			Assert.That(fit.Next().Id, Is.EqualTo(1));
			Assert.That(fit.Next().Id, Is.EqualTo(2));
			fit.EndCheck();
			Assert.That(fit.Rounds, Is.EqualTo(0));
			Assert.That(fit.NeedsOffers, Is.False);
			Assert.That(fit.Next().Id, Is.EqualTo(3));
			fit.EndCheck();
			Assert.That(fit.Rounds, Is.EqualTo(1));
			Assert.That(fit.NeedsOffers, Is.True);

			fit.EndCheck();
			Assert.That(fit.Rounds, Is.EqualTo(2), "a round with no known building fails too");
			fit.Reset();
			Assert.That(fit.Rounds, Is.EqualTo(0));
		}

		[Test]
		public void TheOrderIsReAimedBeforeTheTimeoutAndEndsAfterTheStallTest()
		{
			var lead = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var aim = lead.IndexOf("TeamOrderFitAim(team, order, now);", StringComparison.Ordinal);
			var timeout = lead.IndexOf("&& TeamLeadBarTimeoutPush(order, now))", StringComparison.Ordinal);
			var stall = lead.IndexOf("cancel = TeamLeadCA.GatherStall(", StringComparison.Ordinal);
			var end = lead.IndexOf("if (cancel == null && TeamOrderFitGivesUp(order, now))\n\t\t\t\t\tcancel = \"no_fit\";", StringComparison.Ordinal);
			Assert.That(aim, Is.GreaterThan(0));
			Assert.That(timeout, Is.GreaterThan(aim));
			Assert.That(stall, Is.GreaterThan(timeout));
			Assert.That(end, Is.GreaterThan(stall));
			Assert.That(lead, Does.Contain("needUnits = TeamOrderFitNeed(order, needUnits, minUnits, now);"));

			var own = Source(Bots + "SquadManagerBotModuleCA.TeamOrderFit.cs");
			Assert.That(own, Does.Not.Contain("new Order("), "it issues nothing itself");
			Assert.That(own, Does.Contain("order.Pushed || order.GatherOnly || order.AllIn || order.Pincer"));
			Assert.That(Regex.Matches(own, @"EngageQuote\.Engage\(value, ").Count, Is.EqualTo(2), "the old and the new target meet the same line");

			var net = Source(Bots + "SquadManagerBotModuleCA.AttackNet.cs");
			Assert.That(net, Does.Contain("var main = TeamOrderFitSeat(EffectiveMainTarget(), targetId);"));
			Assert.That(net, Does.Contain("if (TeamOrderFitOn)\n\t\t\t\t\t\tenemy = TeamOrderFitEnemy(estimate.EnemyArmy(main), main, at, enemy);"));
		}

		[Test]
		public void TheSwitchIsOffInCodeAndArmedInTheSixGenericBlocks()
		{
			Assert.That(AblationIds.TeamOrderFit01, Is.EqualTo("team_order_fit_01"));
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.TeamOrderFit.cs"), Does.Contain("public readonly bool TeamOrderFit = false;"));
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tTeamOrderFit: true\n").Count, Is.EqualTo(6), "the six generic blocks, not classic");
		}
	}
}
