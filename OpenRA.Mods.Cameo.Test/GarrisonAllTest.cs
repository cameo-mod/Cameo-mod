#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// GARRISON-ALL slice 1 (row gc_all_01): the pure value of a neutral garrisonable (flank + middle + tech + coverage), the switch (off in code, armed once, own row), the learned values
	/// and the claim cap. USER 12-09: garrison all civilian buildings, the most valuable first, cover as much area as possible.
	/// </summary>
	[TestFixture]
	public class GarrisonAllTest
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		const string Mod = "OpenRA.Mods.Cameo/Traits/BotModules/";

		[Test]
		public void TriangularClosenessFallsLinearlyToZero()
		{
			Assert.That(GarrisonAllRules.Triangular(0, 10), Is.EqualTo(1000));
			Assert.That(GarrisonAllRules.Triangular(5, 10), Is.EqualTo(500));
			Assert.That(GarrisonAllRules.Triangular(10, 10), Is.Zero);
			Assert.That(GarrisonAllRules.Triangular(40, 10), Is.Zero, "never negative");
			Assert.That(GarrisonAllRules.Triangular(3, 0), Is.Zero, "no span = no part");
		}

		[Test]
		public void TheFlankPartIsTheScoreOverTheCapacity()
		{
			var best = GarrisonFlankRules.Score(6, 26, 0, 26, 18, 12);
			Assert.That(GarrisonAllRules.FlankPermille(best, 6), Is.EqualTo(1000), "on the lead and on the axis");
			Assert.That(GarrisonAllRules.FlankPermille(0, 6), Is.Zero);
			Assert.That(GarrisonAllRules.FlankPermille(500, 0), Is.Zero, "no capacity, no division");
			Assert.That(GarrisonAllRules.FlankPermille(999999, 1), Is.EqualTo(1000), "capped");
		}

		[Test]
		public void TheCoverageGainIsTheUncoveredShareOfTheCircle()
		{
			var none = Array.Empty<int>();
			Assert.That(GarrisonAllRules.CoverageGain(50, 50, 9, none, none, 0), Is.EqualTo(1000), "no cover = the whole circle is gain");
			Assert.That(GarrisonAllRules.CoverageGain(50, 50, 9, new[] { 50 }, new[] { 50 }, 1), Is.Zero, "a cover on the house covers its circle");
			Assert.That(GarrisonAllRules.CoverageGain(50, 50, 9, new[] { 500 }, new[] { 500 }, 1), Is.EqualTo(1000), "a far cover changes nothing");
			Assert.That(GarrisonAllRules.CoverageGain(50, 50, 9, new[] { 59 }, new[] { 50 }, 1), Is.EqualTo(615), "a cover one radius away covers 5 of the 13 lattice points");
			Assert.That(GarrisonAllRules.CoverageGain(50, 50, 9, new[] { 59, 41, 50, 50 }, new[] { 50, 50, 59, 41 }, 4), Is.Zero, "four covers around it leave next to nothing");
			Assert.That(GarrisonAllRules.CoverageGain(50, 50, 0, none, none, 0), Is.Zero, "no radius = no circle");
			Assert.That(GarrisonAllRules.CoverageGain(50, 50, 9, new[] { 59, 500 }, new[] { 50, 500 }, 1), Is.EqualTo(615), "only the first count covers are read");
		}

		[Test]
		public void TheValueIsTheLearnedWeightedSum()
		{
			Assert.That(GarrisonAllRules.Value(400, 1000, 200, 500, 150, 0, 250, 1000), Is.EqualTo(750));
			Assert.That(GarrisonAllRules.Value(0, 1000, 0, 1000, 0, 1000, 0, 1000), Is.Zero, "all weights learned to 0 = no value (the old tie-break order)");
			Assert.That(GarrisonAllRules.Value(1000, 1000, 1000, 1000, 1000, 1000, 1000, 1000), Is.EqualTo(4000));
		}

		[Test]
		public void AProbeCellLiesAheadAndBesideTheAxis()
		{
			Assert.That(GarrisonAllRules.ProbeCell(0, 0, 10, 0, 5, 3, out var x, out var y), Is.True);
			Assert.That((x, y), Is.EqualTo((5, 3)), "axis along +x, left = +y");
			Assert.That(GarrisonAllRules.ProbeCell(0, 0, 0, 10, 5, 0, out x, out y), Is.True);
			Assert.That((x, y), Is.EqualTo((0, 5)), "axis along +y");
			Assert.That(GarrisonAllRules.ProbeCell(100, 100, 100, 100, 5, 3, out x, out y), Is.False, "no axis");
			Assert.That((x, y), Is.EqualTo((100, 100)));
		}

		[Test]
		public void TheScoutRowOnlyPublishesUnexploredCellsAndIsOffInCodeArmedOnce()
		{
			Assert.That(AblationIds.GarrisonScout, Is.EqualTo("gc_scout_01"));
			Assert.That(new GarrisonContestBotModuleInfo().GarrisonAllScout, Is.False);
			Assert.That(Regex.Matches(RepoFile("mods/cameo/ai/ai.yaml"), @"(?m)^\t\tGarrisonAllScout: true$").Count, Is.EqualTo(1));
			Assert.That(RepoFile("tools/ai/increment_switches.yaml"), Does.Contain("gc_scout_01: capability").And.Contain("GarrisonAllScout: true"));
			var scout = RepoFile(Mod + "GarrisonContestBotModule.AllScout.cs");
			Assert.That(scout, Does.Contain("public partial class GarrisonContestBotModule : IBotScoutInterestProvider"));
			Assert.That(scout, Does.Contain("bool Unexplored(CPos c) => world.Map.Contains(c) && !player.Shroud.IsExplored(c);"), "own shroud only; publishing grants no vision");
			Assert.That(scout, Does.Contain("if (!AllScoutOn)\n\t\t\t\treturn;"), "row off = an empty list");
			Assert.That(scout, Does.Not.Contain("new List<CPos>").And.Not.Contain("Random").And.Not.Contain("BotRng"), "the list is rebuilt in place");
			Assert.That(RepoFile(Mod + "GarrisonContestBotModule.cs"), Does.Contain("ResetScanCounters();\n\t\t\tRefreshScoutCells();"), "refreshed each scan, before any early return of the pass");
		}

		[Test]
		public void TheDemandRowSizesTheRequestByTheOpenHousesAndCapsItWithTheLearnedValue()
		{
			Assert.That(AblationIds.GarrisonDemand, Is.EqualTo("gc_demand_01"));
			Assert.That(new GarrisonContestBotModuleInfo().GarrisonAllDemand, Is.False);
			Assert.That(Regex.Matches(RepoFile("mods/cameo/ai/ai.yaml"), @"(?m)^\t\tGarrisonAllDemand: true$").Count, Is.EqualTo(1));
			Assert.That(RepoFile("tools/ai/increment_switches.yaml"), Does.Contain("gc_demand_01: capability").And.Contain("GarrisonAllDemand: true"));
			Assert.That(RepoFile("tools/ai/learnables.yaml"), Does.Contain("    ga.request_cap:\n        rank: 117\n"));
			var d = RepoFile(Mod + "GarrisonContestBotModule.AllDemand.cs");
			Assert.That(d, Does.Contain("if (!AllDemandOn)\n\t\t\t\treturn HouseWalkers(candidates[0], flankActive);"), "row off = the best house alone, as before");
			Assert.That(d, Does.Contain("int DemandCap() => AllDemandOn ? AllKnob(AllRequestCapKnob, Info.GarrisonAllRequestCap, 0, 8) : Info.GarrisonDemandCap;"), "row off = the old cap");
			Assert.That(d, Does.Contain("var open = Math.Max(0, MaxClaims() - claimWalkers.Count);"), "N1: houses already claimed are not asked for again");
			Assert.That(RepoFile(Mod + "GarrisonContestBotModule.cs"), Does.Contain("RequestGarrisonInfantry(bot, DemandWalkers(candidates, flankActive), capable.Count, DemandCap());"), "still posted after a candidate exists, before the pool check");
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedOnceHasItsRowAndItsLearnables()
		{
			Assert.That(AblationIds.GarrisonAll, Is.EqualTo("gc_all_01"));
			Assert.That(new GarrisonContestBotModuleInfo().GarrisonAll, Is.False);
			Assert.That(Regex.Matches(RepoFile("mods/cameo/ai/ai.yaml"), @"(?m)^\t\tGarrisonAll: true$").Count, Is.EqualTo(1));
			var inc = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(inc, Does.Contain("gc_all_01: capability").And.Contain("GarrisonAll: true"));
			var learn = RepoFile("tools/ai/learnables.yaml");
			var ranks = new[] { ("ga.w_flank", 110), ("ga.w_middle", 111), ("ga.w_tech", 112), ("ga.w_cover", 113), ("ga.cover_radius_cells", 114), ("ga.tech_reach_cells", 115), ("ga.max_claims", 116) };
			foreach (var (key, rank) in ranks)
				Assert.That(learn, Does.Contain("    " + key + ":\n        rank: " + rank + "\n"), key);
		}

		[Test]
		public void TheValueOrdersTheClaimsAndTheCapIsLearnedWhileOnAndNothingElseChanges()
		{
			var src = RepoFile(Mod + "GarrisonContestBotModule.cs");
			Assert.That(src, Does.Contain("var allActive = ScoreAll(contestable, anchorCell);"));
			Assert.That(src, Does.Contain("if (allActive)\n\t\t\t\tranked = ranked.ThenByDescending(c => c.AllValue);\n\t\t\telse if (flankActive)\n\t\t\t\tranked = ranked.ThenByDescending(c => c.FlankScore);"), "the value is a sort key, nothing is removed");
			Assert.That(src, Does.Contain("ClaimsFull(claimWalkers.Count, MaxClaims())").And.Contain("CapacityReached(claimWalkers.Count, MaxClaims(), leased"));
			Assert.That(src, Does.Not.Contain("Info.MaxConcurrentClaims"), "the cap is only read through MaxClaims()");
			var all = RepoFile(Mod + "GarrisonContestBotModule.All.cs");
			Assert.That(all, Does.Contain("int MaxClaims() => AllOn ? AllKnob(AllMaxClaimsKnob, Info.GarrisonAllMaxClaims, 1, 12) : Info.MaxConcurrentClaims;"), "row off = the old cap");
			Assert.That(all, Does.Contain("bool AllOn => Info.GarrisonAll && !ablateAll.Off(player, AblationIds.GarrisonAll);"));
			Assert.That(all, Does.Contain("if (!AllOn || list.Count == 0)\n\t\t\t\treturn false;"), "row off = nothing is scored");
			Assert.That(all, Does.Contain("player.HomeLocation").And.Contain("player.FrozenActorLayer"), "own state, lobby starts and the seat's remembered tech only");
			Assert.That(all, Does.Not.Contain("Random").And.Not.Contain("BotRng").And.Not.Contain("ActorsHavingTrait<Garrisonable>"), "no RNG, no enemy actor scan");
			foreach (var knob in new[] { "ga.w_flank", "ga.w_middle", "ga.w_tech", "ga.w_cover", "ga.cover_radius_cells", "ga.tech_reach_cells", "ga.max_claims" })
				Assert.That(all, Does.Contain("\"" + knob + "\""), knob);
		}

		[Test]
		public void TheCoverPrefilterGivesTheSameCoverageAsAllCovers()
		{
			// F2: a cover farther than 2 x radius on an axis can reach no lattice point, so filtering first changes nothing.
			var seed = 12345u;
			int Next(int mod)
			{
				seed = seed * 1103515245u + 12345u;
				return (int)((seed >> 8) % (uint)mod);
			}

			var cx = new int[200];
			var cy = new int[200];
			for (var i = 0; i < 200; i++)
			{
				cx[i] = Next(120);
				cy[i] = Next(120);
			}

			var nx = new int[200];
			var ny = new int[200];
			foreach (var radius in new[] { 4, 7, 12 })
			{
				for (var cell = 0; cell < 40; cell++)
				{
					int x = Next(120), y = Next(120);
					var near = 0;
					for (var k = 0; k < 200; k++)
					{
						if (Math.Abs(cx[k] - x) > 2 * radius || Math.Abs(cy[k] - y) > 2 * radius)
							continue;

						nx[near] = cx[k];
						ny[near] = cy[k];
						near++;
					}

					Assert.That(GarrisonAllRules.CoverageGain(x, y, radius, nx, ny, near), Is.EqualTo(GarrisonAllRules.CoverageGain(x, y, radius, cx, cy, 200)), $"r{radius} at {x},{y}");
				}
			}
		}

		[Test]
		public void TheScorePassFiltersCoversAndTheFloorIsPerClaimWithTheRowOn()
		{
			var all = RepoFile(Mod + "GarrisonContestBotModule.All.cs");
			Assert.That(all, Does.Contain("> 2 * radius"));
			Assert.That(all, Does.Contain("GarrisonAllRules.CoverageGain(c.Cell.X, c.Cell.Y, radius, nearX, nearY, near)"));
			Assert.That(all, Does.Contain("int SpareFloor() => AllOn ? 0 : Info.MinimumSpareInfantry;"), "row off = the old floor of 2");
			var src = RepoFile(Mod + "GarrisonContestBotModule.cs");
			Assert.That(src, Does.Contain("capable.Skip(SpareFloor())"));
			Assert.That(src, Does.Not.Contain("Info.MinimumSpareInfantry"), "the floor is only read through SpareFloor()");
			Assert.That(src, Does.Contain("GarrisonRow(\"claim_closed_\" + reason, 0, -1, building);"), "the receipt names the building");
			Assert.That(RepoFile(Mod + "GarrisonContestBotModule.Flank.cs"), Does.Contain("claim_closed_").And.Contain("all_candidates").And.Contain("all_covers"));
			Assert.That(RepoFile(Mod + "GarrisonContestBotModule.AllDemand.cs"), Does.Contain("Math.Max(0, MaxClaims() - claimWalkers.Count)"), "N1: open claims are not asked for again");
		}
	}
}
