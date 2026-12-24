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
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// BWM step 5 slice 7 (row bwm_team_claims): the claim table is pure and tested here with string owners; the wiring is pinned as source text.
	[TestFixture]
	public sealed class TeamClaimBoardTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string A = "player-a";
		const string B = "player-b";

		// Strings with equal text are one reference in the pool; the owners are compared by reference, so distinct owners need distinct objects.
		static readonly string PlayerA = new(A.ToCharArray());
		static readonly string PlayerB = new(B.ToCharArray());

		[Test]
		public void AClaimIsTakenRefusedAndExpires()
		{
			var table = new ClaimTable<string>();
			Assert.That(table.TryClaim("crawlplan:7", PlayerA, 100, 200), Is.EqualTo(ClaimOutcome.Taken));
			Assert.That(table.TryClaim("crawlplan:7", PlayerB, 150, 300), Is.EqualTo(ClaimOutcome.Refused), "a live claim of another owner");
			Assert.That(table.Holder("crawlplan:7", 199), Is.SameAs(PlayerA));
			Assert.That(table.Holder("crawlplan:7", 200), Is.Null, "until is exclusive: expired at tick 200");
			Assert.That(table.TryClaim("crawlplan:7", PlayerB, 200, 300), Is.EqualTo(ClaimOutcome.Taken), "an expired claim is free");
			Assert.That(table.Holder("crawlplan:7", 250), Is.SameAs(PlayerB));
		}

		[Test]
		public void TheOwnerRenewsAndOnlyTheOwnerReleases()
		{
			var table = new ClaimTable<string>();
			table.TryClaim("k", PlayerA, 0, 100);
			Assert.That(table.TryClaim("k", PlayerA, 50, 400), Is.EqualTo(ClaimOutcome.Renewed));
			Assert.That(table.Holder("k", 399), Is.SameAs(PlayerA), "the renewal replaced the expiry");
			Assert.That(table.Release("k", PlayerB), Is.False, "owner-qualified release");
			Assert.That(table.Holder("k", 10), Is.SameAs(PlayerA));
			Assert.That(table.Release("k", PlayerA), Is.True);
			Assert.That(table.Holder("k", 10), Is.Null);
			Assert.That(table.Release("k", PlayerA), Is.False, "nothing left to release");
		}

		[Test]
		public void BadAsksAreInvalidAndNeverStored()
		{
			var table = new ClaimTable<string>();
			Assert.That(table.TryClaim(null, PlayerA, 0, 10), Is.EqualTo(ClaimOutcome.Invalid));
			Assert.That(table.TryClaim("", PlayerA, 0, 10), Is.EqualTo(ClaimOutcome.Invalid));
			Assert.That(table.TryClaim(new string('x', ClaimTable<string>.MaxKeyLength + 1), PlayerA, 0, 10), Is.EqualTo(ClaimOutcome.Invalid));
			Assert.That(table.TryClaim("k", null, 0, 10), Is.EqualTo(ClaimOutcome.Invalid));
			Assert.That(table.TryClaim("k", PlayerA, 10, 10), Is.EqualTo(ClaimOutcome.Invalid), "an expiry that is not after now");
			Assert.That(table.TryClaim(new string('x', ClaimTable<string>.MaxKeyLength), PlayerA, 0, 10), Is.EqualTo(ClaimOutcome.Taken), "the longest key is fine");
			Assert.That(table.Count, Is.EqualTo(1));
		}

		[Test]
		public void ALongAskIsClampedSoNoClaimLastsForEver()
		{
			var table = new ClaimTable<string>();
			Assert.That(table.TryClaim("k", PlayerA, 0, int.MaxValue), Is.EqualTo(ClaimOutcome.Taken));
			Assert.That(table.Holder("k", ClaimTable<string>.MaxClaimTicks - 1), Is.SameAs(PlayerA));
			Assert.That(table.Holder("k", ClaimTable<string>.MaxClaimTicks), Is.Null, "clamped to MaxClaimTicks: an owner that never renews loses it");
		}

		[Test]
		public void TheTableIsBoundedAndNeverEvictsALiveClaim()
		{
			var table = new ClaimTable<string>();
			for (var i = 0; i < ClaimTable<string>.MaxClaims; i++)
				Assert.That(table.TryClaim("key" + i, PlayerA, 0, 100), Is.EqualTo(ClaimOutcome.Taken));

			Assert.That(table.TryClaim("one-more", PlayerB, 50, 150), Is.EqualTo(ClaimOutcome.Full), "all 64 are live: refused, nothing evicted");
			Assert.That(table.Holder("key0", 50), Is.SameAs(PlayerA));
			Assert.That(table.TryClaim("one-more", PlayerB, 100, 200), Is.EqualTo(ClaimOutcome.Taken), "the expired claims are dropped first");
			Assert.That(table.Count, Is.EqualTo(1));

			// a long run of claims that all expire keeps the table inside its bound
			for (var i = 0; i < 1000; i++)
				table.TryClaim("churn" + i, PlayerA, 1000 + i, 1000 + i + 5);

			Assert.That(table.Count, Is.LessThanOrEqualTo(ClaimTable<string>.MaxClaims));
			Assert.That(table.LiveCount(3000), Is.EqualTo(0));
		}

		[Test]
		public void TheCrawlPlanKeyIsStable()
		{
			Assert.That(TeamClaimKeys.CrawlPlan(12), Is.EqualTo("crawlplan:12"));
			Assert.That(TeamClaimKeys.CrawlPlan(-1).Length, Is.LessThanOrEqualTo(ClaimTable<string>.MaxKeyLength));
		}

		[Test]
		public void TheWiringIsPinnedAndTheRowIsRegistered()
		{
			var board = Source("mods/Cameo/Traits/BotModules/TeamClaimBoard.cs");
			Assert.That(board, Does.Contain("ArmedFor(owner) ? table.TryClaim(key, owner, now, untilTick) : ClaimOutcome.NotArmed"), "an unarmed member never claims");
			Assert.That(board, Does.Not.Contain("World"), "bot state only: the board never reads the game");

			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("public readonly bool UseTeamClaimBoard = false;"), "off in code");

			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, Regex.Escape("\t\tUseTeamClaimBoard: true")).Count, Is.EqualTo(1), "armed once");

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("  bwm_team_claims: neutral"), "the class row");
			Assert.That(switches, Does.Contain("    ExpansionPlannerBotModule:\n      UseTeamClaimBoard: true"), "the group maps to the Info field");
		}
	}
}
