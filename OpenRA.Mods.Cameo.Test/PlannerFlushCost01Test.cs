// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PLANNER-FLUSH-COST-01: the kept near-tile count and keys must be the ones a full read gives, whatever is built, lost, reordered or replaced.
	[TestFixture]
	public sealed class PlannerFlushCost01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/", file)).Replace("\r\n", "\n");

		static RefineryFlushNear.Near Full(IReadOnlyCollection<CPos> cells, IReadOnlyList<CPos> tiles, int margin)
		{
			var near = new List<CPos>();
			RefineryFlushSites.NearTiles(cells, tiles, margin, near);
			return new RefineryFlushNear.Near(near.Count, RefineryFlushSites.CellsKeyOf(cells), RefineryFlushSites.CellsKeyOf(near));
		}

		static List<CPos> Cells(Random random, int count, int size) =>
			Enumerable.Range(0, count).Select(_ => new CPos(random.Next(size), random.Next(size))).ToList();

		[Test]
		public void EveryAnswerIsTheOneAFullReadGives()
		{
			var random = new Random(20261224);
			for (var game = 0; game < 20; game++)
			{
				var size = game % 2 == 0 ? 16 : 80;
				var kept = new RefineryFlushNear();
				var fields = Enumerable.Range(0, 8).Select(i => (IReadOnlyCollection<CPos>)Cells(random, i * 3, size)).ToList();
				var tiles = new List<CPos>();
				var margin = 9;
				for (var step = 0; step < 60; step++)
				{
					switch (random.Next(8))
					{
						case 0:
							tiles.AddRange(Cells(random, 1 + random.Next(9), size));
							break;
						case 1:
							if (tiles.Count > 0)
								tiles.RemoveRange(0, 1 + random.Next(tiles.Count));
							break;
						case 2:
							tiles.Reverse();
							break;
						case 3:
							// One lost and one built between two replans: the count stays.
							if (tiles.Count > 0)
								tiles[random.Next(tiles.Count)] = new CPos(random.Next(size), random.Next(size));
							break;
						case 4:
							fields[random.Next(fields.Count)] = Cells(random, random.Next(20), size);
							break;
						case 5:
							margin = 7 + random.Next(4);
							break;
					}

					kept.UseTiles(tiles);
					for (var f = 0; f < fields.Count; f++)
						Assert.That(kept.Read(f, fields[f], margin), Is.EqualTo(Full(fields[f], tiles, margin)), $"game {game}, step {step}, field {f}");
				}
			}
		}

		[Test]
		public void OnlyAChangeReadsAFieldAgain()
		{
			var kept = new RefineryFlushNear();
			var field = new List<CPos> { new(10, 10), new(11, 10) };
			var other = new List<CPos> { new(40, 40) };
			var tiles = new List<CPos> { new(8, 10), new(30, 30) };
			kept.UseTiles(tiles);
			kept.Read(1, field, 4);
			kept.Read(2, other, 4);
			Assert.That(kept.Reads, Is.EqualTo(2));

			// The next replan brings a new list with the same tiles.
			kept.UseTiles(new List<CPos>(tiles));
			Assert.That(kept.Read(1, field, 4).Count, Is.EqualTo(1));
			Assert.That(kept.Read(2, other, 4).Count, Is.EqualTo(0));
			Assert.That(kept.Reads, Is.EqualTo(2), "nothing changed");

			// The caller's own list changes in place.
			tiles.Add(new CPos(12, 10));
			kept.UseTiles(tiles);
			Assert.That(kept.Read(1, field, 4).Count, Is.EqualTo(2));
			Assert.That(kept.Reads, Is.EqualTo(3), "new tiles");
			Assert.That(kept.Read(1, field, 0).Count, Is.EqualTo(0));
			Assert.That(kept.Reads, Is.EqualTo(4), "another margin");
			Assert.That(kept.Read(1, new List<CPos> { new(30, 29) }, 4).Count, Is.EqualTo(1));
			Assert.That(kept.Reads, Is.EqualTo(5), "another field under the same key");
		}

		[Test]
		public void ThePlannerReadsTheTilesOnlyForARebuild()
		{
			var flush = Source("ExpansionPlannerBotModule.RefineryFlush.cs");
			var use = flush.IndexOf("flushNear.UseTiles(buildingTiles);", StringComparison.Ordinal);
			var firstStep = flush.IndexOf("budget -= FlushPrepareAndStep", StringComparison.Ordinal);
			Assert.That(use, Is.GreaterThanOrEqualTo(0));
			Assert.That(use, Is.LessThan(firstStep), "the tiles of this replan before the first field");

			var gate = flush.IndexOf("if (flushSites.WouldRebuild(key, cellsKey, frontierKey))", StringComparison.Ordinal);
			var spent = flush.IndexOf("flushPreparesLeft--;", StringComparison.Ordinal);
			var scan = flush.IndexOf("RefineryFlushSites.NearTiles(cells, buildingTiles, flushNearMargin, flushNearScratch);", StringComparison.Ordinal);
			var prepare = flush.IndexOf("flushSites.Prepare(key, cells, cellsKey, flushNearScratch, frontierKey, flushAdjacent);", StringComparison.Ordinal);
			Assert.That(gate, Is.GreaterThan(flush.IndexOf("var near = flushNear.Read(key, cells, flushNearMargin);", StringComparison.Ordinal)));
			Assert.That(spent, Is.GreaterThan(gate));
			Assert.That(scan, Is.GreaterThan(spent), "a rebuild reads the tiles after its budget test");
			Assert.That(prepare, Is.GreaterThan(scan), "and before Prepare");
		}
	}
}
