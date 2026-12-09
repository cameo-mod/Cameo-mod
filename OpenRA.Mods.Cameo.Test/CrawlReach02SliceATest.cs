#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-REACH-02 slice A (plan CRAWL_MIDDLE_02_PLAN_01 section 5; ablation row crawl_placement_anchors). The crawl start gate admitted a field only within 14 cells of a construction YARD;
	// the engine lets a player place from ANY building that gives buildable area. These tests pin the pure rule (CrawlStartGate), the wiring of the row, the registry rows and the cost shape.
	[TestFixture]
	public sealed class CrawlReach02SliceATest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Reach() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlReach.cs");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		static IReadOnlySet<string> Types(params string[] t) => new HashSet<string>(t);

		// Hard tier numbers: reach 6, link step 4, McvMinHops 3, crawl cap 50. ShortRange = min(50, 6 + 4 * 2) = 14.
		const int ReachCells = 6;
		const int Step = 4;
		const int McvMinHops = 3;
		const int Cap = 50;

		static bool LegacyShort(CPos aim, IReadOnlyList<CPos> yards) =>
			!ExpansionPlannerBotModule.CrawlBeyondCap(aim, yards, CrawlFieldLookahead.ShortRange(Cap, ReachCells, Step, McvMinHops));

		// ---- 1. Anchors: what counts as a placement anchor ----

		[Test]
		public void AnEnabledGrantOfTheLinksAreaTypeIsAnAnchorAndAYardIsNotSpecial()
		{
			var building = Types("building");
			Assert.That(CrawlStartGate.GrantServes(building, false, true, building), Is.True, "a yard");
			Assert.That(CrawlStartGate.GrantServes(building, false, false, building), Is.True, "any other own building that gives buildable area");
		}

		[Test]
		public void ADisabledOrForeignTypedGrantIsNoAnchor()
		{
			var building = Types("building");

			// GivesBuildableArea.AreaTypes reads empty while the trait is disabled by its condition.
			Assert.That(CrawlStartGate.GrantServes(Types(), false, false, building), Is.False, "disabled grant");
			Assert.That(CrawlStartGate.GrantServes(null, false, false, building), Is.False);

			// A fake wall gives the 'fake' area, which a real link does not require.
			Assert.That(CrawlStartGate.GrantServes(Types("fake"), false, false, building), Is.False, "wrong area type");
			Assert.That(CrawlStartGate.GrantServes(Types("fake", "building"), false, false, building), Is.True, "one matching type is enough");
		}

		[Test]
		public void AGrantLimitedToItsOwnProducerServesOnlyAYard()
		{
			var building = Types("building");
			Assert.That(CrawlStartGate.GrantServes(building, true, false, building), Is.False);
			Assert.That(CrawlStartGate.GrantServes(building, true, true, building), Is.True);
		}

		[Test]
		public void ALinkWithoutRequiresBuildableAreaTakesAnyEnabledGrant()
		{
			Assert.That(CrawlStartGate.GrantServes(Types("fake"), false, false, null), Is.True, "the engine accepts the placement whatever the grants are");
			Assert.That(CrawlStartGate.GrantServes(Types(), false, false, null), Is.False, "but a disabled grant is still no anchor");
		}

		[Test]
		public void TheLobbyBuildRadiusNeedsAnAnchorInsideABaseProviderRangeOnlyForALinkThatRequiresOne()
		{
			Assert.That(CrawlStartGate.ServesWithBuildRadius(false, true, false), Is.True, "build radius off (Cameo default): no provider needed");
			Assert.That(CrawlStartGate.ServesWithBuildRadius(true, false, false), Is.True, "the link does not RequireBaseProvider");
			Assert.That(CrawlStartGate.ServesWithBuildRadius(true, true, false), Is.False, "radius on, required, anchor outside every range");
			Assert.That(CrawlStartGate.ServesWithBuildRadius(true, true, true), Is.True);

			var providers = new List<(CPos Cell, int RangeCells)> { (new CPos(10, 10), 10) };
			Assert.That(CrawlStartGate.InBaseProviderRange(new CPos(16, 18), providers), Is.True, "distance 10 is on the circle");
			Assert.That(CrawlStartGate.InBaseProviderRange(new CPos(17, 18), providers), Is.False, "outside");
			Assert.That(CrawlStartGate.InBaseProviderRange(new CPos(10, 10), new List<(CPos, int)>()), Is.False, "no provider");
		}

		[Test]
		public void AlliedAnchorsStayOnTheExistingYardRuleAndTheNewPassReadsOwnActorsOnly()
		{
			// The allied yards of crawl_ally_anchor remain in the yard list (CrawlAnchors merge); the new anchor helper never reads an allied or enemy actor (fog-honest).
			var own = new[] { new CPos(0, 0) };
			var allied = new[] { new CPos(40, 0) };
			Assert.That(ExpansionPlannerBotModule.CrawlAnchors(own, null), Is.SameAs(own));
			Assert.That(ExpansionPlannerBotModule.CrawlAnchors(own, allied).Count, Is.EqualTo(2));

			var reach = Reach();
			var anchorHelper = Section(reach, "bool ServesAsCrawlAnchor(", "#if CAMEO_DEV_LOGGING");
			Assert.That(anchorHelper, Does.Not.Contain("ReadAlliedAssets"));
			Assert.That(anchorHelper, Does.Not.Contain("RelationshipWith"));
			Assert.That(anchorHelper, Does.Not.Contain("world.Actors"));

			// The pass that feeds it already skips every actor that is not ours (a.Owner != player) before the grant branch.
			var pass = Section(Planner(), "var anchorRow = CrawlPlacementAnchorsOn;", "if (a.Info.HasTraitInfo<GivesBuildableAreaInfo>())");
			Assert.That(pass, Does.Contain("if (a.Owner != player || a.IsDead || !a.IsInWorld)"));
			Assert.That(Reach(), Does.Contain("bp.Actor.Owner == player"), "the BaseProvider ranges are our own too");
		}

		// ---- 2. Eligibility from the frontier ----

		[Test]
		public void AFieldTwentyFiveFromTheYardAndEightFromTheLastLinkNeedsTheRow()
		{
			var yards = new[] { new CPos(0, 0) };
			var aim = new CPos(25, 0);
			var lastLink = new CPos(17, 0);
			var hopsFromFrontier = ExpansionPlannerBotModule.Hops((aim - lastLink).Length, ReachCells, Step);
			Assert.That(hopsFromFrontier, Is.EqualTo(1));
			Assert.That(LegacyShort(aim, yards), Is.False, "25 cells from the yard: outside the 14-cell yard window");

			Assert.That(CrawlStartGate.Eligible(hopsFromFrontier, LegacyShort(aim, yards), false, false, 2, ExpansionPlannerBotModule.CrawlBeyondCap(aim, yards, Cap)), Is.False, "row off");
			Assert.That(CrawlStartGate.Eligible(hopsFromFrontier, LegacyShort(aim, yards), false, true, 2, ExpansionPlannerBotModule.CrawlBeyondCap(aim, yards, Cap)), Is.True, "row on");
		}

		[Test]
		public void AFieldOneHopBeyondStartHopsIsRefusedAndTheCapStillBindsFromTheYards()
		{
			for (var start = CrawlStartGate.MinStartHops; start <= CrawlStartGate.MaxStartHops; start++)
			{
				Assert.That(CrawlStartGate.Eligible(start, false, false, true, start, false), Is.True, $"at StartHops {start}");
				Assert.That(CrawlStartGate.Eligible(start + 1, false, false, true, start, false), Is.False, $"at StartHops {start} + 1");
			}

			// Beyond the crawl cap of every yard the frontier does not help (the cap is measured from the yards, unchanged).
			var yards = new[] { new CPos(0, 0) };
			var far = new CPos(60, 0);
			Assert.That(ExpansionPlannerBotModule.CrawlBeyondCap(far, yards, Cap), Is.True);
			Assert.That(CrawlStartGate.Eligible(1, false, false, true, 2, true), Is.False);

			// A field a team claim or an MCV site already reserves stays refused whatever the row says.
			Assert.That(CrawlStartGate.Eligible(1, false, true, true, 2, false), Is.False);
			Assert.That(CrawlStartGate.Eligible(0, true, true, true, 2, false), Is.False);
		}

		[Test]
		public void TheStartHopsAreClampedToTheKnobBounds()
		{
			Assert.That(CrawlStartGate.ClampStartHops(-3), Is.EqualTo(1));
			Assert.That(CrawlStartGate.ClampStartHops(0), Is.EqualTo(1));
			Assert.That(CrawlStartGate.ClampStartHops(2), Is.EqualTo(2));
			Assert.That(CrawlStartGate.ClampStartHops(9), Is.EqualTo(4));

			// An out-of-range value handed to the gate cannot widen the window past the bound.
			Assert.That(CrawlStartGate.InStartReach(true, 5, 99, false), Is.False);
			Assert.That(CrawlStartGate.InStartReach(true, 4, 99, false), Is.True);
			Assert.That(CrawlStartGate.InStartReach(true, 1, -5, false), Is.True, "a value below the bound is read as 1");
		}

		[Test]
		public void TheLearnedKnobKeepsItsPriorWithoutAProviderAndStaysInsideTheBounds()
		{
			Assert.That(RefineryLearn.Resolve(null, CrawlStartGate.StartHopsKnob, 2, CrawlStartGate.MinStartHops, CrawlStartGate.MaxStartHops), Is.EqualTo(2));
			Assert.That(RefineryLearn.Resolve(new Knobs(1000), CrawlStartGate.StartHopsKnob, 2, 1, 4), Is.EqualTo(2));
			Assert.That(RefineryLearn.Resolve(new Knobs(1500), CrawlStartGate.StartHopsKnob, 2, 1, 4), Is.EqualTo(3));
			Assert.That(RefineryLearn.Resolve(new Knobs(0), CrawlStartGate.StartHopsKnob, 2, 1, 4), Is.EqualTo(1));
			Assert.That(RefineryLearn.Resolve(new Knobs(int.MaxValue), CrawlStartGate.StartHopsKnob, 2, 1, 4), Is.EqualTo(4));
			Assert.That(new ExpansionPlannerBotModuleInfo().CrawlStartHops, Is.EqualTo(2), "the seed is McvMinHops - 1");
		}

		sealed class Knobs : IBotLearnedKnobs
		{
			readonly int value;
			public Knobs(int value) { this.value = value; }
			public bool TryResolvePermille(string knob, out int permille) { permille = value; return true; }
		}

		// ---- 2b. N1 (Fable review R_CRAWL_REACH_02_A_32052C99_01): no serving grant never idles the replan ----

		[Test]
		public void WhenNoGrantServesTheOldAnchorsStandAndTheReplanDoesNotIdle()
		{
			Assert.That(CrawlStartGate.UseUnfilteredFallback(0, 3), Is.True, "the filter removed every building but the player still owns area-giving ones");
			Assert.That(CrawlStartGate.UseUnfilteredFallback(2, 3), Is.False, "a serving grant exists: the filtered frontier stands");
			Assert.That(CrawlStartGate.UseUnfilteredFallback(0, 0), Is.False, "no area-giving building at all: the old idle verdict stays");

			var planner = Planner();
			Assert.That(planner, Does.Contain("var unfilteredBuildingCells = anchorRow ? new List<CPos>() : null;"), "collected only with the row on");
			Assert.That(planner, Does.Contain("unfilteredBuildingCells?.Add(a.Location);"));
			var fallback = Section(planner, "if (CrawlStartGate.UseUnfilteredFallback(", "Idle(\"no own building gives buildable area\")");
			Assert.That(fallback, Does.Contain("buildingCells.AddRange(unfilteredBuildingCells);"));
			Assert.That(fallback, Does.Contain("if (buildingCells.Count == 0)"), "the fallback runs before the idle check");
		}

		// ---- 3. Row off reproduces today's behaviour ----

		[Test]
		public void WithTheRowOffTheEligibilityIsExactlyTheYardRuleOverTheWholeInputGrid()
		{
			foreach (var hops in Enumerable.Range(-1, 9))
				foreach (var inShort in new[] { false, true })
					foreach (var reserved in new[] { false, true })
						foreach (var start in Enumerable.Range(0, 6))
							foreach (var beyond in new[] { false, true })
								Assert.That(CrawlStartGate.Eligible(hops, inShort, reserved, false, start, beyond), Is.EqualTo(CrawlFieldLookahead.Eligible(hops, inShort, reserved)),
									$"hops {hops} short {inShort} reserved {reserved} start {start} beyond {beyond}");
		}

		[Test]
		public void TheRowOnlyEverAddsReach()
		{
			foreach (var hops in Enumerable.Range(-1, 9))
				foreach (var inShort in new[] { false, true })
					foreach (var reserved in new[] { false, true })
						foreach (var start in Enumerable.Range(0, 6))
							foreach (var beyond in new[] { false, true })
								if (CrawlStartGate.Eligible(hops, inShort, reserved, false, start, beyond))
									Assert.That(CrawlStartGate.Eligible(hops, inShort, reserved, true, start, beyond), Is.True, $"hops {hops} short {inShort} start {start} beyond {beyond}");
		}

		[Test]
		public void TheSourceKeepsTheRowOffPathAndTheYardRuleUntouched()
		{
			var planner = Planner();
			Assert.That(planner, Does.Contain("public readonly bool CrawlPlacementAnchors = false;"), "off in code");
			Assert.That(planner, Does.Contain("if (!anchorRow || ServesAsCrawlAnchor(a, anchorAreaTypes, anchorRadiusOn, anchorNeedsProvider, anchorProviders))"), "row off adds every GBA building, as before");
			Assert.That(planner, Does.Contain("bool IsShortCrawlField(CPos center, IReadOnlyList<CPos> yards) =>\n\t\t\t!CrawlBeyondCap(center, yards, CrawlFieldLookahead.ShortRange("), "the yard rule is untouched");

			// The MCV planner and the cap keep the yard list: none of them calls the new eligibility.
			Assert.That(Regex.Matches(planner, @"CrawlStartEligible\(").Count, Is.EqualTo(2), "its definition and the one call in CrawlLookaheadEligible");
			Assert.That(planner, Does.Contain("&& CrawlStartEligible(field, yards ??= CrawlAnchorCells(), teamClaimCenters);"));
			Assert.That(planner, Does.Contain("McvLongSiteEligible(hops, Info.McvMinHops, IsShortCrawlField(field.Center, x?.Anchors ?? ownYardCells),"), "the long-MCV gate stays on the yards");
			Assert.That(planner, Does.Contain("CrawlBeyondCap(Target.Value.Center, CrawlAnchorCells(), CrawlMaxDistanceCells())"), "the start-gate cap stays on the yards");
		}

		// ---- 4. The chain: one yard, no MCV ----

		// A line of fields from the yard toward a centre aim at (39, 0), every 8 cells (the window ReachCells + StartHops * LinkStepCells - ReachCells). Each placed link advances the frontier one link step toward the field.
		static int ChainReached(bool rowOn, out int stuckAt)
		{
			var yards = new[] { new CPos(0, 0) };
			var fields = new[] { 8, 16, 24, 32, 39 };
			var frontierX = 0;
			var reached = 0;
			stuckAt = -1;
			foreach (var x in fields)
			{
				var aim = new CPos(x, 0);
				for (var guard = 0; guard < 40; guard++)
				{
					var hops = ExpansionPlannerBotModule.Hops(Math.Max(0, x - frontierX), ReachCells, Step);
					if (hops <= 0)
						break;

					var eligible = CrawlStartGate.Eligible(hops, LegacyShort(aim, yards), false, rowOn, 2, ExpansionPlannerBotModule.CrawlBeyondCap(aim, yards, Cap));
					if (!eligible)
					{
						stuckAt = x;
						return reached;
					}

					frontierX += Step;
				}

				reached++;
			}

			return reached;
		}

		[Test]
		public void AChainReachesTheCentreAimFromOneYardWithTheRowAndStallsWithoutIt()
		{
			Assert.That(ChainReached(true, out var stuckOn), Is.EqualTo(5), "every field up to the centre aim");
			Assert.That(stuckOn, Is.EqualTo(-1));

			Assert.That(ChainReached(false, out var stuckOff), Is.EqualTo(1), "the yard window ends after the first field");
			Assert.That(stuckOff, Is.EqualTo(16), "the second field is 16 from the yard, outside its 14-cell window");
		}

		// ---- 5. Registration: switch, ablation row, yaml, learned knob ----

		[Test]
		public void TheRowHasItsAblationIdIsArmedInTheGenericYamlAndIsOffInCode()
		{
			Assert.That(AblationIds.CrawlPlacementAnchors, Is.EqualTo("crawl_placement_anchors"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_placement_anchors"));
			Assert.That(new ExpansionPlannerBotModuleInfo().CrawlPlacementAnchors, Is.False);

			var reach = Reach();
			Assert.That(reach, Does.Contain("bool CrawlPlacementAnchorsOn => Info.CrawlPlacementAnchors && CrawlFieldLookaheadOn && !ablateCrawlPlacementAnchors.Off(player, AblationIds.CrawlPlacementAnchors);"));

			var ai = Source("packaging/ai.yaml").Replace("\r\n", "\n");
			Assert.That(ai, Does.Contain("\t\tCrawlPlacementAnchors: true\n"), "armed for the generic bots");

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_placement_anchors:"));
			Assert.That(switches, Does.Contain("\n  crawl_placement_anchors: capability"));
		}

		[Test]
		public void TheLearnedKnobIsRegisteredWithItsBoundsAndSeed()
		{
			var registry = Source("packaging/learnables.yaml");
			var at = registry.IndexOf("\n    crawl.start_hops:\n", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThanOrEqualTo(0), "the registry row exists");
			var row = registry.Substring(at);

			// The row ends where the next 4-space key starts (or at the end of the file when it is the last one).
			var following = Regex.Match(row.Substring(1), @"\n    [A-Za-z0-9_.]+:\n");
			if (following.Success)
				row = row.Substring(0, following.Index + 1);

			Assert.That(row, Does.Contain("\n        rank: 62\n"));
			Assert.That(row, Does.Contain("bounds: min=1,max=4,safety_floor=1,unit=link_hops"));
			Assert.That(row, Does.Contain("\n        prior: 2\n"));
			Assert.That(row, Does.Contain("method: learn_all_v1_four_value_geometric_mean"));
			Assert.That(row, Does.Contain("scope_keys: faction,matchup,doctrine"));
			Assert.That(row, Does.Contain("state: wired_inert_without_provider"));

			// Rank 62 is used once: the rank test of the registry holds the same rule for every row.
			Assert.That(Regex.Matches(registry, @"\n        rank: 62\n").Count, Is.EqualTo(1));
		}

		// ---- 6. The DEV line and the cost shape ----

		[Test]
		public void TheRefusalLineNamesTheDistancesTheHopsTheWindowAndTheValueRank()
		{
			var text = CrawlStartGate.RefusalText(7, new CPos(39, 12), 41, 9, 4, 2, true, 1, 23);
			Assert.That(text, Is.EqualTo("CRAWL-START not eligible: field 7 at 39,12: dist_to_yard 41, dist_to_frontier 9, hops 4, startHops 2, row on, value rank 1/23"));
			Assert.That(CrawlStartGate.RefusalText(7, new CPos(39, 12), 41, 41, 7, 0, false, 1, 23), Does.Contain("row off"));

			var planner = Planner();
			Assert.That(planner, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t\t\tLogCrawlStartRefusal(proposed, buildingCells);\n#endif\n"), "the line exists in the DEV build only");
			var reach = Reach();
			Assert.That(reach, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\tint crawlStartRefusalField = -1;"));
			Assert.That(reach, Does.Contain("CrawlStartRefusalRepeatTicks = 1500"), "one line per field and 1500 ticks, not one per replan");
		}

		[Test]
		public void TheStartGateAddsNoScanAndNoAllocationPerCall()
		{
			// plan section 3: O(1) per field, the nearest-anchor hops are already in FieldScore. The predicate and its caller must stay allocation-free.
			var eligible = Section(Planner(), "bool CrawlStartEligible(", "FieldScore? ChooseTarget(");
			foreach (var forbidden in new[] { "new ", "=>", "Select(", "Where(", "Any(", "Min(", "ToList(", "ToArray(", "foreach", "world.Actors" })
				Assert.That(eligible.Replace("bool CrawlStartEligible(", string.Empty), Does.Not.Contain(forbidden), "forbidden in the hot path: " + forbidden);

			var gate = Source("mods/Cameo/Traits/BotModules/CrawlStartGate.cs");
			var hot = Section(gate, "public static bool InStartReach(", "/// <summary>The DEV line");
			Assert.That(hot, Does.Not.Contain("new "));
			Assert.That(hot, Does.Not.Contain("=> {"));

			// The learned read is cached for 250 ticks, like the refinery knobs.
			Assert.That(Reach(), Does.Contain("CrawlStartHopsRefreshTicks = 250"));
		}
	}
}
