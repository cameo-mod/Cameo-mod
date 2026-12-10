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
