#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-FIX-E C2 / X1 crawl_parity_team (PLAYTEST_20261209E_CRAWL_FIX_DESIGN_02 C2, Fable N1/N2 of _03). The crawl's parity gate (e) reads own plus allied combat units against the same
	// remembered enemy army; tests (a)-(g) of the design, on the pure CrawlParityTeam and the source of the snapshot pass.
	[TestFixture]
	public sealed class CrawlParityTeamTest
	{
		static readonly BitSet<TargetableType> Ground = new("Ground");
		static readonly BitSet<TargetableType> None = default;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Situation() => Source("mods/Cameo/Traits/BotModules/BotSituation.cs");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Wiring() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlParityTeam.cs");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		static BotUnitProfile Tank(string name = "tank") =>
			new(name, 1000, 400, "heavy", 50, false, false, Ground, new[] { new BotWeaponProfile(4, WDist.FromCells(5), Ground, None, null) });

		static List<(BotUnitProfile Unit, int Count)> Army(params (BotUnitProfile Unit, int Count)[] units) => new(units);

		sealed class Knobs : IBotLearnedKnobs
		{
			readonly int permille;

			public Knobs(int permille) => this.permille = permille;

			public bool TryResolvePermille(string knob, out int value)
			{
				value = permille;
				return knob == CrawlParityTeam.FloorKnob;
			}
		}

		// (a) 6v6, even teams: one own army plus five allied armies against six remembered enemy armies reads even, where the own-only ratio read 1 against 6.
		[Test]
		public void A_EvenTeamsInASixVersusSixReadNearEven()
		{
			var tank = Tank();
			var team = CrawlParityTeam.TeamRatioPct(Army((tank, 10), (tank, 50)), Army((tank, 60)), false);
			Assert.That(team, Is.InRange(95, 105));

			var ownOnly = CrawlParityTeam.TeamRatioPct(Army((tank, 10)), Army((tank, 60)), false);
			Assert.That(ownOnly, Is.LessThan(57), "the master gate refused this game at the 57 floor");
		}

		// (b) 1v1: no ally, so the team ratio is the legacy ratio (the same Predict on the same lists, rounded the same way).
		[Test]
		public void B_WithoutAlliesTheTeamRatioIsTheLegacyRatio()
		{
			var own = Army((Tank(), 7));
			var enemy = Army((Tank("enemy"), 9));
			var legacy = (int)Math.Round(BotCombatPredictor.Predict(own, enemy, false).Ratio * 100);
			Assert.That(CrawlParityTeam.TeamRatioPct(own, enemy, false), Is.EqualTo(legacy));

			var pass = Section(Situation(), "CrawlParityTeam.Parity TeamCombatParity(", "return new CrawlParityTeam.Parity(ratio, ownValue, allyValue, enemyValue, true);");
			Assert.That(pass, Does.Contain("teamFriendly.AddRange(ownProfiles);"), "the own side is exactly the legacy own list");
			Assert.That(pass, Does.Contain("CrawlParityTeam.TeamRatioPct(teamFriendly, enemyArmyProfiles, eff)"), "against exactly the legacy enemy-army list");
		}

		// (c) An allied actor this bot may not view is not counted for the crawl; the stalemate sum keeps its unfiltered rule.
		[Test]
		public void C_AnAlliedActorThatIsNotViewableIsNotCounted()
		{
			Assert.That(CrawlParityTeam.AlliedUnitCounts(true, false, true), Is.False);
			Assert.That(CrawlParityTeam.AlliedUnitCounts(true, true, true), Is.True);
			Assert.That(CrawlParityTeam.AlliedUnitCounts(false, true, true), Is.False, "only combat units");
			Assert.That(CrawlParityTeam.AlliedUnitCounts(true, false, false), Is.True, "the stalemate sum never filtered by view");

			var pass = Section(Situation(), "CrawlParityTeam.Parity TeamCombatParity(", "return new CrawlParityTeam.Parity(ratio, ownValue, allyValue, enemyValue, true);");
			Assert.That(pass, Does.Contain("FriendlyCombat(actorsByOwner, true, teamCombatPass);"), "the crawl asks for viewable allies only");
			Assert.That(Situation(), Does.Contain("CrawlParityTeam.AlliedUnitCounts(IsCombatUnit(a), !viewableOnly || a.CanBeViewedByPlayer(player), viewableOnly)"));
		}

		// (d) An enemy seen live only, with no fog-memory record, is not counted: the enemy side is the legacy list built from fogMemory.Remembered, and the team pass reads no enemy actor.
		[Test]
		public void D_AnEnemySeenLiveOnlyIsNotCounted()
		{
			var ratios = Section(Situation(), "(int Army, int Defended) CombatRatios(", "ownProfiles = own;");
			Assert.That(ratios, Does.Contain("foreach (var seen in fogMemory.Remembered(enemy))"));
			Assert.That(ratios, Does.Not.Contain("actorsByOwner"), "no live enemy actor");

			var pass = Section(Situation(), "CrawlParityTeam.Parity TeamCombatParity(", "return new CrawlParityTeam.Parity(ratio, ownValue, allyValue, enemyValue, true);");
			Assert.That(pass, Does.Not.Contain("PlayerRelationship.Enemy"));
			Assert.That(pass, Does.Contain("foreach (var kv in enemyArmyCounts)"), "the enemy credits are the remembered counts");

			var own = Army((Tank(), 3));
			var empty = CrawlParityTeam.TeamRatioPct(own, Army(), false);
			Assert.That(empty, Is.EqualTo((int)Math.Round(BotCombatPredictor.Predict(own, Army(), false).Ratio * 100)), "nothing remembered reads as the legacy ratio does");
		}

		// (e) N1: the switch off gives the exact old verdict, and the allied pass and the extra Predict are never called.
		[Test]
		public void E_TheSwitchOffIsTheMasterGateAndBuildsNothing()
		{
			var calls = 0;
			CrawlParityTeam.Parity Build()
			{
				calls++;
				return new CrawlParityTeam.Parity(140, 1, 2, 3, true);
			}

			var off = CrawlParityTeam.OrLegacy(false, 42, Build);
			Assert.That(calls, Is.Zero, "row off: no allied pass, no Predict");
			Assert.That(off.RatioPct, Is.EqualTo(42));
			Assert.That(off.Built, Is.False);
			Assert.That(ExpansionPlannerBotModule.ArmyParityAdmits(off.RatioPct, 57), Is.EqualTo(ExpansionPlannerBotModule.ArmyParityAdmits(42, 57)));

			var on = CrawlParityTeam.OrLegacy(true, 42, Build);
			Assert.That(calls, Is.EqualTo(1));
			Assert.That(on.RatioPct, Is.EqualTo(140));

			var situation = Situation();
			Assert.That(situation, Does.Contain("var teamParity = CrawlParityTeam.OrLegacy(CrawlParityTeamWanted(), combatRatios.Army,"));
			Assert.That(situation, Does.Contain("TeamCombatRatioPct = teamParity.RatioPct,"));

			var gate = Section(Planner(), "var parityFloor = BotDifficultyLadder.Scale(", "// (a) the aim must be explored ground");
			Assert.That(gate, Does.Contain("if (CrawlParityTeamOn)"));
			Assert.That(gate, Does.Contain("else if (situation != null && !ArmyParityAdmits(situation.CombatRatioPct, parityFloor))\n\t\t\t\treturn RefuseSafety($\"army parity {situation.CombatRatioPct}<{parityFloor}\", parity: true);"),
				"off = the master verdict and text (C3 marks the refusal kind for the parity hold, which is inert with its own row off)");
		}

		// (f) The stalemate allied sum is unchanged after the helper extraction: the shared ally rule is the old condition for every combination, and the sum is the same per-unit value sum.
		[Test]
		public void F_TheStalemateAlliedSumIsUnchanged()
		{
			var relations = new[] { PlayerRelationship.None, PlayerRelationship.Enemy, PlayerRelationship.Neutral, PlayerRelationship.Ally };
			var states = new[] { WinState.Undefined, WinState.Won, WinState.Lost };
			foreach (var self in new[] { false, true })
				foreach (var eligible in new[] { false, true })
					foreach (var state in states)
						foreach (var to in relations)
							foreach (var from in relations)
							{
								var master = !self && eligible && state == WinState.Undefined && to == PlayerRelationship.Ally && from == PlayerRelationship.Ally;
								Assert.That(CrawlParityTeam.CountsAsTeamAlly(self, eligible, state, to, from), Is.EqualTo(master), $"{self} {eligible} {state} {to} {from}");
							}

			var stalemate = Section(Situation(), "long allied = 0;", "stalemate.OwnArmy = ownArmy;");
			Assert.That(stalemate, Does.Contain("FriendlyCombat(actorsByOwner, false, alliedCombatPass);"), "unfiltered by view, as before");
			Assert.That(stalemate, Does.Contain("foreach (var a in alliedCombatPass)\n\t\t\t\tallied += Value(a);"));

			var helper = Section(Situation(), "void FriendlyCombat(", "readonly List<Actor> alliedCombatPass");
			Assert.That(helper, Does.Contain("CrawlParityTeam.CountsAsTeamAlly(ally == player, IsEligible(ally), ally.WinState,"));
			Assert.That(helper, Does.Contain("player.RelationshipWith(ally), ally.RelationshipWith(player))"));
			Assert.That(helper, Does.Contain("!actorsByOwner.TryGetValue(ally, out var allyActors)"));
		}

		// (g) The floor knob: the prior is the difficulty-scaled value (never 0 inside the gate), clamped to 20..150, and one learned step moves the resolved floor. A prior of 0 keeps the gate off.
		[Test]
		public void G_TheFloorKnobResolvesThroughTheSeamAndOneStepMovesIt()
		{
			Assert.That(CrawlParityTeam.FloorKnob, Is.EqualTo("crawl.parity_floor_pct"));
			Assert.That(CrawlParityTeam.Floor(null, 57), Is.EqualTo(57), "no provider = the prior");
			Assert.That(CrawlParityTeam.Floor(new Knobs(1100), 57), Is.EqualTo(63), "a learned step moves it");
			Assert.That(CrawlParityTeam.Floor(new Knobs(900), 57), Is.EqualTo(51));
			Assert.That(CrawlParityTeam.Floor(new Knobs(5000), 57), Is.EqualTo(150));
			Assert.That(CrawlParityTeam.Floor(new Knobs(100), 57), Is.EqualTo(20));
			Assert.That(CrawlParityTeam.Floor(null, 10), Is.EqualTo(20), "a prior under the bounds is clamped");
			Assert.That(CrawlParityTeam.Floor(new Knobs(1500), 0), Is.Zero, "a floor of 0 never blocks, as ArmyParityAdmits");

			Assert.That(Wiring(), Does.Contain("crawlParityFloor = CrawlParityTeam.Floor(RefineryKnobs, priorPct);"), "read through the learned-knob seam");
			Assert.That(Wiring(), Does.Contain("var floor = CrawlParityFloorLearned(legacyFloor);"), "the prior is the difficulty-scaled floor of the master gate");

			var registry = Source("packaging/learnables.yaml");
			var at = registry.IndexOf("\n    crawl.parity_floor_pct:\n", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThanOrEqualTo(0), "the registry row exists");
			var row = registry.Substring(at);
			var following = Regex.Match(row.Substring(1), @"\n    [A-Za-z0-9_.]+:\n");
			if (following.Success)
				row = row.Substring(0, following.Index + 1);

			Assert.That(row, Does.Contain("\n        rank: 120\n"));
			Assert.That(row, Does.Contain("bounds: min=20,max=150,safety_floor=20,unit=percent"));
			Assert.That(row, Does.Contain("\n        prior: 57\n"));
			Assert.That(row, Does.Contain("method: learn_all_v1_four_value_geometric_mean"));
			Assert.That(Regex.Matches(registry, @"\n        rank: 120\n").Count, Is.EqualTo(1), "rank 120 is used once");
		}

		[Test]
		public void TheRefusalTextTheRowCadenceAndTheDevOnlyRow()
		{
			Assert.That(CrawlParityTeam.RefusalText(48, 57), Is.EqualTo("army parity team 48<57"));
			Assert.That(CrawlGoal.RefusalKey(CrawlParityTeam.RefusalText(48, 57)), Is.Not.EqualTo(CrawlGoal.RefusalKey("army parity 48<57")), "the team refusal is its own reason in the logs");

			Assert.That(CrawlParityTeam.RowDue(-1, false, 0, true, 80, 0), Is.True, "the first evaluation");
			Assert.That(CrawlParityTeam.RowDue(100, true, 80, true, 85, 200), Is.False);
			Assert.That(CrawlParityTeam.RowDue(100, true, 80, true, 90, 200), Is.True, "a move of 10");
			Assert.That(CrawlParityTeam.RowDue(100, true, 80, false, 80, 200), Is.True, "a verdict flip");
			Assert.That(CrawlParityTeam.RowDue(100, true, 80, true, 80, 1600), Is.True, "every 1500 ticks");

			var wiring = Wiring();
			var dev = wiring.IndexOf("#if CAMEO_DEV_LOGGING\n\t\tint crawlParityRowTick", StringComparison.Ordinal);
			Assert.That(dev, Is.GreaterThan(0));
			Assert.That(wiring.IndexOf(".Str(\"decision\", \"crawl_parity\")", StringComparison.Ordinal), Is.GreaterThan(dev), "the row is DEV only");
			Assert.That(wiring, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tRecordCrawlParity(situation, ratio, floor, admits);\n#endif"));
		}

		[Test]
		public void TheRowIsOffInCodeArmedInTheGenericYamlAndRegistered()
		{
			Assert.That(AblationIds.CrawlParityTeam, Is.EqualTo("crawl_parity_team"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_parity_team"));
			Assert.That(Planner(), Does.Contain("public readonly bool CrawlParityTeam = false;"), "off in code");
			Assert.That(Wiring(), Does.Contain("internal bool CrawlParityTeamOn => Info.CrawlParityTeam && Info.UseCrawlSafety && Info.DriveBaseCrawl && !IsTraitDisabled\n\t\t\t&& !ablateCrawlParityTeam.Off(player, AblationIds.CrawlParityTeam);"));

			var ai = Source("packaging/ai.yaml");
			Assert.That(ai, Does.Contain("\t\tCrawlParityTeam: true\n"), "armed for the generic bots");

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_parity_team: [BY_crawl_safety]"));
			Assert.That(switches, Does.Contain("\n  crawl_parity_team: capability"));
			Assert.That(switches, Does.Contain("      CrawlParityTeam: true"));
		}

		// MIDDLE-01 (PLAYTEST_20261210_INFORMAL_BEHAV_RCA_01 B1, Orchestrator ruling R-b): the parity floor does not gate a crawl link inside the own defence cover.
		[Test]
		public void TheParityGateDoesNotApplyInsideTheOwnDefenceCover()
		{
			Assert.That(CrawlParityTeam.GateApplies(true, true, 600, 600), Is.False, "cover at the minimum: exempt");
			Assert.That(CrawlParityTeam.GateApplies(true, true, 1800, 600), Is.False);
			Assert.That(CrawlParityTeam.GateApplies(true, true, 599, 600), Is.True, "beyond cover the gate applies");
			Assert.That(CrawlParityTeam.GateApplies(true, true, 0, 600), Is.True);
			Assert.That(CrawlParityTeam.GateApplies(true, false, 5000, 600), Is.True, "no frontier: nothing to measure cover at");
			Assert.That(CrawlParityTeam.GateApplies(true, true, 5000, 0), Is.True, "FrontCoverMinValue 0 (cover reading off) never exempts");
			Assert.That(CrawlParityTeam.GateApplies(false, true, 5000, 600), Is.True, "row off: the gate reads every link");

			// A floor of 0 is the existing never-blocks value on both paths.
			Assert.That(ExpansionPlannerBotModule.ArmyParityAdmits(3, 0), Is.True);
			Assert.That(CrawlParityTeam.Floor(new Knobs(1000), 0), Is.EqualTo(0));
		}

		[Test]
		public void TheCoverExemptionZeroesTheFloorBeforeBothParityPathsAndIsArmedOnce()
		{
			var planner = Planner();
			var gate = Section(planner, "var parityFloor = BotDifficultyLadder.Scale(", "// (a) the aim must be explored ground");
			var exempt = gate.IndexOf("parityCoverExempt = !CrawlParityTeam.GateApplies(Info.CrawlParityCoverExempt, frontier.HasValue, parityCover, Info.FrontCoverMinValue);", StringComparison.Ordinal);
			Assert.That(exempt, Is.GreaterThan(0));

			// CRAWL FULL COMMIT S3 (row crawl_cover_aim) may replace the reading with the one at the aim; the floor is zeroed after that, still before both parity paths.
			var zeroed = gate.IndexOf("if (parityCoverExempt)\n\t\t\t\tparityFloor = 0;", StringComparison.Ordinal);
			Assert.That(zeroed, Is.GreaterThan(exempt));
			Assert.That(gate.IndexOf("if (CrawlParityTeamOn)", StringComparison.Ordinal), Is.GreaterThan(zeroed));
			Assert.That(gate.IndexOf("var parityCover = frontier.HasValue ? FrontCoverValue(frontier.Value, defences) : 0;", StringComparison.Ordinal), Is.InRange(1, exempt));
			Assert.That(gate.IndexOf("if (CrawlParityTeamOn)", StringComparison.Ordinal), Is.GreaterThan(exempt), "the floor is zeroed before the team path and the legacy path read it");

			// One cover reading: the contested-front gate (b) and the exemption call the same helper.
			Assert.That(Regex.Matches(planner, @"FrontCoverValue\(frontier\.Value, defences\)").Count, Is.EqualTo(2));
			// CRAWL FULL COMMIT S3: the radius is the learned knob crawl.front_cover_radius_cells behind ONE accessor; no reader of the planner file takes the yaml value directly.
			Assert.That(Regex.Matches(planner, @"Info\.FrontCoverRadiusCells").Count, Is.EqualTo(0));
			Assert.That(Regex.Matches(planner, @"FrontCoverRadiusLearned").Count, Is.EqualTo(3), "the gate reading and the two expansion refinery defence readings");
			Assert.That(planner, Does.Contain("public readonly bool CrawlParityCoverExempt = false;"), "off in code");

			// Sonnet F1: an exempt pass does not stamp the parity pass tick, so a later corridor loss credits nothing to crawl.parity_floor_pct; the hold still ends (OnAdmit).
			var guard = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlFlapGuard.cs");
			var admit = Section(guard, "void NoteParityAdmit()", "bool CrawlParityHoldsClock()");
			Assert.That(admit, Does.Contain("if (!parityCoverExempt)\n\t\t\t\tlastParityPassTick = tick;"));
			Assert.That(Regex.Matches(guard, "lastParityPassTick = ").Count, Is.EqualTo(2), "the field initialiser and the one guarded stamp");
			Assert.That(admit, Does.Contain("if (CrawlParityClockHoldOn)\n\t\t\t\tcrawlParityHold.OnAdmit(tick, ParityHoldClearTicks);"));

			var yaml = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(yaml, "CrawlParityCoverExempt:").Count, Is.EqualTo(1));
			// Armed beside the parity row: the MIDDLE-01 row follows CrawlParityTeam in the same trait block (later reviewed rows may sit between; no trait header may).
			var parityRow = yaml.IndexOf("\n\t\tCrawlParityTeam: true\n", StringComparison.Ordinal);
			var middleRow = yaml.IndexOf("\n\t\t# MIDDLE-01", parityRow + 1, StringComparison.Ordinal);
			Assert.That(parityRow, Is.GreaterThan(0));
			Assert.That(middleRow, Is.GreaterThan(parityRow), "armed beside the parity row, in the genericbot planner block");
			Assert.That(Regex.IsMatch(yaml.Substring(parityRow, middleRow - parityRow + 1), "\n\t[^\t]"), Is.False, "armed beside the parity row, in the genericbot planner block");
			Assert.That(yaml, Does.Contain("\n\t\tCrawlParityCoverExempt: true\n"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_parity_cover_exempt: [BY_crawl_safety]"));
			Assert.That(switches, Does.Contain("\n  crawl_parity_cover_exempt: capability"));
			Assert.That(switches, Does.Contain("      CrawlParityCoverExempt: true"));
		}
	}
}
