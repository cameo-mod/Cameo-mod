#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-BB-01 Lane C (row perf_bb_one_scan_per_tick), design 02 + Workhorse K1-K4. The pure rules are tested directly; the queue manager's
	// placement path is pinned by source text, as lane A is (a world with a crowded base is not built in this suite).
	[TestFixture]
	public sealed class PerfBbLaneC01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");
		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text[start..end];
		}

		// Rule 1 (2b): a NEW step is deferred only when the switch is armed and a classic search of this queue or another PlaceAnywhere step of this manager ran this tick.
		[Test]
		public void DeferNewStepNeedsTheSwitchAndAStepOrClassicSearchThisTick()
		{
			Assert.That(PerfBbLaneCRules.DeferNewStep(false, true, true), Is.False, "off in code: never deferred");
			Assert.That(PerfBbLaneCRules.DeferNewStep(true, false, false), Is.False, "nothing else ran this tick: the step runs");
			Assert.That(PerfBbLaneCRules.DeferNewStep(true, true, false), Is.True, "classic search of this queue this tick");
			Assert.That(PerfBbLaneCRules.DeferNewStep(true, false, true), Is.True, "another PlaceAnywhere step of this manager this tick (per manager, 2b)");
			Assert.That(PerfBbLaneCRules.DeferNewStep(true, true, true), Is.True);
		}

		// K3: the pending entry's ownership reads the item, the queue and the two switches only.
		[Test]
		public void OwnsAnywhereNeedsEverySwitchAndTheFirstQueuedItem()
		{
			Assert.That(PerfBbLaneCRules.OwnsAnywhere(true, true, true), Is.True);
			Assert.That(PerfBbLaneCRules.OwnsAnywhere(false, true, true), Is.False, "OneScanPerTick off drops the entry");
			Assert.That(PerfBbLaneCRules.OwnsAnywhere(true, false, true), Is.False, "PlaceAnywhere off drops the entry");
			Assert.That(PerfBbLaneCRules.OwnsAnywhere(true, true, false), Is.False, "item no longer first or not Done drops the entry");
		}

		[Test]
		public void TheRowIsOffInCodeArmedInYamlAndRegistered()
		{
			var module = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(module, Does.Contain("public readonly bool OneScanPerTick = false;"), "off in code");
			Assert.That(module, Does.Contain("public bool OneScanPerTickArmed => Info.OneScanPerTick && switchesActive;"));

			var yaml = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(yaml, "OneScanPerTick:").Count, Is.EqualTo(1), "genericbot only");
			Assert.That(yaml, Does.Contain("\n\t\tOneScanPerTick: true\n"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  perf_bb_one_scan_per_tick: neutral"));
			Assert.That(switches, Does.Contain("  perf_bb_one_scan_per_tick:         #"));
			Assert.That(switches, Does.Contain("    BaseBuilderBotModuleCA@generic:\n      OneScanPerTick: true"));
		}

		// K2: the deferral returns before failCount, before NotePendingTerminal and before the cancel gate.
		[Test]
		public void TheDeferralReturnsBeforeAnyFailureOrCancelBookkeeping()
		{
			var q = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			var deferral = Section(q, "if (DeferPlaceAnywhereStep(queue))", "var anywhere = PlaceAnywhereSearch(");
			Assert.That(deferral, Does.Contain("KeepPendingAnywhere(queue, currentBuilding, type);"));
			Assert.That(deferral, Does.Contain("return false;"));
			Assert.That(deferral, Does.Not.Contain("failCount"), "K2: a deferral is never a failure");
			Assert.That(deferral, Does.Not.Contain("NotePendingTerminal"));
			Assert.That(deferral, Does.Not.Contain("Cancel"), "K2: a deferral never reaches the cancel gate");
		}

		// K1: the pending visit goes straight to the PlaceAnywhere step; no classic search on that visit; the cancel gate sees a real pass (K2c).
		[Test]
		public void ThePendingVisitSkipsTheClassicSearchAndResetsThePassState()
		{
			var lb = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.PerfBbLaneB.cs");
			var visit = Section(lb, "bool VisitPlacementQueue(IBot bot, ProductionQueue queue)", "if (pendingPlacements != null && pendingPlacements.TryGetValue(queue, out var search))");
			Assert.That(visit, Does.Contain("TryVisitPendingAnywhere(bot, queue, out var pendingActive)"), "the pending entry is checked before the classic visit");

			var lane = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.PerfBbLaneC.cs");
			var pending = Section(lane, "bool TryVisitPendingAnywhere(", "// K4: pending entries resume");
			Assert.That(pending, Does.Contain("if (DeferPlaceAnywhereStep(queue))"), "K7: the same deferral rule as a new step: the entry waits, no classic search");
			Assert.That(pending.IndexOf("PlaceAnywhereReset();", StringComparison.Ordinal), Is.GreaterThanOrEqualTo(0));
			Assert.That(pending.IndexOf("PlaceAnywhereReset();", StringComparison.Ordinal), Is.LessThan(pending.IndexOf("FinishReadyPlacement(", StringComparison.Ordinal)),
				"K2c: the pass state is reset before the step");
			Assert.That(pending, Does.Not.Contain("ChooseBuildLocation("), "K1: the pending visit never runs the classic search");
			Assert.That(pending, Does.Not.Contain("PlacementStillOwned"), "K3: its own ownership test");
		}

		// K3: AnywhereStillOwned does not depend on lane B's tracker (placementOwnAssets is null when lane B never ran).
		[Test]
		public void AnywhereOwnershipIsSeparateFromLaneBAndTurnsOffWithTheSwitches()
		{
			var lane = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.PerfBbLaneC.cs");
			var owned = Section(lane, "bool AnywhereStillOwned(", "// K1: the pending visit.");
			Assert.That(owned, Does.Not.Contain("PlacementStillOwned"));
			Assert.That(owned, Does.Not.Contain("placementOwnAssets"));
			Assert.That(owned, Does.Contain("OwnsAnywhere(OneScanOn, PlaceAnywhereOn || entry.RefineryReleased,"));
			Assert.That(owned, Does.Contain("RelocationHoldConyard"), "K5: the relocation hold");
			Assert.That(owned, Does.Contain("RefinerySearchOwns(entry.Item)"), "K5: the refinery search owns the item");
			Assert.That(owned, Does.Contain("DemandForQueuedItem(entry.ItemName, queue.Actor)"), "K5: the prebuild demand");
			Assert.That(owned, Does.Contain("TryGetBuildingLimit(entry.ItemName, out var limit)"), "K5: the building limit");
			Assert.That(owned, Does.Contain("LimitReached(AIUtils.CountBuildingByCommonName"), "K5: the limit is checked against the live count");
			Assert.That(owned, Does.Not.Contain("PerfBbLaneBArmed"), "K5: lane B's switch is not part of the ownership test");
			Assert.That(owned, Does.Not.Contain("ablatePlacementVisits"));
		}

		// K4: pending anywhere entries run outside ResumePlacementSearches' early return and refresh playerBuildings once per tick first.
		[Test]
		public void AnywhereEntriesResumeOutsideTheLaneBEarlyReturnAndRefreshTheBuildingList()
		{
			var lb = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.PerfBbLaneB.cs");
			var resumeLaneB = Section(lb, "void ResumePlacementSearches(IBot bot)", "bool ResumePlacement(");
			Assert.That(resumeLaneB, Does.Not.Contain("ResumePendingAnywhere"), "K4: not inside the lane B resume");

			var q = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(q, Does.Contain("ResumePlacementSearches(bot);\n\t\t\t\tResumePendingAnywhere(bot);\n\t\t\t\treturn;"),
				"the not-due sweep branch resumes both");

			var lane = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.PerfBbLaneC.cs");
			var resume = Section(lane, "void ResumePendingAnywhere(IBot bot)", "#if CAMEO_DEV_LOGGING");
			Assert.That(resume, Does.Contain("playerBuildings = world.ActorsHavingTrait<Building>().Where(a => a.Owner == player).ToArray();"));
			Assert.That(resume, Does.Contain("anywhereRefreshTick != world.WorldTick"), "refreshed once per tick");
		}

		// 2b: one PlaceAnywhere step per manager per tick (the stamp is per manager); the step sets it, the deferral reads it.
		[Test]
		public void OnePlaceAnywhereStepPerManagerPerTick()
		{
			var pa = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.PlaceAnywhere01.cs");
			var search = Section(pa, "(CPos? Cell, bool Complete) PlaceAnywhereSearch(", "// Decision-log line");
			Assert.That(search, Does.Contain("NotePlaceAnywhereStep();"), "the step stamps the manager");

			var lane = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.PerfBbLaneC.cs");
			Assert.That(lane, Does.Contain("void NotePlaceAnywhereStep() => paStepTick = world.WorldTick;"));
			Assert.That(lane, Does.Contain("PerfBbLaneCRules.DeferNewStep(OneScanOn,"));
			Assert.That(lane, Does.Contain("paStepTick == world.WorldTick);"));
		}

		// Rule: an entry exists only when the switch is armed, and a stale entry is dropped when it is off.
		[Test]
		public void EntriesExistOnlyWhenArmed()
		{
			var lane = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.PerfBbLaneC.cs");
			var keep = Section(lane, "void KeepPendingAnywhere(", "void DropPendingAnywhere(");
			Assert.That(keep, Does.Contain("if (!OneScanOn)"), "off in code: nothing is created");
			Assert.That(keep, Does.Contain("ReferenceEquals(entry.Item, item)"), "N1: the entry is reused for the same item");
		}

		// Classic stamp sites (design 02 section 1 and Workhorse Q2): READY 1578, bypass 1591 and crawl-yield 1627 in the queue manager; resume replan and completing AdvancePlacement in lane B.
		[Test]
		public void TheClassicStampSitesAreTheDesignedOnes()
		{
			var q = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(Regex.Matches(q, @"ChooseBuildLocation\(currentBuilding\.Item[^;]*;\n\s*NoteClassicScan\(queue\);").Count, Is.EqualTo(3),
				"READY, bypass and crawl-yield call sites");

			var lb = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.PerfBbLaneB.cs");
			Assert.That(Regex.Matches(lb, @"NoteClassicScan\(queue\);").Count, Is.EqualTo(2), "resume replan and the completing AdvancePlacement");
		}

		// K6: a cell found mid-pass drops the entry (Complete is false in that case), so no second PlaceBuilding is issued from the same pass.
		[Test]
		public void AFoundCellDropsTheEntry()
		{
			var q = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(q, Does.Contain("if (anywhere.Cell != null || anywhere.Complete)\n\t\t\t\t\tDropPendingAnywhere(queue);"));
			Assert.That(q, Does.Not.Contain("if (anywhere.Complete)\n\t\t\t\t\tDropPendingAnywhere(queue);"), "the Complete-only drop is gone");
		}

		// DEV timer on PlaceAnywhereSearch alone (Orchestrator point 1): compiled only under CAMEO_DEV_LOGGING.
		[Test]
		public void TheDevTimerWrapsThePlaceAnywhereCallAloneAndIsDevOnly()
		{
			var q = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			var timed = Section(q, "#if CAMEO_DEV_LOGGING\n\t\t\t\tvar paWatch", "if (anywhere.Cell != null || anywhere.Complete)");
			Assert.That(timed, Does.Contain("var anywhere = PlaceAnywhereSearch(currentBuilding, actorInfo, queue.Actor,\n\t\t\t\t\tobjectivePlan: objectivePlan, objectiveProvider: objectivePlacement ? objectiveProvider : null);"));
			Assert.That(timed, Does.Contain("PlaceAnywhereStepLog(currentBuilding.Item, paWatch.Elapsed.TotalMilliseconds);"));
			Assert.That(timed, Does.Not.Contain("ChooseBuildLocation("), "the timer covers the PlaceAnywhere call only");
		}
	}
}
