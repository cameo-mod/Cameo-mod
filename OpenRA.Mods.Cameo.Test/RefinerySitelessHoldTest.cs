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
	// REF-SITELESS-01 (Orchestrator ruling A): a finished refinery holds the Building queue for the learned window only; the queue then moves past the held
	// item, the search keeps running, and the cancel still waits for the sec 3.6 certificate. A held refinery with no legal cell raises the need-field-reach
	// flag for the crawl planner. The engine half (ClassicProductionQueue head tick) is in the cameo-engine repo and is not linked here.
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

		[Test]
		public void TheLearnedWindowHasItsPriorAndBounds()
		{
			Assert.That(RefineryLearn.Resolve(null, RefinerySiteSearch.SitelessHoldKnob, RefinerySiteSearch.SitelessHoldPrior,
				RefinerySiteSearch.MinSitelessHold, RefinerySiteSearch.MaxSitelessHold), Is.EqualTo(250), "no provider = the prior, 250 ticks");
			Assert.That(RefinerySiteSearch.MinSitelessHold, Is.GreaterThan(0));
			Assert.That(RefinerySiteSearch.MaxSitelessHold, Is.GreaterThan(RefinerySiteSearch.SitelessHoldPrior));
		}

		[Test]
		public void TheHoldReadsTheLearnedWindowAndMarksTheItemHeld()
		{
			var src = Source(SearchPath);

			Assert.That(src, Does.Contain("siteKnobs ??= player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();"));
			Assert.That(src, Does.Contain("return RefineryLearn.Resolve(siteKnobs, SitelessHoldKnob, SitelessHoldPrior, MinSitelessHold, MaxSitelessHold);"));
			Assert.That(src, Does.Contain("if (e.ReadyTick is { } readySince && !e.Item.Held)"), "the hold starts from the READY tick, so queue idle time counts");
			Assert.That(src, Does.Contain("if (now - readySince >= window)"));
			Assert.That(src, Does.Contain("e.Item.Hold(true);"));
			Assert.That(src, Does.Contain("Dev(e, now, \"hold\", $\"ready_age={now - readySince} window={window}"), "the DEV row for the hold");
		}

		[Test]
		public void TheCancelStillWaitsForTheCertificate()
		{
			var src = Source(SearchPath);

			Assert.That(src, Does.Contain("&& e.FallbackExhausted && RefineryDemand.RelaxedGate(e.StrictDone, e.Best.Count, e.Relaxed.Count) != RefineryDemand.RelaxedStep.Deferred"),
				"the sec 3.6 certificate is still the only cancel authority");
			Assert.That(src, Does.Contain("The cancel still waits for the sec 3.6 certificate."));
		}

		[Test]
		public void TheNeedFieldReachFlagRaisesOnlyForAHeldRefineryWithNoCell()
		{
			var src = Source(SearchPath);

			Assert.That(src, Does.Contain("e.NeedsFieldReach = e.Item.Held && e.Best.Count == 0 && e.Outstanding == null;"));
			Assert.That(src, Does.Contain("public bool NeedsFieldReach => episodes.Any(x => x.NeedsFieldReach);"), "the crawl planner reads this");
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
