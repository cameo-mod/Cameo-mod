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
	// HARV-DOCK-QUEUE-01 (row harv_dock_queue_retreat; PT1219, CM_01 ruling 12-19). Pure maths of HarvSafeCA plus source pins of the glue and the row.
	[TestFixture]
	public sealed class HarvDockQueue01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void OnlyATruckAtItsDockKeepsTheExemptionAndOnlyForThePatience()
		{
			Assert.That(HarvSafeCA.DockExempt(true, 0, 300), Is.True, "docking at its dock, just hit");
			Assert.That(HarvSafeCA.DockExempt(true, 300, 300), Is.True, "exactly the patience: still exempt");
			Assert.That(HarvSafeCA.DockExempt(true, 301, 300), Is.False, "past the patience: the stuck truck retreats");
			Assert.That(HarvSafeCA.DockExempt(false, 0, 300), Is.False, "queued, not at the dock: retreats at once");
			Assert.That(HarvSafeCA.DockExempt(false, 10, 1200), Is.False, "queued stays a retreat at any patience");
		}

		[Test]
		public void EpisodesAreOneRowPerGapNotPerHit()
		{
			Assert.That(HarvSafeCA.NewEpisode(false, 0, 0), Is.True, "no open episode: a row");
			Assert.That(HarvSafeCA.NewEpisode(true, 100, 300), Is.False, "200 ticks after the last hit: the same episode");
			Assert.That(HarvSafeCA.NewEpisode(true, 100, 301), Is.True, "more than the gap: a new episode");
			Assert.That(HarvSafeCA.EpisodeGapTicks, Is.EqualTo(200));
		}

		[Test]
		public void TheLearnedPatienceHasItsPriorAndClamps()
		{
			Assert.That(HarvSafeCA.DockPatienceKnob, Is.EqualTo("harv.dock_patience_ticks"));
			Assert.That(HarvSafeCA.DockPatiencePrior, Is.EqualTo(300));
			Assert.That(HarvSafeCA.MinDockPatience, Is.EqualTo(60));
			Assert.That(HarvSafeCA.MaxDockPatience, Is.EqualTo(1200));
			Assert.That(HarvSafeCA.DockPatiencePrior, Is.InRange(HarvSafeCA.MinDockPatience, HarvSafeCA.MaxDockPatience));
			Assert.That(AblationIds.HarvDockQueueRetreat, Is.EqualTo("harv_dock_queue_retreat"));
		}

		[Test]
		public void EarlyEvacuationRequiresASafeReachableClearingAndKeepsTheOldRefusalOtherwise()
		{
			var row = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.HarvDockQueue01.cs");
			Assert.That(row, Does.Contain("exempt && HarvSafeReturnAOn && !HarvEarlyEscapeActive(ep.EarlyEscape, now)"));
			Assert.That(row, Does.Contain("if (exempt && !window.HasValue)"));
			var dockChoice = row.IndexOf("var toTarget = loaded", StringComparison.Ordinal);
			var clearing = row.IndexOf("StepClearOf(bot, self, host, requireSafe: true)", StringComparison.Ordinal);
			Assert.That(dockChoice, Is.GreaterThanOrEqualTo(0));
			Assert.That(clearing, Is.GreaterThan(dockChoice), "a loaded truck tries another safe dock first");
			Assert.That(row, Does.Contain("ep.EarlyEscape = window;"));
			Assert.That(row, Does.Contain("else if (loaded && HarvSafeReturnAOn && HarvEarlyEscapeActive(ep.EarlyEscape, now))"),
				"falling out of dock patience still leaves a loaded truck free to finish unloading");
			Assert.That(HarvesterBotModuleCA.HarvSameDangerEpisode(8378, 8378, 9908, 9555), Is.True,
				"loaded truck with one unsafe dock escapes once; a hit that renews this stamp keeps the old dock patience");
			Assert.That(HarvesterBotModuleCA.HarvSameDangerEpisode(8378, 8378, 9908, 9908), Is.False);
			Assert.That(HarvesterBotModuleCA.HarvSameDangerEpisode(8378, 9910, 11410, 9910), Is.False, "a new attack can open a fresh escape");
			Assert.That(row, Does.Contain("(!requireSafe || HarvReturnCellSafe(loc))"));
			Assert.That(row, Does.Contain("mobile.PathFinder.PathMightExistForLocomotorBlockedByImmovable("));
			Assert.That(row, Does.Contain("if (!IsValidRetreatLoc(retreatLoc) || requireSafe && !HarvestOrderMayIssue(self))"));
			Assert.That(row, Does.Contain("HarvDockRow(self, dock, \"retreat_refused\", ep, now, ref ep.LoggedRefused);"));
			Assert.That(new HarvesterBotModuleCAInfo().HarvSafeReturnA, Is.False);
			Assert.That(AblationIds.HarvSafeReturn01A, Is.EqualTo("harv_safe_return_01a"));
			var ai = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "packaging", "ai.yaml")).Replace("\r\n", "\n");
			Assert.That(ai, Does.Contain("\t\tHarvDockQueueRetreat: true\n\t\tHarvSafeReturnA: true\n\t\tHarvSafeReturnB: true\n\t\tRequiresCondition: genericbot"));
		}

		[Test]
		public void TheRowIsOffByDefaultAndArmedInTheGenericBlock()
		{
			var module = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs");
			Assert.That(module, Does.Contain("public readonly bool HarvDockQueueRetreat = false;"), "Info default false");
			Assert.That(module, Does.Contain("public readonly int HarvDockNearCells = 3;"));

			var glue = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.HarvSafe01.cs");
			Assert.That(glue, Does.Contain("if (HarvDockQueueRowOn)\n\t\t\t\treturn HarvDockRetreat(bot, self, dockClientManager, now);"), "the row owns the dock cases");
			Assert.That(glue, Does.Contain("HarvSafeRefusal(self, \"dock_reserved\");"), "row off: the old refusal, as before");
			Assert.That(glue, Does.Contain("HarvDockForget(self);"), "a truck that dies under attack ends its episode");

			var row = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.HarvDockQueue01.cs");
			Assert.That(row, Does.Contain("bool HarvDockQueueRowOn => Info.HarvDockQueueRetreat && HarvSafeOn && !ablateHarvDockQueue.Off(player, AblationIds.HarvDockQueueRetreat);"));
			Assert.That(row, Does.Contain("RefineryLearn.Resolve(harvSafeKnobs, HarvSafeCA.DockPatienceKnob"), "the patience is learned");
			Assert.That(row, Does.Contain("ClosestDock(host ?? (spent ? ep.Dock : null), forceEnter: true, ignoreOccupancy: true)"), "the dock the truck may not return to");
			Assert.That(row, Does.Contain("if (changed)\n\t\t\t\t\tep.HostChanges++;"), "one dock change per episode is counted");
			Assert.That(row, Does.Contain("bool StepClearOf("), "the step-clear fallback when no other dock may be used");
			Assert.That(row, Does.Contain("HarvDockRow(self, dock, \"retreat\", ep, now, ref ep.LoggedMoved);"), "a log row only when an order is issued");
			Assert.That(row, Does.Contain("harvDockEpisodes.Remove(id);"), "the episode map is pruned");
			Assert.That(row, Does.Not.Contain("harvEpisodeTick"), "no unused DEV field outside the logging");

			var ai = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "packaging", "ai.yaml")).Replace("\r\n", "\n");
			Assert.That(ai, Does.Contain("\t\tHarvDockQueueRetreat: true\n"), "armed in the generic block (USER: arm all)");
			Assert.That(row, Does.Contain("WDist.FromCells(Info.HarvDockNearCells).Length"), "the near radius is read from Info");
		}
	}
}
