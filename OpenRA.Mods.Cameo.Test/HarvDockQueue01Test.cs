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
		public void TheRowIsOffByDefaultAndArmedInTheGenericBlock()
		{
			var module = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs");
			Assert.That(module, Does.Contain("public readonly bool HarvDockQueueRetreat = false;"), "Info default false");
			Assert.That(module, Does.Contain("public readonly int HarvDockNearCells = 3;"));

			var glue = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.HarvSafe01.cs");
			Assert.That(glue, Does.Contain("if (DockReservedExempt(self, dockClientManager, now))"), "the dock-reserved exemption goes through the row");
			Assert.That(glue, Does.Contain("HarvDockRow(self, dockClientManager, \"queue_retreat\", now);"), "a queued truck is logged as it retreats");
			Assert.That(glue, Does.Contain("RetreatToDock(bot, self, dockClientManager, queuedAt);"), "a queued truck retreats to another dock, not its own queue");
			Assert.That(module, Does.Contain("var dock = dockClientManager.ClosestDock(ignoreHost, forceEnter: true, ignoreOccupancy: true);"), "the ignored host is the reserved one");

			var row = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.HarvDockQueue01.cs");
			Assert.That(row, Does.Contain("bool HarvDockQueueRowOn => Info.HarvDockQueueRetreat && HarvSafeOn && !ablateHarvDockQueue.Off(player, AblationIds.HarvDockQueueRetreat);"));
			Assert.That(row, Does.Contain("if (!HarvDockQueueRowOn)\n\t\t\t\treturn true;"), "row off: the old exemption, as before");
			Assert.That(row, Does.Contain("RefineryLearn.Resolve(harvSafeKnobs, HarvSafeCA.DockPatienceKnob"), "the patience is learned");
			Assert.That(row, Does.Contain("WDist.FromCells(Info.HarvDockNearCells).Length"), "the near radius is read from Info");
		}
	}
}
