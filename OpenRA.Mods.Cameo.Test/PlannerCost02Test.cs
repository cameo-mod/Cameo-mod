// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// PLANNER-COST-02: the memo carries the nearest-tile distances over a change of the base. Whatever was built or lost, every distance and every claim order must be the one a
	// full measurement gives.
	[TestFixture]
	public sealed class PlannerCost02Test
	{
		static readonly Type MemoType = typeof(ExpansionPlannerBotModule).GetNestedType("ClaimDistanceMemo", BindingFlags.Public | BindingFlags.NonPublic);

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/", file)).Replace("\r\n", "\n");

		static (int[] Anchors, int[] Fields) Get(object memo, int version, IReadOnlyList<CPos> anchors, IReadOnlyList<IReadOnlyCollection<CPos>> fields, IReadOnlyList<CPos> tiles) =>
			((int[], int[]))MemoType.GetMethod("Get").Invoke(memo, new object[] { version, anchors, fields, fields.Count, tiles });

		// The loops before PLANNER-COST-01, one root per pair.
		static int OldNearest(IEnumerable<CPos> from, IReadOnlyList<CPos> tiles)
		{
			var nearest = int.MaxValue;
			foreach (var cell in from)
				foreach (var tile in tiles)
					nearest = Math.Min(nearest, (tile - cell).Length);

			return nearest;
		}

		static void AssertDistances(object memo, int version, IReadOnlyList<CPos> anchors, IReadOnlyList<IReadOnlyCollection<CPos>> fields, IReadOnlyList<CPos> tiles, string step)
		{
			var (anchorDistances, fieldDistances) = Get(memo, version, anchors, fields, tiles);
			Assert.That(anchorDistances, Is.EqualTo(anchors.Select(a => OldNearest(new[] { a }, tiles)).ToArray()), step);
			Assert.That(fieldDistances, Is.EqualTo(fields.Select(f => f == null ? int.MaxValue : OldNearest(f, tiles)).ToArray()), step);
		}

		// The claim order with the memo, or without one: the order, the tiers and the four counts as text.
		static string Order(object memo, int version, CPos[] anchors, int[] anchorField, IReadOnlyList<IReadOnlyCollection<CPos>> fields, CPos[] refineries, List<CPos> tiles,
			bool[] blocked, bool[] committed, CPos? near)
		{
			var core = typeof(ExpansionPlannerBotModule).GetMethod("ClaimOrderCore", BindingFlags.NonPublic | BindingFlags.Static);
			var values = new Dictionary<string, object>
			{
				["distanceMemo"] = memo, ["geometryVersion"] = version, ["anchorCells"] = anchors, ["anchorField"] = anchorField, ["fieldCells"] = fields,
				["refineries"] = refineries, ["buildingTiles"] = tiles, ["serveRadiusCells"] = 8, ["reachCells"] = 14,
				["blocked"] = (Func<int, bool>)(a => blocked[a]), ["committed"] = (Func<int, bool>)(a => committed[a]), ["near"] = near,
			};

			var parameters = core.GetParameters();
			var arguments = parameters.Select(p => values.GetValueOrDefault(p.Name)).ToArray();
			var order = (List<int>)core.Invoke(null, arguments);
			var outs = parameters.Select((p, i) => p.IsOut ? p.Name + "=" + (arguments[i] is int[] tiers ? string.Join(",", tiers) : arguments[i]) : null).Where(s => s != null);
			return string.Join(",", order) + " | " + string.Join(" ", outs);
		}

		static CPos Cell(Random random, int size) => new(random.Next(size), random.Next(size));

		static CPos[] Building(Random random, int size)
		{
			var corner = Cell(random, size);
			var width = 1 + random.Next(3);
			return Enumerable.Range(0, width * width).Select(i => corner + new CVec(i % width, i / width)).ToArray();
		}

		[Test]
		public void RandomBuildingAndLosingGivesTheOldDistancesAndTheOldOrder()
		{
			var random = new Random(20261224);
			for (var game = 0; game < 24; game++)
			{
				// A small map makes equal distances, overlaps and distance 0 common.
				var size = game % 2 == 0 ? 14 : 70;
				var fields = Enumerable.Range(0, 6).Select(_ => (IReadOnlyCollection<CPos>)Enumerable.Range(0, 1 + random.Next(20)).Select(i => Cell(random, size)).ToArray()).ToList();
				fields[5] = Array.Empty<CPos>();
				var anchors = Enumerable.Range(0, 12).Select(_ => Cell(random, size)).ToArray();
				var anchorField = Enumerable.Range(0, 12).Select(a => a % 6).ToArray();
				var refineries = Enumerable.Range(0, random.Next(4)).Select(_ => Cell(random, size)).ToArray();
				var memo = Activator.CreateInstance(MemoType);
				var orderMemo = Activator.CreateInstance(MemoType);
				var buildings = new List<CPos[]>();
				var version = 0;
				for (var step = 0; step < 50; step++)
				{
					switch (random.Next(10))
					{
						case 0:
							buildings.Clear();
							break;
						case 1:
						case 2:
						case 3:
							if (buildings.Count > 0)
								buildings.RemoveAt(random.Next(buildings.Count));
							break;
						case 4:
							// One lost and one built between two visits.
							if (buildings.Count > 0)
								buildings[random.Next(buildings.Count)] = Building(random, size);
							break;
						case 5:
							// The same base in another order.
							buildings.Reverse();
							break;
						case 6:
							// A mined-out or changed field: other targets.
							fields[random.Next(5)] = Enumerable.Range(0, 1 + random.Next(20)).Select(i => Cell(random, size)).ToArray();
							break;
						default:
							buildings.Add(Building(random, size));
							buildings.Add(Building(random, size));
							break;
					}

					if (random.Next(3) == 0)
						version++;

					var tiles = buildings.SelectMany(b => b).ToList();
					var name = $"game {game}, step {step}";
					AssertDistances(memo, version, anchors, fields, tiles, name);

					// Reservations and parked anchors change on every visit and are never kept.
					var blocked = anchors.Select(_ => random.Next(4) == 0).ToArray();
					var committed = anchors.Select(_ => random.Next(6) == 0).ToArray();
					var near = random.Next(3) == 0 ? Cell(random, size) : (CPos?)null;
					Assert.That(Order(orderMemo, version, anchors, anchorField, fields, refineries, tiles, blocked, committed, near),
						Is.EqualTo(Order(null, version, anchors, anchorField, fields, refineries, tiles, blocked, committed, near)), name);
				}
			}
		}

		[Test]
		public void ATieKeepsTheDistanceWhenOneOfTheTwoNearestTilesIsLost()
		{
			var memo = Activator.CreateInstance(MemoType);
			var anchors = new[] { new CPos(10, 10) };
			var fields = new List<IReadOnlyCollection<CPos>> { new[] { new CPos(10, 10), new CPos(11, 10) }, null };
			CPos left = new(5, 10), right = new(16, 10), far = new(40, 10);
			AssertDistances(memo, 1, anchors, fields, new[] { left, right, far }, "both");
			AssertDistances(memo, 1, anchors, fields, new[] { right, far }, "left lost");
			AssertDistances(memo, 1, anchors, fields, new[] { left, right, far }, "left back");
			AssertDistances(memo, 1, anchors, fields, new[] { left, far }, "right lost");
			AssertDistances(memo, 1, anchors, fields, new[] { far }, "both lost");
			AssertDistances(memo, 1, anchors, fields, Array.Empty<CPos>(), "nothing stands");
			AssertDistances(memo, 1, anchors, fields, new[] { right }, "rebuilt");
		}

		[Test]
		public void AnUnchangedBaseReturnsTheSameArraysAndOthersKeepTheOldOnes()
		{
			var memo = Activator.CreateInstance(MemoType);
			var anchors = new[] { new CPos(3, 3) };
			var fields = new List<IReadOnlyCollection<CPos>> { new[] { new CPos(9, 9) } };
			var first = Get(memo, 1, anchors, fields, new[] { new CPos(3, 3) });
			Assert.That(Get(memo, 1, anchors, fields, new List<CPos> { new(3, 3) }).Anchors, Is.SameAs(first.Anchors));

			var second = Get(memo, 1, anchors, fields, new[] { new CPos(3, 4) });
			Assert.That(second.Anchors, Is.EqualTo(new[] { 1 }));
			Assert.That(first.Anchors, Is.EqualTo(new[] { 0 }), "an answer handed out is never changed later");
		}

		[Test]
		public void FieldRanksRequireBothCoordinateListsAndANonemptyFootprint()
		{
			var memo = Activator.CreateInstance(MemoType);
			var match = MemoType.GetMethod("MatchingRanks");
			var anchors = new[] { new CPos(3, 3), new CPos(0, 0) };
			var fields = Array.Empty<IReadOnlyCollection<CPos>>();
			var tiles = new[] { new CPos(3, 4) };
			object Ranks() => match.Invoke(memo, new object[] { anchors, tiles });
			Assert.That(Ranks(), Is.Null);
			var measured = Get(memo, 1, anchors, fields, tiles);
			Assert.That(Ranks(), Is.SameAs(measured.Anchors));
			Assert.That(measured.Anchors, Is.EqualTo(new[] { 1, 5 }));
			Array.Reverse(anchors);
			Assert.That(Ranks(), Is.Null);
			Array.Reverse(anchors);
			tiles[0] = new CPos(3, 3);
			Assert.That(Ranks(), Is.Null);
			tiles = Array.Empty<CPos>();
			Get(memo, 1, anchors, fields, tiles);
			Assert.That(Ranks(), Is.Null);
		}

		[Test]
		public void TheClaimsForTheBaseBuilderUseTheMemoAndAPlannedYardDoesNot()
		{
			const string Memo = "var order = ClaimOrderCore(claimDistanceMemo, coverageVersion, anchors, anchorFieldIds, fieldCellsById, lastRefineryCells, lastBuildingTiles,";
			Assert.That(Source("ExpansionPlannerBotModule.RefinerySearch.cs"), Does.Contain(Memo));
			var planner = Source("ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain(Memo));
			Assert.That(planner, Does.Contain("var order = ClaimOrder(anchors, anchorFieldIds, fieldCellsById, lastRefineryCells, tiles,"), "tiles of a yard that does not stand yet stay out of the memo");
		}
	}
}
