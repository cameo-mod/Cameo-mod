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
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// UB-PICK-STATIC-01 (Orchestrator 12-13, "build candidate pools once per tick per queue, not per visit"): the roll's sorted buildable list
	// is built once per world tick per queue. These pins keep the roll on the cached list and the cache keyed by queue and world tick.
	[TestFixture]
	public sealed class UbPickStaticTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheRollReadsTheOncePerTickSortedPool()
		{
			var u = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(u, Does.Contain("foreach (var a in RollBuildableSorted(queue))"));
			Assert.That(u, Does.Not.Contain("foreach (var a in queue.BuildableItems().OrderBy(b => b.Name, StringComparer.Ordinal))"),
				"the per-visit sort of the buildable list is gone from the roll");
		}

		[Test]
		public void TheCachedPoolIsKeyedByQueueAndWorldTick()
		{
			var u = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(u, Does.Contain("ConditionalWeakTable<ProductionQueue, RollBuildableCache>"));
			Assert.That(u, Does.Contain("rollBuildableCache.GetValue(q, _ => new RollBuildableCache());"));
			Assert.That(u, Does.Contain("if (entry.Sorted == null || entry.Tick != world.WorldTick)"));
		}
	}
}
