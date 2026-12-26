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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ENGINEER-SEARCH-COST-01 (row engineer_search_cost_01): late in the 12-bot game nearly every capture route search went over its 2,000 cells, three
	// times a tick from the same engineer. The three shortcuts must give the answers of the full work, so each one is compared with it here.
	[TestFixture]
	public sealed class EngineerSearchCost01Test
	{
		const int Side = 48;
		const int Approach = 6;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static HashSet<CPos> Ring(CPos target)
		{
			var ring = new HashSet<CPos>();
			for (var dx = -1; dx <= 1; dx++)
				for (var dy = -1; dy <= 1; dy++)
					if (dx != 0 || dy != 0)
						ring.Add(new CPos(target.X + dx, target.Y + dy));

			return ring;
		}

		// A search in the engine's form: no heuristic, the cost asked for every open neighbour, the goal test when a cell is taken from the queue.
		static List<CPos> Flood(CPos from, Func<CPos, bool> goal, HashSet<CPos> walls, Func<CPos, int> cost)
		{
			var queue = new PriorityQueue<CPos, (int, int)>();
			var best = new Dictionary<CPos, int> { [from] = 0 };
			var previous = new Dictionary<CPos, CPos>();
			var closed = new HashSet<CPos>();
			var order = 0;
			cost(from);
			queue.Enqueue(from, (0, order++));
			while (queue.TryDequeue(out var cell, out var key))
			{
				if (!closed.Add(cell))
					continue;

				if (goal(cell))
				{
					var path = new List<CPos> { cell };
					while (previous.TryGetValue(path[^1], out var before))
						path.Add(before);

					return path;
				}

				for (var dx = -1; dx <= 1; dx++)
					for (var dy = -1; dy <= 1; dy++)
					{
						var next = new CPos(cell.X + dx, cell.Y + dy);
						if ((dx == 0 && dy == 0) || next.X < 0 || next.Y < 0 || next.X >= Side || next.Y >= Side || closed.Contains(next) || walls.Contains(next))
							continue;

						var total = key.Item1 + (dx * dy != 0 ? 141 : 100) + cost(next);
						if (best.TryGetValue(next, out var known) && known <= total)
							continue;

						best[next] = total;
						previous[next] = cell;
						queue.Enqueue(next, (total, order++));
					}
			}

			return [];
		}

		[TestCase(true)]
		[TestCase(false)]
		public void ARepeatedSearchIsAlwaysOneThatEndsOverBudgetToo(bool approachFree)
		{
			var random = new Random(20261225);
			var repeats = 0;
			var others = 0;
			for (var round = 0; round < 60; round++)
			{
				var walls = new HashSet<CPos>();
				for (var i = 0; i < 250; i++)
					walls.Add(new CPos(random.Next(Side), random.Next(Side)));

				var threats = Enumerable.Range(0, 5).Select(_ => new CPos(random.Next(Side), random.Next(Side))).ToArray();
				int Danger(CPos cell) => threats.Sum(t => Math.Max(0, 8 - (cell - t).Length) * 1024);

				var from = new CPos(random.Next(Side), random.Next(Side));
				var limit = 100 + random.Next(300);
				var memo = new EngineerFloodMemo();
				var zone = approachFree ? Approach : -1;
				for (var n = 0; n < 8; n++)
				{
					var target = new CPos(random.Next(Side), random.Next(Side));
					var ring = Ring(target);
					int Cost(CPos cell) => approachFree && EngineerBotModule.InApproach(cell, target, Approach) ? 0 : Danger(cell);

					var repeated = memo.Repeats(10, 7, from, target, zone, limit, ring);
					if (!repeated)
						memo.Begin(10, 7, from, target, zone, limit);

					var real = new SafeRouteCA().RunSearch(new SafeRouteCA.Request(10, "rank", 0, null, limit, Cost,
						cost => Flood(from, ring.Contains, walls, cost), CountDistinct: true, FirstCost: repeated ? null : memo.Note));
					if (!repeated)
						memo.End(real.Status == SafeRouteCA.Status.Overrun);

					if (repeated)
					{
						repeats++;
						Assert.That(real.Status, Is.EqualTo(SafeRouteCA.Status.Overrun), $"round {round}, target {target}");
						Assert.That(real.Cells, Is.EqualTo(limit + 1), "the shortcut reports the same number of cells");
					}
					else
						others++;
				}
			}

			Assert.That(repeats, Is.GreaterThan(20), "the shortcut is used");
			Assert.That(others, Is.GreaterThan(60), "and real searches still run");
		}

		[Test]
		public void AnythingElseThanTheSameEngineerSourceTickAndLimitIsSearched()
		{
			var from = new CPos(2, 2);
			var near = new CPos(3, 2);
			var target = new CPos(40, 40);
			var other = new CPos(30, 40);
			var memo = new EngineerFloodMemo();
			Assert.That(memo.Repeats(10, 7, from, other, Approach, 1, Ring(other)), Is.False, "nothing recorded yet");

			memo.Begin(10, 7, from, target, Approach, 1);
			memo.Note(from, 0);
			memo.Note(near, 500);
			Assert.That(memo.Repeats(10, 7, from, other, Approach, 1, Ring(other)), Is.False, "the search has not ended");
			memo.End(true);
			Assert.That(memo.Repeats(10, 7, from, other, Approach, 1, Ring(other)), Is.True);
			Assert.That(memo.Repeats(11, 7, from, other, Approach, 1, Ring(other)), Is.False, "next tick");
			Assert.That(memo.Repeats(10, 8, from, other, Approach, 1, Ring(other)), Is.False, "another engineer");
			Assert.That(memo.Repeats(10, 7, near, other, Approach, 1, Ring(other)), Is.False, "another source");
			Assert.That(memo.Repeats(10, 7, from, other, -1, 1, Ring(other)), Is.False, "another approach rule");
			Assert.That(memo.Repeats(10, 7, from, other, Approach, 2, Ring(other)), Is.False, "another limit");
			Assert.That(memo.Repeats(10, 7, from, new CPos(3, 3), Approach, 1, Ring(new CPos(3, 3))), Is.False, "a goal cell was priced");
			Assert.That(memo.Repeats(10, 7, from, new CPos(8, 2), Approach, 1, Ring(new CPos(8, 2))), Is.False, "a dangerous cell would be free now");

			memo.Begin(10, 7, from, target, Approach, 1);
			memo.Note(from, 0);
			memo.End(false);
			Assert.That(memo.Repeats(10, 7, from, other, Approach, 1, Ring(other)), Is.False, "only an over-budget search is kept");
		}

		[Test]
		public void AKnownOverrunRunsNoSearchAndIsRememberedLikeARealOne()
		{
			var service = new SafeRouteCA();
			var request = new SafeRouteCA.Request(10, "rank", 0, null, 2000, _ => throw new InvalidOperationException("priced"),
				_ => throw new InvalidOperationException("searched"), OverrunHoldTicks: 300, MemoOwner: "family", OverrunKey: 7, KnownOverrun: true);
			var result = service.RunSearch(request);
			Assert.That(result.Status, Is.EqualTo(SafeRouteCA.Status.Overrun));
			Assert.That(result.Cells, Is.EqualTo(2001));
			Assert.That(service.OverrunHeld(11, "family", 7), Is.True);
			Assert.That(service.Used(10), Is.EqualTo(1), "it counts as a search, as before");
		}

		[Test]
		public void TheCountedListGivesTheSumOfTheFullList()
		{
			const int Radius = 8192;
			var random = new Random(7);
			var all = new EngineerDangerIndex<int>();
			all.Reset(Radius);
			for (var i = 0; i < 400; i++)
				all.Add(i, new WPos(random.Next(-20000, 60000), random.Next(-20000, 60000), random.Next(4) * 512));

			var counted = new EngineerDangerIndex<int>();
			counted.Reset(Radius);
			all.CopyTo(counted, 3, static (id, mod) => id % mod == 0);
			Assert.That(counted.Count, Is.EqualTo(134));
			for (var i = 0; i < 300; i++)
			{
				var centre = new WPos(random.Next(-20000, 60000), random.Next(-20000, 60000), 0);
				Assert.That(counted.Sum(centre, Radius, 0, static (_, _) => true), Is.EqualTo(all.Sum(centre, Radius, 3, static (id, mod) => id % mod == 0)));
			}
		}

		[Test]
		public void TheShortThreatTestAnswersLikeTheFullAreaCheck()
		{
			var random = new Random(11);
			var free = 0;
			for (var round = 0; round < 3000; round++)
			{
				var center = new CPos(random.Next(20, 100), random.Next(20, 100));
				var radius = random.Next(0, 13);
				var threats = Enumerable.Range(0, random.Next(0, 4)).Select(_ => new AreaThreat(
					new CPos(center.X + random.Next(-20, 21), center.Y + random.Next(-20, 21)), random.Next(4) * 100, random.Next(0, 16),
					random.Next(3) == 0, random.Next(3) == 0, random.Next(3) == 0, random.Next(3) == 0, 5)).ToList();
				var (samples, _) = VisibilityStamps.SampleCells(center, radius, [], VisibilityStamps.Ring(center, radius, 24));
				var full = VisibilityStamps.Summarize(false, 0, center, radius, samples, threats).ThreatValue == 0;
				Assert.That(VisibilityStamps.ThreatFree(center, radius, threats), Is.EqualTo(full), $"round {round}");
				if (full)
					free++;
			}

			Assert.That(free, Is.InRange(300, 2700), "both answers occur");
		}

		[Test]
		public void TheRowIsOffInCodeArmedInYamlAndTheFullWorkStaysBehindIt()
		{
			var row = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.SearchCost01.cs");
			Assert.That(row, Does.Contain("public readonly bool SearchCost = false;"));

			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			Assert.That(engineer, Does.Contain(": DangerIndexNow().Sum(center, Info.EnemyAvoidanceRadius.Length, capturer, DangerCounts);"));
			Assert.That(engineer, Does.Contain(": AreaMemory.Assess(t.Location, AvoidanceCells, [], null, world.WorldTick, Info.DropFreshTicks).ThreatValue == 0,"));
			Assert.That(engineer, Does.Contain("var flood = SearchCostOn && !sneakRear.HasValue && limit > 0 && visitLimit == 0;"), "never a sneak route or an unbounded search");

			// The shortcut is asked after the call slot and the overrun memory, so both count as before.
			var repeats = engineer.IndexOf("floodMemo.Repeats(", StringComparison.Ordinal);
			Assert.That(repeats, Is.GreaterThan(engineer.IndexOf("routes.TakeCallerSlot(tick, CaptureRouteCaller", StringComparison.Ordinal)));
			Assert.That(repeats, Is.GreaterThan(engineer.IndexOf("routes.OverrunHeld(tick, CaptureRouteCaller, pair)", StringComparison.Ordinal)));

			var player = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;
			Assert.That(player.Single(n => n.Key == "EngineerBotModule").Value.Nodes.Single(n => n.Key == "SearchCost").Value.Value, Is.EqualTo("true"));
		}
	}
}
