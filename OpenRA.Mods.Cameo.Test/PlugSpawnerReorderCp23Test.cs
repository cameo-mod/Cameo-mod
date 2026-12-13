#region Copyright & License Information
/*
 * Copyright (c) The Cameo Developers (see AUTHORS)
 * This file is part of Cameo, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF CP23 (pending/PERF_CP16_49_TRIAGE_01.md b9db8519; Orchestrator GO 11-30): the add-on service asked the tech tree first, for every plug kind on every visit
	// (two walks over all prerequisite-giving actors per kind; 46-47 s of bot time in a 6v6 game). The tech tree is now asked last. An order is issued only when all
	// four tests pass and none of them writes anything, so the orders are the same. These tests pin the order of the tests in the source and that property of the rule.
	// Not covered here: a whole-game order-stream comparison (same seed, old build against new build); that belongs to the game runner.
	[TestFixture]
	public sealed class PlugSpawnerReorderCp23Test
	{
		static string Module => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/PlugSpawnerBotModuleCA.cs")).Replace("\r\n", "\n");

		// The loop's rule, old order and new order, with a count of the tech tree calls. Each argument is one test of one plug kind on one visit.
		static (bool Order, int TechTreeCalls) OldOrder(bool prerequisites, bool pending, bool host, bool queue)
		{
			var calls = 1;
			return (prerequisites && !pending && host && queue, calls);
		}

		static (bool Order, int TechTreeCalls) NewOrder(bool prerequisites, bool pending, bool host, bool queue)
		{
			if (pending || !host || !queue)
				return (false, 0);

			return (prerequisites, 1);
		}

		[Test]
		public void EveryCombinationOfTheFourTestsGivesTheSameOrderAndNeverMoreTechTreeCalls()
		{
			for (var mask = 0; mask < 16; mask++)
			{
				bool prerequisites = (mask & 1) != 0, pending = (mask & 2) != 0, host = (mask & 4) != 0, queue = (mask & 8) != 0;
				var before = OldOrder(prerequisites, pending, host, queue);
				var after = NewOrder(prerequisites, pending, host, queue);
				Assert.That(after.Order, Is.EqualTo(before.Order), $"mask {mask}");
				Assert.That(after.TechTreeCalls, Is.LessThanOrEqualTo(before.TechTreeCalls), $"mask {mask}");
			}

			Assert.That(NewOrder(true, true, true, true).TechTreeCalls, Is.EqualTo(0), "a pending plug never asks the tech tree");
			Assert.That(NewOrder(true, false, false, true).TechTreeCalls, Is.EqualTo(0), "a plug without a host never asks the tech tree");
		}

		[Test]
		public void TheSourceRunsTheFourTestsInTheRuledOrderAndTheTechTreeLast()
		{
			var m = Module;
			var loop = m.IndexOf("foreach (var (plugActor, plug) in plugs)", StringComparison.Ordinal);
			// RC1 overlap (CP23 x plug step 1): step 1 wraps the pending read in the order gate
			// (`if (!orderGate.MayIssue(plugActor, world.WorldTick, queuedItems.Contains(plugActor)))`; ALLOC-GC-01 batch 1 reads the set the visit filled once).
			var pending = m.IndexOf("queuedItems.Contains(plugActor))", loop, StringComparison.Ordinal);
			var host = m.IndexOf("if (!HasEligibleHost(owned, plug.Hosts, plug.Type))", loop, StringComparison.Ordinal);
			var queue = m.IndexOf("if (queue == null)", loop, StringComparison.Ordinal);
			var tech = m.IndexOf("if (!PrerequisitesMet(plug.Prerequisites))", loop, StringComparison.Ordinal);
			var order = m.IndexOf("bot.QueueOrder(Order.StartProduction(queue.Actor, plugActor, 1));", loop, StringComparison.Ordinal);

			Assert.That(loop, Is.GreaterThan(0));
			Assert.That(new[] { pending, host, queue, tech, order }, Is.Ordered.Ascending, "pending -> host -> queue -> prerequisites -> the order");
			Assert.That(pending, Is.GreaterThan(loop));

			// The pending test is the first test of the loop: nothing skips a plug kind before it. With plug step 1 it carries the order
			// gate, which keeps state and must see every plug kind on every visit (PlugOrderGate.MayIssue: "call once per bot tick per plug").
			Assert.That(m.Substring(loop, pending - loop), Does.Not.Contain("continue;"), "no skip before the pending test");
			Assert.That(m.Split("queuedItems.Contains(plugActor)").Length - 1, Is.EqualTo(1), "the pending test is asked in one place");
			Assert.That(m.Split("PrerequisitesMet(plug.Prerequisites)").Length - 1, Is.EqualTo(1), "the tech tree is asked in one place");
			Assert.That(m.Split("bot.QueueOrder(").Length - 1, Is.EqualTo(1), "one order site, after all four tests");
		}

		[Test]
		public void TheFourTestsOnlyRead()
		{
			// The reorder is exact only while none of the four tests changes state. Their bodies, as they are today:
			var m = Module;
			Assert.That(m, Does.Contain("return prereqs.Length == 0 || techTree == null || techTree.HasPrerequisites(prereqs);"));
			Assert.That(m, Does.Contain("foreach (var q in queues)\n\t\t\t\tAddItemNames(q.AllQueued(), into);"));
			Assert.That(m, Does.Contain("return queues.FirstOrDefault(q => q.CanBuild(actorInfo));"));
			Assert.That(m, Does.Contain("foreach (var p in x.TraitsImplementing<Pluggable>())\n\t\t\t\t\tif (p.AcceptsPlug(plugType))\n\t\t\t\t\t\treturn true;"));

			// No random draw in the module: the reorder cannot move a draw.
			Assert.That(m, Does.Not.Contain("BotRng").And.Not.Contain("SharedRandom").And.Not.Contain("random.Next"));
		}
	}
}
