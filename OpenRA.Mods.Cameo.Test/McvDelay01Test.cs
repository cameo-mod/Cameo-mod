#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>MCV-DELAY-01: a paygo MCV (mcv_paygo) skips the paygo gates but keeps its unit delay, the same test an ordinary request uses.</summary>
	[TestFixture]
	public sealed class McvDelay01Test
	{
		[Test]
		public void PaygoMcvBeforeItsDelayEndsIsRefused()
		{
			Assert.That(McvPaygoCA.DelayRunning(1000, 100, 500), Is.True, "an MCV under mcv_paygo before its delay ends is refused");
			Assert.That(McvPaygoCA.DelayRunning(1000, 100, 999), Is.True, "one tick before the end is still refused");
		}

		[Test]
		public void PaygoMcvAtOrAfterItsDelayEndsIsAllowed()
		{
			Assert.That(McvPaygoCA.DelayRunning(1000, 100, 1000), Is.False, "on the end tick the delay has ended");
			Assert.That(McvPaygoCA.DelayRunning(1000, 100, 5000), Is.False);
		}

		[Test]
		public void DelayIsScaledByTheModifierAsOrdinaryRequestsAre()
		{
			Assert.That(McvPaygoCA.DelayRunning(1000, 50, 499), Is.True, "half modifier: the delay is 500 ticks");
			Assert.That(McvPaygoCA.DelayRunning(1000, 50, 500), Is.False);
			Assert.That(McvPaygoCA.DelayRunning(0, 100, 0), Is.False, "no delay");
		}

		[Test]
		public void PaygoMcvBranchReadsTheUnitDelayAndOrdinaryGateSharesIt()
		{
			var nwPaygo = ReadSource("OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.NwPaygo.cs");
			Assert.That(nwPaygo, Does.Contain("if (paygoMcv)\n\t\t\t\treturn !(UnitDelayRunning(name) || BuildingDelayRunning(name));"),
				"a paygo MCV returns true only when neither its unit nor its building delay is running");
			Assert.That(nwPaygo, Does.Contain("bool UnitDelayRunning(string name) =>"), "one definition of the delay test");

			var unitBuilder = ReadSource("OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(unitBuilder, Does.Contain("if (UnitDelayRunning(name))\n\t\t\t\treturn \"delay\";"),
				"the ordinary ShouldBuild gate reads the same delay test");
			Assert.That(nwPaygo, Does.Contain("return !(HarvesterTargetOn && HarvesterOverCap(name));"),
				"the paygo harvester keeps its over-cap guard");
		}

		[Test]
		public void PaygoMcvHonoursTheBuildingDelayThroughTheQueuesOwnTest()
		{
			var nwPaygo = ReadSource("OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.NwPaygo.cs");
			Assert.That(nwPaygo, Does.Contain("bool BuildingDelayRunning(string name) => baseBuilder != null && baseBuilder.BuildingDelayRunning(name);"),
				"the MCV path asks the base builder, which owns BuildingDelays");

			var builderBase = ReadSource("OpenRA.Mods.CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(builderBase, Does.Contain("public bool BuildingDelayRunning(string name)"), "the base builder forwards the test");
			Assert.That(builderBase, Does.Contain("builders?.FirstOrDefault(m => m != null)"), "any queue manager answers: they share Info and the modifier");

			var queue = ReadSource("OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(queue, Does.Contain("public bool BuildingDelayRunning(string name) =>"), "one definition of the BuildingDelays test");
			Assert.That(queue, Does.Contain("BaseBuilderQueueEvalCA.StillDelayed(KnobTicks(delay * buildingDelayModifier / 100, name), world.WorldTick);"),
				"the same scaled, knob-adjusted test the queue applies");
			Assert.That(queue, Does.Contain("var delayed = BuildingDelayRunning(name);"), "the queue gate reads that one test");
		}

		[Test]
		public void QueuedPaygoMcvRouteRefusesOnTheSameDelays()
		{
			// The queued route (TryServePaygoRequests -> McvPaygoAdmitsNow -> TryStartPaygoRequest) reaches the start without BuildUnit's veto, so it carries its own check before the start.
			var nwPaygo = ReadSource("OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.NwPaygo.cs");
			var block = nwPaygo.Substring(nwPaygo.IndexOf("if (McvPaygoOn)", StringComparison.Ordinal));
			var admits = block.IndexOf("if (!McvPaygoAdmitsNow(intent.Name))", StringComparison.Ordinal);
			var veto = block.IndexOf("if (UnitDelayRunning(intent.Name) || BuildingDelayRunning(intent.Name))", StringComparison.Ordinal);
			var start = block.IndexOf("if (TryStartPaygoRequest(bot, intent))", StringComparison.Ordinal);
			Assert.That(admits, Is.GreaterThan(0), "the queued MCV loop admits by McvPaygoAdmitsNow first");
			Assert.That(veto, Is.GreaterThan(admits), "the delay veto follows the MCV admission test");
			Assert.That(start, Is.GreaterThan(veto), "and comes before the start: a delayed MCV is never ordered");
			Assert.That(block.Substring(veto, 120), Does.Contain("continue;"), "a refused intent is skipped, not started");
		}

		[Test]
		public void RebuildMcvWaitsForItsDelayThenStarts()
		{
			// TryRebuildMcv starts an MCV only when the delay test is clear: with no yard, the 5000-tick delay runs until tick 5000.
			Assert.That(McvPaygoCA.DelayRunning(5000, 100, 0), Is.True, "no yard at tick 0: the MCV waits");
			Assert.That(McvPaygoCA.DelayRunning(5000, 100, 4999), Is.True, "one tick before the delay ends: still waits");
			Assert.That(McvPaygoCA.DelayRunning(5000, 100, 5000), Is.False, "on the end tick the rebuild may start");
		}

		[Test]
		public void RebuildMcvReadsTheSameDelayTestsBeforeItsOrder()
		{
			var unitBuilder = ReadSource("OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			var start = unitBuilder.IndexOf("void TryRebuildMcv(IBot bot)", StringComparison.Ordinal);
			var end = unitBuilder.IndexOf("// UQ-02 BuildLimit gap", start, StringComparison.Ordinal);
			var rebuild = unitBuilder.Substring(start, end - start);
			var veto = rebuild.IndexOf("if (UnitDelayRunning(bestItem.Name) || BuildingDelayRunning(bestItem.Name))", StringComparison.Ordinal);
			var order = rebuild.IndexOf("bot.QueueOrder(Order.StartProduction(best.Actor, bestItem.Name, 1));", StringComparison.Ordinal);
			Assert.That(veto, Is.GreaterThan(0), "the rebuild checks the same delay tests as a paygo MCV");
			Assert.That(order, Is.GreaterThan(veto), "and checks them before it orders the MCV");
			Assert.That(rebuild.IndexOf("return;", veto, StringComparison.Ordinal), Is.GreaterThan(veto).And.LessThan(order), "a delayed rebuild is refused, not started");
		}

		static string ReadSource(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "the repo root (mod.config) is found above the test output");
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}
	}
}
