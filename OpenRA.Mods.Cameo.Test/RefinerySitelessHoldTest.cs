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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// REF-SITELESS-01 (Orchestrator ruling B', 2026-12-19; Sonnet R1-R3 fixes 2026-12-19): a READY refinery past its learned window, with the whole-map search
	// finished and no legal cell, is released (cancel and refund; not the sec 3.6 certificate; the NO-CANCEL gate still applies). A released type is not asked
	// for again until its window ends. The need-field-reach flag is raised for the crawl planner and expires with the same window. No engine change.
	[TestFixture]
	public sealed class RefinerySitelessHoldTest
	{
		static string RepoRoot()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return dir.FullName;
		}

		// The registry is YAML and is not linked into the test project; the .cs files are read through the linked source tree.
		static string RepoFile(string relative) => File.ReadAllText(Path.Combine(RepoRoot(), relative)).Replace("\r\n", "\n");

		static string Source(string file) => RepoFile(file); // the callers pass repository-relative paths (OpenRA.Mods.CA/...), which the linked source/ copy does not use

		const string SearchPath = "OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/RefinerySiteSearch.cs";
		const string QueuePath = "OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs";
		const string ExpYardPath = "OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.ExpYardP1.cs";
		const string ReleasePath = "OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.SitelessRelease.cs";

		[Test]
		public void TheLearnedWindowHasItsPriorAndBounds()
		{
			Assert.That(RefineryLearn.Resolve(null, RefinerySiteSearch.SitelessHoldKnob, RefinerySiteSearch.SitelessHoldPrior,
				RefinerySiteSearch.MinSitelessHold, RefinerySiteSearch.MaxSitelessHold), Is.EqualTo(250), "no provider = the prior, 250 ticks");
			Assert.That(RefinerySiteSearch.MinSitelessHold, Is.GreaterThan(0));
			Assert.That(RefinerySiteSearch.MaxSitelessHold, Is.GreaterThan(RefinerySiteSearch.SitelessHoldPrior));
		}

		[Test]
		public void TheReleaseStartsFromTheReadyTickAfterTheLearnedWindowWithNoCandidate()
		{
			var src = Source(SearchPath);

			Assert.That(src, Does.Contain("if (e.Outstanding == null && e.ReadyTick is { } readySince)"), "the clock runs from the READY tick, so the idle time counts");
			Assert.That(src, Does.Contain("if (now - readySince >= window && baseBuilder.ManagerFor(e.Queue.Info.Type) is { } release"));
			Assert.That(src, Does.Contain("&& release.EpisodeSitelessRelease(bot, e.Queue, e.Item, window, e.Best.Count == 0))"), "the live zero-candidate count is the proof, not a constant");
			Assert.That(src, Does.Contain("if (e.Best.Count > 0)\n\t\t\t\tfieldReachUntil = -1;"), "a candidate clears the flag");
		}

		[Test]
		public void TheReleaseNeedsNoWholeMapFallback()
		{
			var src = Source(SearchPath);

			// Orchestrator 2026-12-19: the release does not wait for the whole-map fallback (that requirement caused the 3,785-tick jam).
			Assert.That(src, Does.Not.Contain("searchFinishedNoCell"), "no FallbackExhausted or relaxed-gate requirement on the release");
		}

		[Test]
		public void TheReleasePositionIsAfterTheHandoffEarlyOutAndTheSearchStep()
		{
			var src = Source(SearchPath);

			// N1: the release is checked after the handoff early-out (a handed-off episode belongs to the queue path) and before the hold bookkeeping.
			var release = src.IndexOf("\"siteless_release\"", StringComparison.Ordinal);
			var handoffEarlyOut = src.IndexOf("if (e.Outstanding == null && law.RefineryHandoffField(ServedYardOf(law, e.Producer.ActorID)).HasValue)", StringComparison.Ordinal);
			var holdBookkeeping = src.IndexOf("e.HandoffDone = true;", StringComparison.Ordinal);

			Assert.That(handoffEarlyOut, Is.GreaterThan(0));
			Assert.That(release, Is.GreaterThan(handoffEarlyOut), "the release comes after the handoff early-out");
			Assert.That(release, Is.LessThan(holdBookkeeping), "the release comes before the hold bookkeeping");
		}

		[Test]
		public void TheReleaseIsTheCancelAndRefundAndSetsAnExpiringFlag()
		{
			var src = Source(SearchPath);

			Assert.That(src, Does.Contain("e.SelfCancelled = true;\n\t\t\t\t\tfieldReachUntil = now + window;"), "the flag expires one learned window after the release");
			Assert.That(src, Does.Contain("Dev(e, now, \"siteless_release\", $\"ready_age={now - readySince} window={window} candidates=0\");"), "the DEV row, reason siteless_release");
			Assert.That(src, Does.Contain("public bool NeedsFieldReach => world.WorldTick < fieldReachUntil;"), "the crawl planner reads this; it expires with the window");
			Assert.That(src, Does.Contain("fieldReachUntil = -1; // REF-SITELESS-01: a placed order ends the need for field reach"), "a placed order clears the flag");
		}

		[Test]
		public void TheSectionThreeSixCertificateStillGatesTheCertifiedCancel()
		{
			var src = Source(SearchPath);

			Assert.That(src, Does.Contain("&& e.FallbackExhausted && RefineryDemand.RelaxedGate(e.StrictDone, e.Best.Count, e.Relaxed.Count) != RefineryDemand.RelaxedStep.Deferred"),
				"the certified cancel is unchanged; only the window release skips the certificate");
		}

		[Test]
		public void TheReleaseGoesThroughTheNoCancelGateAndTheRequeueBan()
		{
			var release = Source(ReleasePath);
			var queue = Source(QueuePath);

			Assert.That(release, Does.Contain("internal bool EpisodeSitelessRelease(IBot bot, ProductionQueue queue, ProductionItem item, int window, bool noCandidatesAfterHold)"));
			Assert.That(release, Does.Contain("if (!NoCancelGatesCA.MayRelease(NoCancelRowOn, item.Done, noCandidatesAfterHold))"), "R2: the gate sees the live zero-candidate result, not a constant");
			Assert.That(release, Does.Contain("sitelessReleaseUntil[item.Item] = world.WorldTick + window;"), "the type waits for the window before it is asked for again");
			Assert.That(release, Does.Contain("bot.QueueOrder(Order.CancelProduction(queue.Actor, item.Item, 1));"));
			Assert.That(queue, Does.Contain("if (SitelessReleaseBanned(name))"), "the ban is checked in NoSpaceBanned");
		}

		[Test]
		public void TheExpansionYardPathPicksThroughTheBannedFilter()
		{
			// Sonnet's R-note on ExpYardP1Refinery: it picks through GetProducibleBuilding, which asks NoSpaceBanned for every refinery type.
			var yard = Source(ExpYardPath);
			var queue = Source(QueuePath);

			Assert.That(yard, Does.Contain("refinery = GetProducibleBuilding(baseBuilder.Info.RefineryTypes, queue.BuildableItems(), ValuedCost);"));
			Assert.That(queue, Does.Contain("if (baseBuilder.Info.RefineryTypes.Contains(actor.Name) && NoSpaceBanned(actor.Name))"));
		}

		[Test]
		public void TheReleaseGateNeedsALiveZeroCandidateCountWhateverTheRow()
		{
			Assert.That(NoCancelGatesCA.MayRelease(true, true, true), Is.True, "row on, READY, no candidate after the hold: release");
			Assert.That(NoCancelGatesCA.MayRelease(true, false, true), Is.False, "row on: the item must be READY");
			Assert.That(NoCancelGatesCA.MayRelease(false, false, true), Is.True, "row off: READY is not asked; the zero-candidate count alone decides");
			Assert.That(NoCancelGatesCA.MayRelease(true, true, false), Is.False, "a candidate in this visit never releases");
			Assert.That(NoCancelGatesCA.MayRelease(false, true, false), Is.False, "a candidate in this visit never releases, row off either");
		}

		[Test]
		public void TheEngineHoldIsGone()
		{
			var src = Source(SearchPath);

			Assert.That(src, Does.Not.Contain("Item.Hold("), "no engine queue change: the queue is not bent past a finished building");
			Assert.That(src, Does.Not.Contain("e.Item.Held"));
		}

		[Test]
		public void TheRegistryRowIsRankFourHundredAndOneWithTheSameKnob()
		{
			var registry = RepoFile("tools/ai/learnables.yaml");

			Assert.That(registry, Does.Contain("    ref.siteless_hold_ticks:\n        rank: 401\n"), "the next free rank after Frontrunner's 390-400");
			Assert.That(registry, Does.Contain("        knob: RefinerySitelessHoldTicks\n        bounds: min=60,max=2000,safety_floor=60,unit=ticks\n        prior: 250\n"));
			Assert.That(registry, Does.Contain("        switch: unscheduled\n"));
		}
	}
}
