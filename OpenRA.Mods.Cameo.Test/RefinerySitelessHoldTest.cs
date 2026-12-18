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
	// REF-SITELESS-01 (Orchestrator ruling B', 2026-12-19): a READY refinery past its learned window with no legal cell is cancelled and refunded (a release,
	// not the sec 3.6 certificate; the NO-CANCEL gate still applies). A released type is not asked for again until its window ends. The need-field-reach flag
	// is raised for the crawl planner. No engine change: the queue is never bent past a finished building (USER 12-08: no bot-only parking).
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

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string SearchPath = "OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/RefinerySiteSearch.cs";
		const string QueuePath = "OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs";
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

			Assert.That(src, Does.Contain("else if (e.ReadyTick is { } readySince && e.Outstanding == null)"), "the clock runs from the READY tick, so the idle time counts");
			Assert.That(src, Does.Contain("if (now - readySince >= window && baseBuilder.ManagerFor(e.Queue.Info.Type) is { } release"));
			Assert.That(src, Does.Contain("&& release.EpisodeSitelessRelease(bot, e.Queue, e.Item, window))"));
			Assert.That(src, Does.Contain("if (e.Best.Count > 0)\n\t\t\t\tfieldReachWanted = false;"), "a candidate clears the flag");
		}

		[Test]
		public void TheReleaseIsTheCancelAndRefundAndSetsTheFlag()
		{
			var src = Source(SearchPath);

			Assert.That(src, Does.Contain("e.SelfCancelled = true;\n\t\t\t\t\tfieldReachWanted = true;"));
			Assert.That(src, Does.Contain("Dev(e, now, \"siteless_release\", $\"ready_age={now - readySince} window={window} candidates=0\");"), "the DEV row, reason siteless_release");
			Assert.That(src, Does.Contain("public bool NeedsFieldReach => fieldReachWanted;"), "the crawl planner reads this");
		}

		[Test]
		public void TheSectionThreeSixCertificateStillGatesTheCertifiedCancel()
		{
			var src = Source(SearchPath);

			Assert.That(src, Does.Contain("&& e.FallbackExhausted && RefineryDemand.RelaxedGate(e.StrictDone, e.Best.Count, e.Relaxed.Count) != RefineryDemand.RelaxedStep.Deferred"),
				"the certified cancel is unchanged; only the window release skips it");
		}

		[Test]
		public void TheReleaseGoesThroughTheNoCancelGateAndTheRequeueBan()
		{
			var release = Source(ReleasePath);
			var queue = Source(QueuePath);

			Assert.That(release, Does.Contain("if (!NoCancelGatesCA.MayCancel(NoCancelRowOn, item.Done, true))"));
			Assert.That(release, Does.Contain("sitelessReleaseUntil[item.Item] = world.WorldTick + window;"), "the type waits for the window before it is asked for again");
			Assert.That(release, Does.Contain("bot.QueueOrder(Order.CancelProduction(queue.Actor, item.Item, 1));"));
			Assert.That(queue, Does.Contain("if (SitelessReleaseBanned(name))"), "the ban is checked where a type is picked");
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
