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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PLACEMENT-SCAN-NARROW-01: the old scan and the narrowed one run on the same maps and must give the same list, the same cell and the same crawl flag.
	// The legality tests are the scan's own helpers (AdvisorCanPlace, AdvisorProviderWithin, AdvisorBuffered); the picks are TurretSupportCA's.
	[TestFixture]
	public class PlacementScanNarrow01Test
	{
		const int MinRadius = 5;

		sealed class Map
		{
			public int Size = 44;
			public int MaxRadius = 26;
			public int Adjacent = 3;
			public bool Circular;
			public bool NeedsBase = true;
			public bool AllowInvalid;
			public CVec[] Footprint = Rect(1, 1);
			public readonly List<(CPos Min, CPos Max)> Providers = [];
			public readonly HashSet<CPos> ProviderCells = [];
			public readonly HashSet<CPos> Blocked = [];
			public readonly HashSet<CPos> Buffer = [];
			public readonly HashSet<CPos> GapBlocked = [];
			public readonly HashSet<CPos> CrawlPlan = [];
			public readonly HashSet<CPos> Reserved = [];
			public int Tested;

			public bool Contains(CPos c) => c.X >= 0 && c.Y >= 0 && c.X < Size && c.Y < Size;

			public CPos Clamp(CPos c) => new(Math.Clamp(c.X, 0, Size - 1), Math.Clamp(c.Y, 0, Size - 1));

			public void Provider(int x, int y, int width, int height)
			{
				var max = new CPos(x + width - 1, y + height - 1);
				Providers.Add((new CPos(x, y), max));
				for (var i = x; i <= max.X; i++)
					for (var j = y; j <= max.Y; j++)
						ProviderCells.Add(new CPos(i, j));
			}

			public bool OnPlan(CPos cell) => Footprint.Any(o => CrawlPlan.Contains(cell + o));

			bool Legal(CPos cell)
			{
				Tested++;
				if (!BaseBuilderQueueEvalCA.AdvisorCanPlace(cell, Footprint, AllowInvalid, (tile, _) => Contains(tile) && !Blocked.Contains(tile)))
					return false;

				if (NeedsBase)
				{
					var margin = new CVec(Adjacent, Adjacent);
					var size = new CVec(Footprint.Length == 0 ? 1 : Footprint.Max(o => o.X) + 1, Footprint.Length == 0 ? 1 : Footprint.Max(o => o.Y) + 1);
					if (!BaseBuilderQueueEvalCA.AdvisorProviderWithin(cell, Clamp(cell - margin), Clamp(cell + size + margin), Footprint, Adjacent, Circular, ProviderCells.Contains))
						return false;
				}

				return !BaseBuilderQueueEvalCA.AdvisorBuffered(cell, Footprint, AllowInvalid, Buffer) && !GapBlocked.Contains(cell);
			}

			// The order of Map.FindTilesInAnnulus: whole rings outwards, inside a ring by distance, equal distances by hash.
			IEnumerable<CPos> Annulus(CPos centre) => Offsets(MaxRadius).Select(o => centre + o).Where(Contains);

			public List<CPos> Old(CPos centre) => Annulus(centre).Where(Legal).ToList();

			public List<CPos> New(CPos centre, int? reach, bool defenceMask)
			{
				var narrow = new PlacementScanNarrow();
				Fill(narrow, centre, reach, defenceMask);
				var legal = new List<CPos>();
				foreach (var cell in Annulus(centre))
				{
					if (narrow.Past(cell))
						break;

					if (!narrow.Tests(cell))
						continue;

					if (Legal(cell))
						legal.Add(cell);
				}

				return legal;
			}

			public void Fill(PlacementScanNarrow narrow, CPos centre, int? reach, bool defenceMask)
			{
				narrow.Begin(centre, MaxRadius, Footprint, reach, reach.HasValue && defenceMask && CrawlPlan.Count > 0 ? OnPlan : null);
				if (!NeedsBase)
					return;

				narrow.LimitToBase();
				foreach (var (min, max) in Providers)
					narrow.AddProvider(min, max, Adjacent);
			}
		}

		static readonly Dictionary<int, CVec[]> OffsetCache = [];

		static CVec[] Offsets(int max)
		{
			if (!OffsetCache.TryGetValue(max, out var offsets))
				OffsetCache[max] = offsets = (from x in Enumerable.Range(-max, 2 * max + 1)
					from y in Enumerable.Range(-max, 2 * max + 1)
					let o = new CVec(x, y)
					where Ring(o) >= MinRadius && Ring(o) <= max
					orderby Ring(o), o.LengthSquared, o.GetHashCode(), x, y
					select o).ToArray();

			return offsets;
		}

		static int Ring(CVec o) => (int)Math.Ceiling(Math.Sqrt(o.LengthSquared));

		static CVec[] Rect(int width, int height) =>
			(from y in Enumerable.Range(0, height) from x in Enumerable.Range(0, width) select new CVec(x, y)).ToArray();

		static (long X, long Y) Centre(CPos c) => (c.X * 1024L + 512, c.Y * 1024L + 512);

		static long Dist2((long X, long Y) a, (long X, long Y) b) => (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);

		// ChooseSupportTurretCell with TURRET-NOHOLD-01 on: scan 1 around the attackers, the range filter, the pick; without a winner scan 2 around the attacked building.
		static (CPos? Cell, bool CrawlRejected, bool Fallback) Turret(Map map, (long X, long Y) attackers, CPos anchor, int range, bool narrowed, bool defenceMask = true)
		{
			var crawlRejected = false;
			List<CPos> LegalCells(CPos centre, int? reach)
			{
				var cells = narrowed ? map.New(centre, reach, defenceMask) : map.Old(centre);
				if (!defenceMask)
					return cells;

				return cells.Where(c =>
				{
					if (map.Reserved.Contains(c))
						return false;

					var crawl = map.OnPlan(c);
					crawlRejected |= crawl;
					return !crawl;
				}).ToList();
			}

			var minSafe = TurretSupportCA.MinSafe(range, 4 * 1024);
			var attackersCell = new CPos((int)(attackers.X / 1024), (int)(attackers.Y / 1024));
			var legal = LegalCells(attackersCell, PlacementScanNarrow.ReachCells(range)).Where(c => Dist2(Centre(c), attackers) <= (long)range * range).ToList();
			var index = TurretSupportCA.PickUnmasked(legal.Select(Centre).ToList(), i => map.Reserved.Contains(legal[i]), attackers, Centre(anchor), range, minSafe);
			if (index >= 0)
				return (legal[index], crawlRejected, false);

			var cluster = LegalCells(anchor, null);
			var fallback = TurretSupportCA.FallbackPickUnmasked(cluster.Select(Centre).ToList(), i => map.Reserved.Contains(cluster[i]), attackers, Centre(anchor), minSafe);
			return (fallback >= 0 ? (CPos?)cluster[fallback] : null, crawlRejected, true);
		}

		static Map RandomMap(Random random)
		{
			var map = new Map
			{
				Adjacent = random.Next(0, 9),
				Circular = random.Next(2) == 0,
				NeedsBase = random.Next(5) != 0,
				AllowInvalid = random.Next(8) == 0
			};

			map.Footprint = random.Next(5) switch
			{
				0 => Rect(1, 1),
				1 => Rect(3, 2),
				2 => Rect(5, 4),
				3 => [new CVec(1, 0), new CVec(0, 1), new CVec(2, 1), new CVec(1, 2)],
				_ => [new CVec(2, 3)]
			};

			for (var i = random.Next(0, 6); i > 0; i--)
				map.Provider(random.Next(4, 36), random.Next(4, 36), random.Next(1, 4), random.Next(1, 4));

			void Scatter(HashSet<CPos> cells, int count)
			{
				for (; count > 0; count--)
					cells.Add(new CPos(random.Next(map.Size), random.Next(map.Size)));
			}

			map.Blocked.UnionWith(map.ProviderCells);
			Scatter(map.Blocked, random.Next(0, 250));
			Scatter(map.Buffer, random.Next(0, 60));
			Scatter(map.GapBlocked, random.Next(0, 60));
			Scatter(map.Reserved, random.Next(0, 60));
			if (random.Next(2) == 0)
				Scatter(map.CrawlPlan, random.Next(1, 25));

			return map;
		}

		[Test]
		public void EveryScanGivesTheSameListInTheSameOrder()
		{
			var random = new Random(20261224);
			var filled = 0;
			var oldTests = 0;
			var newTests = 0;
			for (var i = 0; i < 300; i++)
			{
				var map = RandomMap(random);
				var centre = new CPos(random.Next(map.Size), random.Next(map.Size));
				var old = map.Old(centre);
				oldTests += map.Tested;
				map.Tested = 0;
				Assert.That(map.New(centre, null, true), Is.EqualTo(old), $"map {i}");
				newTests += map.Tested;
				filled += old.Count > 0 ? 1 : 0;
			}

			Assert.That(filled, Is.GreaterThan(100), "the maps must have legal cells, or the comparison says nothing");
			Assert.That(newTests, Is.LessThan(oldTests), "the narrowed scan does less work");
		}

		[Test]
		public void TheSupportTurretTakesTheSameCellAndLeavesTheSameCrawlFlag()
		{
			var random = new Random(4543);
			int direct = 0, fallbacks = 0, none = 0, flagged = 0;
			for (var i = 0; i < 600; i++)
			{
				var map = RandomMap(random);
				var anchor = map.Providers.Count > 0 ? map.Providers[0].Min : new CPos(20, 20);
				var attackers = (random.Next(2 * 1024, 42 * 1024) + 0L, random.Next(2 * 1024, 42 * 1024) + 0L);
				var range = random.Next(4) switch { 0 => 7979, 1 => 8181, 2 => random.Next(1, 5000), _ => random.Next(5000, 16000) };
				var mask = random.Next(4) != 0;

				var old = Turret(map, attackers, anchor, range, false, mask);
				Assert.That(Turret(map, attackers, anchor, range, true, mask), Is.EqualTo(old), $"map {i}");
				if (old.Cell == null)
					none++;
				else if (old.Fallback)
					fallbacks++;
				else
					direct++;

				flagged += old.CrawlRejected ? 1 : 0;
			}

			Assert.That(new[] { direct, fallbacks, none, flagged }, Has.All.GreaterThan(20), "every outcome must occur");
		}

		[Test]
		public void WithoutACellInRangeTheSecondScanStillChooses()
		{
			var map = new Map { Adjacent = 4 };
			map.Provider(6, 6, 3, 3);
			map.Blocked.UnionWith(map.ProviderCells);
			var attackers = Centre(new CPos(30, 30));
			var old = Turret(map, attackers, new CPos(6, 6), 8181, false);
			Assert.That(old.Fallback, Is.True);
			Assert.That(old.Cell, Is.Not.Null);
			Assert.That(Turret(map, attackers, new CPos(6, 6), 8181, true), Is.EqualTo(old));
		}

		[Test]
		public void EqualScoresKeepTheirTieBreak()
		{
			// An open field with the attackers and the anchor on one row: every cell has a mirror cell with the same two distances.
			var map = new Map { NeedsBase = false };
			var centre = new CPos(22, 22);
			var attackers = Centre(centre);
			var anchor = new CPos(10, 22);
			var old = Turret(map, attackers, anchor, 7979, false);
			var cell = old.Cell.Value;
			var twin = new CPos(cell.X, 44 - cell.Y);
			Assert.That(twin, Is.Not.EqualTo(cell), "the winner has an equal twin");
			Assert.That(map.Old(centre), Does.Contain(twin));
			Assert.That(Turret(map, attackers, anchor, 7979, true), Is.EqualTo(old));
		}

		[Test]
		public void ABuildingThatNeedsNoBaseContactIsTestedEverywhere()
		{
			var map = new Map { NeedsBase = false };
			var centre = new CPos(22, 22);
			var old = map.Old(centre);
			var tested = map.Tested;
			map.Tested = 0;
			Assert.That(map.New(centre, null, true), Is.EqualTo(old));
			Assert.That(map.Tested, Is.EqualTo(tested), "nothing is skipped");
			Assert.That(old, Is.Not.Empty);
		}

		[TestCase(1, 1, 0)]
		[TestCase(1, 1, 8)]
		[TestCase(6, 5, 2)]
		[TestCase(8, 8, 1)]
		public void ALargeFootprintReachesTheBaseWithItsFarSide(int width, int height, int adjacent)
		{
			// A legal cell may lie a whole building away from the provider, up or left of it: its far tiles make the contact.
			var map = new Map { Adjacent = adjacent, Footprint = Rect(width, height) };
			map.Provider(24, 24, 2, 2);
			var centre = new CPos(14, 14);
			var old = map.Old(centre);
			Assert.That(old, Is.Not.Empty);
			Assert.That(old.Min(c => c.X), Is.EqualTo(24 - (width - 1) - adjacent), "the far side decides");
			map.Tested = 0;
			Assert.That(map.New(centre, null, true), Is.EqualTo(old));
			Assert.That(map.Tested, Is.LessThan(Offsets(map.MaxRadius).Length / 4));
		}

		[Test]
		public void ACrawlRejectionBeyondTheReachIsStillSeen()
		{
			// Later steps read the flag, so a legal cell on the crawl plan counts even when it is far outside the weapon range.
			var map = new Map { NeedsBase = false };
			map.CrawlPlan.Add(new CPos(40, 22));
			var attackers = Centre(new CPos(18, 22));
			var old = Turret(map, attackers, new CPos(10, 22), 7979, false);
			Assert.That(old.CrawlRejected, Is.True);
			Assert.That(old.Fallback, Is.False);
			Assert.That(Turret(map, attackers, new CPos(10, 22), 7979, true), Is.EqualTo(old));

			var narrow = new PlacementScanNarrow();
			map.Fill(narrow, new CPos(18, 22), PlacementScanNarrow.ReachCells(7979), true);
			Assert.That(narrow.Tests(new CPos(40, 22)), Is.True);
			Assert.That(narrow.Tests(new CPos(40, 23)), Is.False);
			Assert.That(narrow.Past(new CPos(40, 23)), Is.False, "the scan goes on while a crawl plan can still be met");
			map.Fill(narrow, new CPos(18, 22), PlacementScanNarrow.ReachCells(7979), false);
			Assert.That(narrow.Past(new CPos(40, 23)), Is.True);
		}

		[Test]
		public void TheReachHoldsEveryCellInsideTheRange()
		{
			// Attackers in each corner of their cell: no cell centre within the range may lie outside the rings.
			foreach (var range in new[] { 1, 1023, 1024, 1025, 7979, 8181, 8192, 15000 })
				foreach (var (dx, dy) in new[] { (0, 0), (1023, 0), (0, 1023), (1023, 1023), (512, 512) })
				{
					var reach = PlacementScanNarrow.ReachCells(range);
					for (var x = -20; x <= 20; x++)
						for (var y = -20; y <= 20; y++)
							if (Dist2((x * 1024L + 512, y * 1024L + 512), (dx, dy)) <= (long)range * range)
								Assert.That(Ring(new CVec(x, y)), Is.LessThanOrEqualTo(reach), $"range {range}, cell {x},{y}");
				}
		}

		[Test]
		public void AKeptBufferForgetsTheEarlierScan()
		{
			var narrow = new PlacementScanNarrow();
			narrow.Begin(new CPos(20, 20), 10, Rect(1, 1), null, null);
			narrow.LimitToBase();
			narrow.AddProvider(new CPos(20, 20), new CPos(20, 20), 2);
			Assert.That(narrow.Tests(new CPos(22, 22)), Is.True);
			Assert.That(narrow.Tests(new CPos(23, 22)), Is.False);

			narrow.Begin(new CPos(20, 20), 10, Rect(1, 1), null, null);
			narrow.LimitToBase();
			Assert.That(narrow.Tests(new CPos(22, 22)), Is.False);
			narrow.Begin(new CPos(20, 20), 10, Rect(1, 1), null, null);
			Assert.That(narrow.Tests(new CPos(23, 22)), Is.True, "without the base limit every cell is tested");
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Between(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
			var end = text.IndexOf(to, start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), to);
			return text[start..end];
		}

		[Test]
		public void OffIsTheOldPathAndNoScanDrawsARandomNumber()
		{
			const string Logic = "mods/CA/Traits/BotModules/BotModuleLogic/";
			var q = Source(Logic + "BaseBuilderQueueManagerCA.cs");
			var row = Source(Logic + "BaseBuilderQueueManagerCA.PlacementScanNarrow01.cs");
			var scan = Between(q, "\t\tList<CPos> AdvisorLegalCells(", "\t\t// TEAM-DEFEND-02");
			Assert.That(scan, Does.Contain("var narrow = PlacementScanNarrowOn ? NarrowScan(bi, area, memoAdjacency, allyBuild, producer, baseCenter, footprint, reachCells) : null;"));
			Assert.That(scan, Does.Contain("if (narrow != null)\n\t\t\t\t{\n\t\t\t\t\tif (narrow.Past(cell))\n\t\t\t\t\t\tbreak;\n\n\t\t\t\t\tif (!narrow.Tests(cell))\n\t\t\t\t\t\tcontinue;\n\t\t\t\t}\n"));
			Assert.That(scan, Does.Contain(": AdvisorGeometry(actorInfo, bi, distanceToBaseIsImportant, producer, baseCenter, gap);"), "only a list without a reach limit may enter the memo");

			var chooser = Between(q, "(CPos? Cell, bool Hold) ChooseSupportTurretCell(", "\t\t// TURRET-NOHOLD-01: a READY ground turret skips");
			Assert.That(chooser, Does.Contain("var legal = (PlacementScanNarrowOn\n"));
			Assert.That(chooser, Does.Contain("\t\t\t\t: AdvisorLegalCells(actorInfo, true, producer, world.Map.CellContaining(focus.Attackers)))\n"), "off = the full scan");
			Assert.That(chooser, Does.Contain("var cluster = AdvisorLegalCells(actorInfo, true, producer, world.Map.CellContaining(focus.Anchor)).ToList();"), "the second scan has no reach limit");
			Assert.That(Regex.Matches(q + row, "ReachCells\\(").Count, Is.EqualTo(1), "one caller drops far cells itself; no other may pass a reach");

			foreach (var text in new[] { scan, chooser, row, Source(Logic + "PlacementScanNarrow.cs") })
				Assert.That(text, Does.Not.Contain("BotRng").And.Not.Contain("SharedRandom").And.Not.Contain("LocalRandom").And.Not.Contain("Shuffle("));

			// The skip rule accepts at least the actors the full test accepts.
			Assert.That(row, Does.Contain("(!allyBuild || actor.Owner.RelationshipWith(player) != PlayerRelationship.Ally)"));
			Assert.That(row, Does.Contain("(grant.Info.OnlyAllowPlacementFromSelf && actor != producer) || !area.AreaTypes.Overlaps(grant.AreaTypes)"));
			Assert.That(row, Does.Contain("if (!plainBaseContact)\n\t\t\t\treturn scanNarrow;"), "the native base rule and \"build anywhere\" are not limited to the base");
		}

		[Test]
		public void TheRowIsOffInCodeAndArmedOnTheGenericBotOnly()
		{
			var module = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(module, Does.Contain("public readonly bool PlacementScanNarrow = false;"));
			Assert.That(module, Does.Contain("internal bool PlacementScanNarrowArmed => Info.PlacementScanNarrow && switchesActive;"));

			var generic = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes
				.Where(b => b.Value.Nodes.Any(n => n.Key == "PlacementScanNarrow")).ToArray();
			Assert.That(generic.Select(b => b.Key), Is.EqualTo(new[] { "BaseBuilderBotModuleCA@generic" }));

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("\n  placement_scan_narrow_01: neutral"));
			Assert.That(switches, Does.Contain("    BaseBuilderBotModuleCA@generic:\n      PlacementScanNarrow: true\n"));
		}
	}
}
