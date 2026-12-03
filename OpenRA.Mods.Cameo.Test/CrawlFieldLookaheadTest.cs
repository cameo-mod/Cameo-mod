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
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class CrawlFieldLookaheadTest
	{
		[Test]
		public void RefineryWaitExpiresOnlyForTheContinuouslyReachedHead()
		{
			var wait = new CrawlRefineryWait();
			Assert.That(wait.Observe(1, 0, 10), Is.False);
			Assert.That(wait.Observe(1, 9, 10), Is.False);
			Assert.That(wait.Observe(1, 10, 10), Is.True);
			Assert.That(wait.Observe(2, 11, 10), Is.False);
			Assert.That(wait.Observe(-1, 21, 10), Is.False);
			Assert.That(wait.Observe(2, 22, 10), Is.False);
			Assert.That(wait.Observe(2, 32, 10), Is.True);
		}

		[Test]
		public void SavedRefineryWaitKeepsItsDeadlineAndExpiredParksAreNotReopened()
		{
			CPos? Grid(int i) => new CPos(i * 12, 6);
			var wait = new CrawlRefineryWait();
			Assert.That(wait.Observe(1, 100, 10), Is.False);
			var state = CrawlLookaheadSave.Capture(105, 4, 1, 12, 10, [1, 2],
				new System.Collections.Generic.Dictionary<int, int> { [3] = 108 }, wait.Snapshot, Grid);
			var restored = CrawlLookaheadSave.Decode(CrawlLookaheadSave.Encode(state));
			Assert.That(CrawlLookaheadSave.TryRestore(restored, 108, 4, 1, 12, 10, Grid, out var itinerary, out var parks), Is.True);
			Assert.That(itinerary, Is.EqualTo(new[] { 1, 2 }));
			Assert.That(parks, Is.Empty);
			var loaded = new CrawlRefineryWait();
			loaded.Restore(restored.WaitField, restored.WaitSince);
			Assert.That(loaded.Observe(1, 109, 10), Is.False);
			Assert.That(loaded.Observe(1, 110, 10), Is.True);
		}

		[Test]
		public void ForeignGridOrDuplicateWaypointsCannotRestoreCrawlState()
		{
			CPos? Grid(int i) => new CPos(i * 12, 6);
			var state = CrawlLookaheadSave.Capture(105, 4, 1, 12, 10, [1, 2],
				new System.Collections.Generic.Dictionary<int, int>(), (1, 100), Grid);
			Assert.That(CrawlLookaheadSave.TryRestore(state, 105, 4, 1, 12, 10, i => new CPos(i * 12, 7), out _, out _), Is.False);
			Assert.That(CrawlLookaheadSave.TryRestore(state with { Itinerary = [state.Itinerary[0], state.Itinerary[0]] },
				105, 4, 1, 12, 10, Grid, out _, out _), Is.False);
			Assert.That(CrawlLookaheadSave.Decode("invalid base64"), Is.Null);
		}

		[Test]
		public void NearbyFieldsCanShareTheFirstExpansion()
		{
			var isolated = new ExpansionPlannerBotModule.FieldScore(0, new CPos(100, 100), 0, 3, 0, 0, 100);
			var approach = new ExpansionPlannerBotModule.FieldScore(1, new CPos(10, 10), 0, 3, 0, 0, 95);
			var neighbor = new ExpansionPlannerBotModule.FieldScore(2, new CPos(10, 12), 0, 5, 0, 0, 90);

			Assert.That(CrawlFieldLookahead.Replan([isolated, approach, neighbor], [], 4, 3)[0].Index, Is.EqualTo(1));
			Assert.That(CrawlFieldLookahead.Replan([isolated, neighbor], [], 4, 3)[0].Index, Is.EqualTo(0));
		}

		[Test]
		public void RejectingAnIneligibleCrawlTargetClearsTheCorridorWatch()
		{
			var path = Path.Combine(AppContext.BaseDirectory, "source", "mods", "Cameo", "Traits", "BotModules", "ExpansionPlannerBotModule.cs");
			var source = File.ReadAllText(path);
			var start = source.IndexOf("if (CrawlFieldLookaheadOn && Target is FieldScore proposed", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0));
			var end = source.IndexOf('}', start);
			Assert.That(source[start..end], Does.Match(@"frontSafety\.ResetCorridor\(\);\s*return;"));
		}

		[Test]
		public void CrawlSelectionSpendingAndMcvExclusionShareTheParkAwareEligibility()
		{
			var path = Path.Combine(AppContext.BaseDirectory, "source", "mods", "Cameo", "Traits", "BotModules", "ExpansionPlannerBotModule.cs");
			var source = File.ReadAllText(path);
			Assert.That(source, Does.Contain("scores.Where(f => CrawlLookaheadEligible(f, yards, teamClaimCenters))"));
			Assert.That(source, Does.Contain("if (CrawlFieldLookaheadOn && !CrawlLookaheadEligible(crawl))"));
			Assert.That(source, Does.Contain("if (CrawlFieldLookaheadOn && Target is FieldScore proposed && !CrawlLookaheadEligible(proposed))"));
			Assert.That(source, Does.Contain("!CrawlRefineryWaitParked(field.Index)"));
			Assert.That(source, Does.Contain("crawlParkedUntil.TryGetValue(field.Index, out var crawlUntil)"));
			Assert.That(source, Does.Contain("parkedUntil.TryGetValue(field.Index, out var fieldUntil)"));
		}

		[Test]
		public void CrawlAdmissionRevalidatesAfterAClaimArrivesAndAllowsAfterExpiryOrSwitchOff()
		{
			var publishedIntent = true;
			var hasTarget = true;
			var targetEligible = CrawlFieldLookahead.Eligible(hops: 2, inShortRange: true, reservedByMcv: false);
			Assert.That(ExpansionPlannerBotModule.CrawlClaimAdmissionPolicy.Allows(publishedIntent, true, hasTarget, targetEligible), Is.True);

			// A teammate's live request claim arrives after UpdateCrawlWant published the intent but before queue admission.
			targetEligible = CrawlFieldLookahead.Eligible(hops: 2, inShortRange: true, reservedByMcv: true);
			Assert.That(ExpansionPlannerBotModule.CrawlClaimAdmissionPolicy.Allows(publishedIntent, true, hasTarget, targetEligible), Is.False);

			// Expiry/release removes the reservation and permits the same still-current intent to proceed.
			targetEligible = CrawlFieldLookahead.Eligible(hops: 2, inShortRange: true, reservedByMcv: false);
			Assert.That(ExpansionPlannerBotModule.CrawlClaimAdmissionPolicy.Allows(publishedIntent, true, hasTarget, targetEligible), Is.True);
			Assert.That(ExpansionPlannerBotModule.CrawlClaimAdmissionPolicy.Allows(publishedIntent, false, hasTarget, false), Is.True,
				"lookahead switch-off preserves legacy admission behavior");

			var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods", "Cameo", "Traits", "BotModules", "ExpansionPlannerBotModule.cs"));
			var claimStart = source.IndexOf("bool IBotExpansionTargetProvider.TryClaimCrawlLink", StringComparison.Ordinal);
			var claimEnd = source.IndexOf("// CRAWL-SAFETY (S3)", claimStart, StringComparison.Ordinal);
			var claim = source.Substring(claimStart, claimEnd - claimStart);
			Assert.That(claim.IndexOf("CrawlClaimAdmissionPolicy.Allows", StringComparison.Ordinal), Is.LessThan(claim.IndexOf("!Info.BoundCrawlLinkSupply", StringComparison.Ordinal)),
				"fresh target validation precedes the bound-supply fast path");
			Assert.That(claim, Does.Contain("CrawlLookaheadEligible(current)"), "admission reads current claims afresh");
			Assert.That(claim, Does.Not.Contain("CrawlFieldLookaheadOn, hasCurrentTarget, false"));

			var legacy = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods", "CA", "Traits", "BotModules", "BotModuleLogic", "BaseBuilderQueueManagerCA.cs"));
			var pipeline = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods", "CA", "Traits", "BotModules", "BotModuleLogic", "BaseBuilderQueueManagerCA.Pipeline01.cs"));
			Assert.That(legacy, Does.Contain("lawWants.TryClaimCrawlLink(queue.Actor, item.Name"));
			Assert.That(pipeline, Does.Contain("law.TryClaimCrawlLink(queue.Actor, admitted"));
		}

		[Test]
		public void ReachingAFieldDoesNotAdvanceTheItinerary()
		{
			var reached = new ExpansionPlannerBotModule.FieldScore(1, new CPos(3, 5), 10, 0, 0, 0, 1);
			var second = new ExpansionPlannerBotModule.FieldScore(2, new CPos(7, 5), 10, 2, 0, 0, 20);
			var third = new ExpansionPlannerBotModule.FieldScore(3, new CPos(7, 8), 10, 2, 0, 0, 15);
			var next = new ExpansionPlannerBotModule.FieldScore(4, new CPos(9, 8), 10, 2, 0, 0, 100);

			Assert.That(CrawlFieldLookahead.Replan([next, third, second, reached], [1, 2, 3], 4, 3)
				.Select(f => f.Index), Is.EqualTo(new[] { 1, 2, 3 }));
			Assert.That(CrawlFieldLookahead.Replan([next, third, second], [1, 2, 3], 4, 3)
				.Select(f => f.Index), Is.EqualTo(new[] { 2, 3, 4 }));
		}

		[TestCase(0, false, false, true)]
		[TestCase(2, false, false, false)]
		[TestCase(2, true, true, false)]
		[TestCase(2, true, false, true)]
		public void OnlyLocalOrAlreadyReachableUnreservedFieldsEnterThePlan(
			int hops, bool inShortRange, bool reserved, bool expected)
		{
			Assert.That(CrawlFieldLookahead.Eligible(hops, inShortRange, reserved), Is.EqualTo(expected));
		}

		[TestCase(75, 12, 4, 3, 20)]
		[TestCase(16, 12, 4, 3, 16)]
		public void CrawlRangeStopsBeforeMcvRange(int cap, int reach, int step, int minHops, int expected)
		{
			Assert.That(CrawlFieldLookahead.ShortRange(cap, reach, step, minHops), Is.EqualTo(expected));
		}
	}
}
