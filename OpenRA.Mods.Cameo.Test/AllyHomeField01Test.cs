#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// REF2-LATE-01 fix B (row ally_home_field_01): the pure rules with cells of the build 3 6v6, and source pins of the wiring.
	[TestFixture]
	public sealed class AllyHomeField01Test
	{
		const int Radius = 15;
		const string Dir = "mods/Cameo/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string part) => text.Split(new[] { part }, StringSplitOptions.None).Length - 1;

		[Test]
		public void AFieldNearerToTheAllysYardIsInItsHome()
		{
			// Seat 4 had its yard at 26,16; the fields 17,11 and 29,23 went to allies.
			var seat4 = new CPos(26, 16);
			var other = new List<CPos> { new(60, 16) };
			Assert.That(AllyHomeFieldRule.InHomeOf(new CPos(17, 11), seat4, other, Radius), Is.True);
			Assert.That(AllyHomeFieldRule.InHomeOf(new CPos(29, 23), seat4, other, Radius), Is.True);
			Assert.That(AllyHomeFieldRule.InHomeOf(new CPos(41, 16), seat4, other, Radius), Is.True, "15 cells, on the edge");
			Assert.That(AllyHomeFieldRule.InHomeOf(new CPos(42, 16), seat4, other, Radius), Is.False, "16 cells");
			Assert.That(AllyHomeFieldRule.InHomeOf(new CPos(29, 23), seat4, new List<CPos>(), Radius), Is.True, "we have no yard");
		}

		[Test]
		public void AFieldAsNearToOurYardIsOurs()
		{
			var ally = new CPos(20, 20);
			Assert.That(AllyHomeFieldRule.InHomeOf(new CPos(30, 20), ally, new List<CPos> { new(38, 20) }, Radius), Is.False, "8 cells from us, 10 from the ally");
			Assert.That(AllyHomeFieldRule.InHomeOf(new CPos(30, 20), ally, new List<CPos> { new(40, 20) }, Radius), Is.False, "the same distance is ours");
			Assert.That(AllyHomeFieldRule.InHomeOf(new CPos(30, 20), ally, new List<CPos> { new(41, 20) }, Radius), Is.True);
			Assert.That(AllyHomeFieldRule.InHomeOf(new CPos(30, 20), ally, new List<CPos> { new(90, 20), new(38, 20) }, Radius), Is.False, "our second yard counts");
		}

		[Test]
		public void TheReservationsOpenOnlyWhenWeHaveNoOtherField()
		{
			Assert.That(AllyHomeFieldRule.Opens(0, true, 0, false, 0, 0), Is.True, "no refinery, no claim, no other field");
			Assert.That(AllyHomeFieldRule.Opens(0, true, 0, false, 0, 12), Is.True, "the first refinery waits for no check");
			Assert.That(AllyHomeFieldRule.Opens(1, true, 0, false, 0, 0), Is.False, "another field is claimable");
			Assert.That(AllyHomeFieldRule.Opens(0, false, 0, false, 0, 0), Is.False, "the reservations refused nothing");
			Assert.That(AllyHomeFieldRule.Opens(0, true, 1, false, 0, 0), Is.False, "one refinery stands and none is on the way: we wait");
			Assert.That(AllyHomeFieldRule.Opens(0, true, 1, false, 1, 0), Is.True, "a paid refinery always finds a field");
			Assert.That(AllyHomeFieldRule.Opens(0, true, 1, false, 1, 3), Is.False, "three fields are not checked yet");
		}

		[Test]
		public void AFirstRefineryStillOnItsWayOpensNothing()
		{
			Assert.That(AllyHomeFieldRule.Opens(0, true, 0, true, 0, 0), Is.False, "our only home field is claimed: the ally keeps its own until that refinery stands");
			Assert.That(AllyHomeFieldRule.Opens(0, true, 0, true, 1, 0), Is.False, "a second one on the way waits for the first");
			Assert.That(AllyHomeFieldRule.Opens(0, true, 1, true, 1, 0), Is.True, "one stands: the next paid refinery finds a field");

			var glue = Source(Dir + "ExpansionPlannerBotModule.AllyHomeField01.cs");
			Assert.That(glue, Does.Contain("for (var i = 0; i < anchors.Count; i++)\n\t\t\t\tif (AnchorCommittedForClaims(i, tick))\n\t\t\t\t\treturn true;"), "a pending commit or a live reservation, nothing expired");
			Assert.That(glue, Does.Contain("Opens(claimable, true, refineries, refineries == 0 && AllyHomeOwnClaim(tick), underway, coveragePendingAnchors)"));
		}

		[Test]
		public void AnotherRefineryCountClosesWhatWasOpenForGood()
		{
			var glue = Source(Dir + "ExpansionPlannerBotModule.AllyHomeField01.cs");
			Assert.That(glue, Does.Contain("if (allyHomeOpenAt != refineries)\n\t\t\t\tallyHomeOpenAt = -1;"), "opened at one, two, back to one = closed");
			Assert.That(Source(Dir + "ExpansionPlannerBotModule.cs"), Does.Contain("\t\t\tlastRefineryCells = refineryCells;\n\t\t\tAllyHomeModelBuilt(refineryCells.Count);"), "at every new list, before a claim reads it");
		}

		[Test]
		public void ACommittedCrawlGoalStaysAndItsFieldCanBeClaimed()
		{
			var glue = Source(Dir + "ExpansionPlannerBotModule.AllyHomeField01.cs");
			Assert.That(glue, Does.Contain("return field != crawlCommitIndex && AllyHomeOf(center, tick, out _) && AllyHomeTimeHolds(tick);"), "the crawl to it");
			Assert.That(glue, Does.Contain("|| AllyHomeOwnGoal(i))\n\t\t\t\treturn false;"), "the claim at it");
			Assert.That(glue, Does.Contain("if (crawlCommitIndex >= 0)\n\t\t\t\tallyHomeGoal = crawlCommitIndex;"), "kept after the commit ended: the refinery comes after the crawl");
			Assert.That(Count(glue, "allyHomeGoal = "), Is.EqualTo(2), "the start value and the note");
		}

		[Test]
		public void TheLearnedTickHasItsBoundsAndIsReadLast()
		{
			Assert.That(AllyHomeFieldRule.HoldUntilPrior, Is.InRange(AllyHomeFieldRule.HoldUntilMin, AllyHomeFieldRule.HoldUntilMax));
			Assert.That(AllyHomeFieldRule.EnoughRefineries, Is.EqualTo(2));
			var registry = Source("packaging/learnables.yaml");
			Assert.That(registry, Does.Contain("\n    " + AllyHomeFieldRule.HoldUntilKnob + ":\n        rank: 598\n"));
			Assert.That(registry, Does.Contain("        knob: " + AllyHomeFieldRule.HoldUntilKnob + "\n        bounds: min=3000,max=8000,safety_floor=3000,unit=ticks\n        prior: 5000\n"));

			var glue = Source(Dir + "ExpansionPlannerBotModule.AllyHomeField01.cs");
			Assert.That(Count(glue, "RefineryLearn.Resolve("), Is.EqualTo(1), "one read");
			Assert.That(glue, Does.Contain("if (!AllyHomeOf(anchor, tick, out var ally) || anchorReservations.LiveAt(anchor, tick) || FieldGateBlocks(i, tick) || !AllyHomeTimeHolds(tick) || AllyHomeOwnGoal(i))"),
				"only when nothing else refuses the field");
			Assert.That(glue, Does.Contain("if (allyHomeTick != tick)\n\t\t\t\tRefreshAllyHomes(tick);"), "the table is built once per tick");
			Assert.That(glue, Does.Not.Contain("ActorsHavingTrait").And.Not.Contain("world.Actors"), "no world walk");
		}

		[Test]
		public void EveryClaimPathAndTheCrawlAsk()
		{
			var planner = Source(Dir + "ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("\t\t\t\t|| AllyHomeBlocks(i, tick)\n\t\t\t\t|| anchorReservations.LiveAt(anchor, tick)\n\t\t\t\t|| FieldGateBlocks(i, tick);"));
			Assert.That(planner, Does.Contain("CrawlDestinationReserved(field.Center, teamClaimCenters) || AllyHomeKeepsFromCrawl(field.Index, field.Center),"), "the start of a crawl");
			Assert.That(Source(Dir + "ExpansionPlannerBotModule.CrawlGoal.cs"), Does.Contain("&& !CrawlDestinationReserved(field.Center, teamClaimCenters)\n\t\t\t\t&& !AllyHomeKeepsFromCrawl(field.Index, field.Center)"), "the goal and its rivals");
			Assert.That(planner, Does.Contain("if (order.Count == 0)\n\t\t\t{\n\t\t\t\tAllyHomeOpenIfStarved(order.Count, refineryCells.Count, queued, tick);"));
			Assert.That(Count(planner, "AllyHomeOpenIfStarved("), Is.EqualTo(1));
			Assert.That(Source(Dir + "ExpansionPlannerBotModule.ExpandFix.cs"), Does.Contain("if (!(info.AllyHomeField || info.McvAllyAccess"), "the row keeps its own building list alive");
		}

		[Test]
		public void TheSwitchIsOffInCodeAndArmedOnceWithItsRow()
		{
			Assert.That(new ExpansionPlannerBotModuleInfo().AllyHomeField, Is.False);
			Assert.That(AblationIds.AllyHomeField01, Is.EqualTo("ally_home_field_01"));

			var ai = Source("packaging/ai.yaml");
			Assert.That(Count(ai, "\n\t\tAllyHomeField: true\n"), Is.EqualTo(1), "one armed line");
			var start = ai.IndexOf("\n\tExpansionPlannerBotModule:\n", StringComparison.Ordinal);
			var armed = ai.IndexOf("\n\t\tAllyHomeField: true\n", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0));
			Assert.That(armed, Is.GreaterThan(start));
			Assert.That(Regex.IsMatch(ai.Substring(start + 1, armed - start), @"\n\t[A-Za-z]"), Is.False, "inside the planner block");

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(Regex.IsMatch(switches, @"\n  ally_home_field_01: restraint +#"), Is.True, "the class");
			Assert.That(Regex.IsMatch(switches, @"\n  ally_home_field_01: +#[^\n]*\n    ExpansionPlannerBotModule:\n      AllyHomeField: true\n"), Is.True, "the switch row");
		}
	}
}
