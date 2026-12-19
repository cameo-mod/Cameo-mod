#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is made available under the GNU General Public License
 * version 3 or any later version. See COPYING for details.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-UB-01 N6 (UNIFIED_PERF_CONSOLIDATION_PLAN_01 c24b98be): the UnitBuilder queue walks and their helpers read the shared per-tick queue array
	// (AIUtils.SharedQueues, one ActorsWithTrait<ProductionQueue> per tick for every bot) instead of walking every player's queues again.
	// Exact and behaviour-preserving: the same (actor, queue) pairs in the same order, each caller still filters by owner itself.
	[TestFixture]
	public sealed class PerfUbSharedQueuesTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		[TestCase("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs", 3)]
		[TestCase("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvesterTarget.cs", 2)]
		[TestCase("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.NwPaygo.cs", 2)]
		[TestCase("mods/CA/Traits/BotModules/BotModuleLogic/SpendCommitmentsCA.cs", 1)]
		[TestCase("mods/CA/Traits/BotModules/BotModuleLogic/StorageAdmissionObservation.cs", 1)]
		[TestCase("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.ProdCap01.cs", 1)]
		public void TheQueueWalksReadTheSharedPerTickArray(string file, int sites)
		{
			var text = Source(file);
			Assert.That(text, Does.Not.Contain("ActorsWithTrait<ProductionQueue>"), "no second whole-world queue walk in " + file);
			Assert.That(text, Does.Not.Contain("ActorsHavingTrait<ProductionQueue>"), file);
			Assert.That(Count(text, "AIUtils.SharedQueues(world)"), Is.EqualTo(sites), file);
		}

		[Test]
		public void TheSharedArrayIsPerTickAndPerWorld()
		{
			var utils = Source("mods/CA/AIUtils.cs");
			Assert.That(utils, Does.Contain("ConditionalWeakTable<World, QueueSnapshot> QueueSnapshots"));
			Assert.That(utils, Does.Contain("QueueSnapshots.GetValue(world, static _ => new QueueSnapshot())"));
			Assert.That(utils, Does.Contain("if (snapshot.Queues == null || snapshot.Tick != world.WorldTick)"));
			Assert.That(utils, Does.Contain("snapshot.Queues = world.ActorsWithTrait<ProductionQueue>().ToArray();"), "the same pairs, in the same order, as the walks it replaces");
		}
	}
}
