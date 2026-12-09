#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// C7 slice (b) acceptance (FIX-C7 B4, S1-S3) and slice (c) acceptance (T1): the wait rule, the hold, the switch pin, and
	// the receipt rule. Pure helpers, so no world is needed. The source pins read the files the rules are wired into.
	[TestFixture]
	public sealed class EngRouteRetryTest
	{
		static string RepoFile(string relative, [CallerFilePath] string testPath = "") =>
			File.ReadAllText(Path.Combine(Path.GetDirectoryName(testPath), "..", relative)).Replace("\r\n", "\n");

		[Test]
		public void WaitDoublesPerRefusalAndStopsAtTheCap()
		{
			Assert.That(RouteRetryRules.WaitTicks(200, 1600, 0), Is.EqualTo(200));
			Assert.That(RouteRetryRules.WaitTicks(200, 1600, 1), Is.EqualTo(200));
			Assert.That(RouteRetryRules.WaitTicks(200, 1600, 2), Is.EqualTo(400));
			Assert.That(RouteRetryRules.WaitTicks(200, 1600, 3), Is.EqualTo(800));
			Assert.That(RouteRetryRules.WaitTicks(200, 1600, 4), Is.EqualTo(1600));
			Assert.That(RouteRetryRules.WaitTicks(200, 1600, 5), Is.EqualTo(1600));
		}

		[Test]
		public void WaitIsOverflowSafeAndNeverNegative()
		{
			Assert.That(RouteRetryRules.WaitTicks(int.MaxValue, int.MaxValue, 40), Is.EqualTo(int.MaxValue));
			Assert.That(RouteRetryRules.WaitTicks(int.MaxValue, 1600, 1), Is.EqualTo(1600));
			Assert.That(RouteRetryRules.WaitTicks(-5, 1600, 3), Is.EqualTo(0));
			Assert.That(RouteRetryRules.WaitTicks(200, -1, 3), Is.EqualTo(0));
		}

		[Test]
		public void NextTickSaturatesAtTheTickLimit()
		{
			Assert.That(RouteRetryRules.NextTick(10, 5), Is.EqualTo(15));
			Assert.That(RouteRetryRules.NextTick(int.MaxValue - 5, 1600), Is.EqualTo(int.MaxValue));
		}

		[Test]
		public void RefusedSiteIsHeldBeforeItsNextTick()
		{
			var memos = new Dictionary<uint, RouteRetryMemo>();
			RouteRetryRules.Refuse(memos, 7, 1000, 200, 1600);
			var retries = 0;

			Assert.That(memos[7].NextTick, Is.EqualTo(1200));
			Assert.That(RouteRetryRules.Held(memos, 7, true, 1199, ref retries), Is.True);
			Assert.That(retries, Is.EqualTo(0), "a held site uses no retry");
		}

		[Test]
		public void DueSiteGetsOneRetryPerPass()
		{
			var memos = new Dictionary<uint, RouteRetryMemo>();
			RouteRetryRules.Refuse(memos, 7, 1000, 200, 1600);
			RouteRetryRules.Refuse(memos, 8, 1000, 200, 1600);
			var retries = 0;

			Assert.That(RouteRetryRules.Held(memos, 7, true, 1200, ref retries), Is.False, "the first due site gets the retry");
			Assert.That(retries, Is.EqualTo(1));
			Assert.That(RouteRetryRules.Held(memos, 8, true, 1200, ref retries), Is.True, "the second due site waits for the next pass");

			var nextPass = 0;
			Assert.That(RouteRetryRules.Held(memos, 8, true, 1200, ref nextPass), Is.False);
		}

		[Test]
		public void SiteIsNeverDroppedAtTheCap()
		{
			var memos = new Dictionary<uint, RouteRetryMemo>();
			for (var refusal = 0; refusal < 30; refusal++)
				RouteRetryRules.Refuse(memos, 7, 1000 + refusal, 200, 1600);

			Assert.That(memos.ContainsKey(7), Is.True);
			Assert.That(memos[7].Attempts, Is.EqualTo(RouteRetryRules.MaxAttempts));
			Assert.That(memos[7].NextTick, Is.EqualTo(1000 + 29 + 1600));
		}

		[Test]
		public void NewActorIdHasNoMemo()
		{
			var memos = new Dictionary<uint, RouteRetryMemo>();
			RouteRetryRules.Refuse(memos, 7, 1000, 200, 1600);
			var retries = 0;

			Assert.That(RouteRetryRules.Held(memos, 8, true, 0, ref retries), Is.False, "a different ActorID is never held by another site's memo");
			Assert.That(retries, Is.EqualTo(0));
		}

		[Test]
		public void SwitchOffHoldsNothing()
		{
			var memos = new Dictionary<uint, RouteRetryMemo>();
			RouteRetryRules.Refuse(memos, 7, 1000, 200, 1600);
			var retries = 0;

			Assert.That(RouteRetryRules.Held(memos, 7, false, 1000, ref retries), Is.False);
		}

		[Test]
		public void AcceptedRouteStartsTheNextBackoffFromTheBase()
		{
			var memos = new Dictionary<uint, RouteRetryMemo>();
			RouteRetryRules.Refuse(memos, 7, 0, 200, 1600);
			RouteRetryRules.Refuse(memos, 7, 0, 200, 1600);
			RouteRetryRules.Refuse(memos, 7, 0, 200, 1600);
			Assert.That(memos[7].NextTick, Is.EqualTo(800));

			RouteRetryRules.Accept(memos, 7);
			Assert.That(memos[7].Attempts, Is.EqualTo(0));

			RouteRetryRules.Refuse(memos, 7, 0, 200, 1600);
			Assert.That(memos[7].NextTick, Is.EqualTo(200), "after an accepted route the next refusal waits the base again");
		}

		[Test]
		public void AcceptOfAnUnknownSiteCreatesNoMemo()
		{
			var memos = new Dictionary<uint, RouteRetryMemo>();
			RouteRetryRules.Accept(memos, 9);

			Assert.That(memos, Is.Empty);
		}

		[Test]
		public void ReceiptsOnlyForTaggedAttempts()
		{
			Assert.That(CaptureReceipts.EndRows(null, true, true), Is.Empty, "an untagged job writes no receipt");
			Assert.That(CaptureReceipts.EndRows("random", true, true), Is.EqualTo(new[] { "ownership_changed" }));
			Assert.That(CaptureReceipts.EndRows("random", true, false), Is.EqualTo(new[] { "ended" }));
			Assert.That(CaptureReceipts.EndRows("priority", false, true), Is.EqualTo(new[] { "ended" }));
		}

		[Test]
		public void OwnershipReceiptIsWrittenOnlyAtTheEndOfAnAttempt()
		{
			// An order alone never writes ownership_changed: the literal lives in the receipt rule, and the module reaches it only from EndMission.
			var module = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/EngineerBotModule.cs");

			Assert.That(module, Does.Not.Contain("\"ownership_changed\""));
			Assert.That(CountOf(module, "CaptureReceipts.EndRows("), Is.EqualTo(1));
		}

		[Test]
		public void SwitchIsOffInCodeAndArmedOnceInAiYaml()
		{
			Assert.That(RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/EngineerBotModule.cs"),
				Does.Contain("public readonly bool RouteRetryEnabled = false;"));
			Assert.That(CountOf(RepoFile("mods/cameo/ai/ai.yaml"), "RouteRetryEnabled: true"), Is.EqualTo(1));
		}

		[Test]
		public void SwitchIsRegisteredInTheIncrementRegistry()
		{
			var registry = RepoFile("tools/ai/increment_switches.yaml");

			Assert.That(registry, Does.Contain("  ER_route_retry:"));
			Assert.That(registry, Does.Contain("  ER_route_retry: restraint"));
		}

		static int CountOf(string text, string needle)
		{
			var count = 0;
			for (var at = text.IndexOf(needle, System.StringComparison.Ordinal); at >= 0; at = text.IndexOf(needle, at + needle.Length, System.StringComparison.Ordinal))
				count++;

			return count;
		}
	}
}
