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
	/// GARRISON-FLANK-01 (USER_GARRISON_ANALYSIS_01): the pure crawl-axis score, the switch (off in code, armed once, own row) and the decision rows of the contest.
	/// </summary>
	[TestFixture]
	public class GarrisonFlankTest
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
		public void TheAxisGivesAheadAndSide()
		{
			// Axis from (10,10) east to (60,10): a house at (36,16) is 26 ahead and 6 beside; one behind the start is negative ahead.
			Assert.That(GarrisonFlankRules.AheadSide(10, 10, 60, 10, 36, 16, out var ahead, out var side), Is.True);
			Assert.That((ahead, side), Is.EqualTo((26, 6)));
			Assert.That(GarrisonFlankRules.AheadSide(10, 10, 60, 10, 4, 10, out ahead, out side), Is.True);
			Assert.That((ahead, side), Is.EqualTo((-6, 0)));
			Assert.That(GarrisonFlankRules.AheadSide(10, 10, 10, 10, 20, 20, out ahead, out side), Is.False, "a zero axis has no direction");
		}

		[Test]
		public void TheUserHousesScoreAndABehindOrFarHouseDoesNot()
		{
			// The USER's data: 22-30 cells ahead, 0-10 beside. Priors lead 26, window 18, side 12.
			Assert.That(GarrisonFlankRules.Score(4, 26, 0, 26, 18, 12), Is.EqualTo(4000 * 1000 / 1000L).And.GreaterThan(0));
			Assert.That(GarrisonFlankRules.Score(4, 22, 10, 26, 18, 12), Is.GreaterThan(0));
			Assert.That(GarrisonFlankRules.Score(4, 30, 10, 26, 18, 12), Is.GreaterThan(0));
			Assert.That(GarrisonFlankRules.Score(4, -6, 0, 26, 18, 12), Is.EqualTo(0), "behind the base edge");
			Assert.That(GarrisonFlankRules.Score(4, 26, 12, 26, 18, 12), Is.EqualTo(0), "at the side tolerance");
			Assert.That(GarrisonFlankRules.Score(4, 60, 0, 26, 18, 12), Is.EqualTo(0), "far beyond the window");
			Assert.That(GarrisonFlankRules.Score(0, 26, 0, 26, 18, 12), Is.EqualTo(0), "no capacity");
			Assert.That(GarrisonFlankRules.Score(4, 26, 0, 26, 0, 12), Is.EqualTo(0), "a bad window scores nothing, never throws");
		}

		[Test]
		public void ACloserAxisHouseOutranksAFartherOneOfTheSameCapacity()
		{
			var near = GarrisonFlankRules.Score(4, 26, 2, 26, 18, 12);
			var off = GarrisonFlankRules.Score(4, 26, 9, 26, 18, 12);
			var late = GarrisonFlankRules.Score(4, 40, 2, 26, 18, 12);
			Assert.That(near, Is.GreaterThan(off));
			Assert.That(near, Is.GreaterThan(late));
			Assert.That(GarrisonFlankRules.Score(8, 26, 2, 26, 18, 12), Is.GreaterThan(near), "capacity scales it");
		}

		[Test]
		public void ISqrtIsTheFloorRoot()
		{
			Assert.That(GarrisonFlankRules.ISqrt(0), Is.EqualTo(0));
			Assert.That(GarrisonFlankRules.ISqrt(1), Is.EqualTo(1));
			Assert.That(GarrisonFlankRules.ISqrt(99), Is.EqualTo(9));
			Assert.That(GarrisonFlankRules.ISqrt(100), Is.EqualTo(10));
			Assert.That(GarrisonFlankRules.ISqrt(10201), Is.EqualTo(101));
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedOnceAndHasItsRowAndLearnables()
		{
			Assert.That(AblationIds.GarrisonFlank, Is.EqualTo("gc_flank_01"));
			Assert.That(RepoFile(Mod + "GarrisonContestBotModule.Flank.cs"), Does.Contain("public readonly bool GarrisonFlank = false;"));
			Assert.That(Regex.Matches(RepoFile("mods/cameo/ai/ai.yaml"), @"(?m)^\t\tGarrisonFlank: true$").Count, Is.EqualTo(1));
			var inc = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(inc, Does.Contain("gc_flank_01: capability").And.Contain("GarrisonFlank: true"));
			var learn = RepoFile("tools/ai/learnables.yaml");
			foreach (var k in new[] { "gf.lead_cells", "gf.window_cells", "gf.side_cells", "gf.max_houses", "gf.walkers_per_house" })
				Assert.That(learn, Does.Contain("    " + k + ":"), k);
		}

		[Test]
		public void TheFlankOnlyReordersAndTheRowsAreObservationOnly()
		{
			var src = RepoFile(Mod + "GarrisonContestBotModule.cs");
			Assert.That(src, Does.Contain("if (flankActive)\n\t\t\t\tranked = ranked.ThenByDescending(c => c.FlankScore);"), "score is an extra sort key, no candidate is removed");
			Assert.That(src, Does.Contain("var flankPick = flankActive && garrison.FlankScore > 0;"));
			Assert.That(src, Does.Contain("if (flankActive && garrison.FlankScore > 0 && flankClaims.Count >= flankMax)\n\t\t\t\t\tcontinue;"), "N2: past the house cap a flank house is left alone, never given the larger ordinary claim");
			Assert.That(src, Does.Contain("DemandWalkers(candidates, flankActive)").And.Not.Contain("Info.GarrisonDemandCap"), "N3: the infantry request is sized by the flank walkers when the best house is a flank house (HouseWalkers)");
			Assert.That(src, Does.Contain("void RequestGarrisonInfantry(IBot bot, int desired, int readyCapable, int cap)"));
			Assert.That(RepoFile(Mod + "GarrisonContestBotModule.Flank.cs"), Does.Contain("int FlankMaxHouses() => Math.Min(MaxClaims(), FlankKnob(FlankMaxHousesKnob, Info.GarrisonFlankMaxHouses, 1, 4));"), "N1: never above the claim cap (MaxClaims = MaxConcurrentClaims with GarrisonAll off)");
			Assert.That(new GarrisonContestBotModuleInfo().GarrisonFlankMaxHouses, Is.LessThanOrEqualTo(new GarrisonContestBotModuleInfo().MaxConcurrentClaims), "N1: the prior fits the claim cap");
			foreach (var reason in new[] { "claims_full", "no_anchor", "no_candidate", "below_floor", "no_capable", "no_walkers", "ordered" })
				Assert.That(src, Does.Contain("GarrisonRow(" + (reason == "below_floor" ? "capable.Count > 0 ? \"below_floor\" : \"no_capable\"" : reason == "no_capable" ? "capable.Count > 0 ? \"below_floor\" : \"no_capable\"" : "\"" + reason + "\"")), reason);

			var flank = RepoFile(Mod + "GarrisonContestBotModule.Flank.cs");
			Assert.That(flank, Does.Contain("if (decisionHub?.Decisions.Enabled != true)\n\t\t\t\treturn;"), "rows are a no-op unless the decision log is on");
			Assert.That(flank, Does.Contain("expansionProvider?.ExpansionTarget"), "the crawl axis comes from the existing expansion provider, no enemy state");
			Assert.That(flank, Does.Not.Contain("Random").And.Not.Contain("BotRng"));
		}
	}
}
