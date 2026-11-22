#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>RR-DROP-FIX-01 second commit: BaseBuilder BuildingIntervals are absolute due ticks (source pins; the pure rule is IntervalGateTest).</summary>
	[TestFixture]
	public sealed class BuildingIntervalSourceTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Manager = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs";

		[Test]
		public void TheOnlyPerCallDecrementIsInsideTheAblatedBranch()
		{
			var lines = Source(Manager).Split('\n');
			var decrements = Enumerable.Range(0, lines.Length).Where(i => lines[i].Contains("activeBuildingIntervals[i.Key]--")).ToList();
			Assert.That(decrements, Has.Count.EqualTo(1));

			var guard = lines.Skip(decrements[0] - 4).Take(4).Select(l => l.Trim());
			Assert.That(guard, Does.Contain("if (!BuildingIntervalAbsolute)"));
		}

		[Test]
		public void TheIntervalIsStoredAsADueTickAndReadThroughTheGate()
		{
			var text = Source(Manager);
			Assert.That(text, Does.Contain("buildingIntervalGate.Set(name, world.WorldTick, ticks);"));
			Assert.That(text, Does.Contain("BuildingIntervalAbsolute ? buildingIntervalGate.Blocks(name, world.WorldTick) : activeBuildingIntervals.ContainsKey(name)"));
			Assert.That(text, Does.Contain("bool BuildingIntervalAbsolute => !ablateBuildingInterval.Off(player, AblationIds.RrBuildingInterval);"));
		}
	}
}
