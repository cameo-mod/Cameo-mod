#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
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
	// BOT-WORLD-MODEL-01 step 5 slice 1 (row bwm_team_memory): the wiring is pinned from source text (no World fixture exists for these modules), the core is tested in TeamMemoryCoreTest.
	[TestFixture]
	public sealed class TeamMemoryWiringTest02
	{
		// GATE-FIX e738fb65 successor: source shape changed in reviewed commit e2d0266fa; pinned original remains unedited.
		const string BoardFile = "mods/Cameo/Traits/BotModules/BotTeamMemory.cs";
		const string GlueFile = "mods/Cameo/Traits/BotModules/BotFogMemory.Team.cs";
		const string FogFile = "mods/Cameo/Traits/BotModules/BotFogMemory.cs";
		const string SituationFile = "mods/Cameo/Traits/BotModules/BotSituation.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string what) => text.Split(new[] { what }, StringSplitOptions.None).Length - 1;

		// Release view of a file: no DEV-logging region (none of ours nests an #if) and no comment line.
		static string Code(string text)
		{
			var release = Regex.Replace(text, @"#if CAMEO_DEV_LOGGING.*?#endif", string.Empty, RegexOptions.Singleline);
			return string.Join("\n", release.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
		}

		[Test]
		public void TheSwitchIsOffInCodeAndArmedOnceInTheYamlNextToTheStep4Scan()
		{
			var info = new MasterAiBotModuleInfo();
			Assert.That(info.TeamMemory01, Is.False, "off in code");
			Assert.That(info.VerifyTeamMemory, Is.False, "the DEV check is off unless a DEV run arms it");

			var situation = Source(SituationFile);
			Assert.That(situation, Does.Contain("public readonly bool TeamMemory01 = false;"));
			Assert.That(situation, Does.Contain("public readonly bool VerifyTeamMemory = false;"));

			var ai = Source("packaging/ai.yaml");
			Assert.That(Count(ai, "TeamMemory01: true"), Is.EqualTo(1), "one MasterAiBotModule block in ai.yaml");
			Assert.That(Count(ai, "TeamMemory01: true"), Is.EqualTo(Count(ai, "UseTeamVisibleSituationScan: true")), "armed in every block that arms the step 4 situation scan");
			var at = ai.IndexOf("\tMasterAiBotModule:\n\t\tUseTeamVisibleSituationScan: true\n", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThanOrEqualTo(0));
			Assert.That(ai.Substring(at, 900), Does.Contain("\t\tTeamMemory01: true\n"), "the same block");
			Assert.That(ai, Does.Contain("\tBotTeamObservation:\n\t\tRequiresCondition: genericbot\n\t\tTeamVisibleSet01: true\n"), "the board it needs is armed");
			Assert.That(ai, Does.Not.Contain("VerifyTeamMemory"), "the DEV check is armed by a DEV run only");
			Assert.That(Source("packaging/fransbot.yaml"), Does.Not.Contain("TeamMemory01"));
		}

		[Test]
		public void TheRowIsRegisteredAndNeedsTheStep4Writer()
		{
			Assert.That(AblationIds.TeamMemory, Is.EqualTo("bwm_team_memory"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("bwm_team_memory"));

			var spec = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools/tests/fixtures/increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(spec, Does.Contain("  bwm_team_memory: neutral"));
			Assert.That(spec, Does.Contain("  bwm_team_memory: [team_visible_set]"));
			Assert.That(spec, Does.Contain("    MasterAiBotModule:\n      TeamMemory01: true"));
		}

		[Test]
		public void TheObserveWalkIsSkippedOnlyForAnEnemyTheBoardServesAndTheOldPathIsKeptOtherwise()
		{
			var fog = Source(FogFile);
			Assert.That(fog, Does.Contain("if (TeamMemoryOn && ObserveByTeam(enemy, out var teamHarvesters))\n\t\t\t\treturn teamHarvesters;"), "the guard is the first statement of Observe");
			var observe = fog.Substring(fog.IndexOf("public int Observe(", StringComparison.Ordinal), 400);
			Assert.That(observe.IndexOf("TeamMemoryOn", StringComparison.Ordinal), Is.LessThan(observe.IndexOf("styleObserverResolved", StringComparison.Ordinal)), "before any of the old walk");
			Assert.That(fog, Does.Contain("if (TeamServes(enemies))\n\t\t\t\treturn null;"), "no per-bot frozen snapshot while the board serves every enemy");
			Assert.That(fog, Does.Contain("if (TeamReads(enemy))\n\t\t\t\treturn team.Remembered(enemy);\n\n\t\t\treturn Table(enemy).Values;"), "the one read door: the team table when served, the bot's own table otherwise");
			Assert.That(fog, Does.Contain("if (TeamReads(enemy))\n\t\t\t\t\tcontinue;"), "the detector list reads one source per enemy");

			var glue = Source(GlueFile);
			Assert.That(glue, Does.Contain("internal bool TeamMemoryOn => team != null && info.TeamMemory01 && !ablateTeamMemory.Off(viewer, AblationIds.TeamMemory);"), "switch, board and the ablation row");
			Assert.That(glue, Does.Contain("bool TeamReads(OpenRA.Player enemy) => teamServing && TeamMemoryOn && team.Covers(enemy);"), "an uncovered enemy keeps the per-bot table");
			Assert.That(glue, Does.Contain("teamServing = team.Serve();\n\t\t\tvar served = teamServing && team.Covers(enemy);"), "a declined tick or an uncovered enemy runs the old walk (after the one hand-over)");

			// The Rebuild itself did not change: it still calls the one Observe and the one SnapshotFrozen, whose guard lives in the fog memory (the old pins stay).
			var situation = Source(SituationFile);
			Assert.That(Count(situation, "fogMemory.Observe("), Is.EqualTo(1));
			Assert.That(situation, Does.Contain("var frozenSnapshot = fogged ? fogMemory.SnapshotFrozen(enemies) : null;"));
			Assert.That(situation, Does.Contain("var brain = TeamBrain.For(w, player);\n\t\t\tteamMember = brain.Board<TeamMemoryBoard>().Join(player, fogMemory);"), "the memory and resource boards share one resolved TeamBrain");
			Assert.That(situation, Does.Contain("if (!Info.TeamMemory01 || !player.IsBot || IsTraitDisabled)\n\t\t\t\treturn;"), "a human, a disabled bot or the switch off never joins");
			Assert.That(situation, Does.Contain("bool IBotTeamMemory.Armed => teamMember != null && !IsTraitDisabled && fogMemory.TeamServing;"));
		}

		[Test]
		public void TheBoardPassIsIdempotentPerTickBoundedAndAllOrNothing()
		{
			Assert.That(TeamMemoryBoard.WithinBudget(TeamMemoryBoard.PassBudget), Is.True);
			Assert.That(TeamMemoryBoard.WithinBudget(TeamMemoryBoard.PassBudget + 1L), Is.False, "one over: declined whole");
			Assert.That(TeamMemoryBoard.WithinBudget(0), Is.True);
			Assert.That(TeamMemoryBoard.WithinBudget(long.MaxValue), Is.False, "no overflow");

			var board = Source(BoardFile);
			Assert.That(board, Does.Contain("if (core.Tick == tick)\n\t\t\t{\n\t\t\t\tTopUp(world, tick, asker);\n\t\t\t\treturn true;\n\t\t\t}\n\n\t\t\tif (declinedTick == tick)\n\t\t\t\treturn false;"), "a published or a declined tick is not run twice");
			Assert.That(board, Does.Contain("var span = SimAgg.Begin();"), "its own SIM-AGG span");
			Assert.That(Count(board, "SimAgg.End(span, SimPass.BotModule, typeof(TeamMemoryBoard));"), Is.EqualTo(2), "closed on the declined path (Decline) and on the published path");

			var run = board.Substring(board.IndexOf("void Run(World world, int tick, Member asker)", StringComparison.Ordinal));
			var begin = run.IndexOf("core.Begin();", StringComparison.Ordinal);
			Assert.That(begin, Is.GreaterThan(run.LastIndexOf("Decline(tick, span", StringComparison.Ordinal)), "the table is touched only after the last way to decline");
			Assert.That(begin, Is.GreaterThan(run.IndexOf("if (!WithinBudget(work))", StringComparison.Ordinal)));
			Assert.That(run.IndexOf("GatherFrozen(asker, nextCovered, ref work)", StringComparison.Ordinal), Is.LessThan(begin), "the frozen entries are gathered first");
			Assert.That(Count(run, "core.Clear();"), Is.EqualTo(1), "only a team with no living member drops the table");
			Assert.That(run, Does.Contain("var writerAt = TeamMemoryCore<ObservedActor>.WriterOf(alive);"), "the writer is the lowest living member");
			Assert.That(run, Does.Contain("var writer = members[writerAt];"));
			Assert.That(run, Does.Contain("if (m.Observation == null || !m.Observation.Armed)"), "every living member must be on the step 4 board");
			Assert.That(run, Does.Contain("var visible = writer.Observation.VisibleEnemies;"), "live records come from the step 4 list");
			Assert.That(run, Does.Contain("if (!TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead)"), "an entry that left the world or died since the pass is skipped");
			Assert.That(board, Does.Contain("if (core.Contains(frozenOwner, fa.ID))\n\t\t\t\t\tcontinue;"), "a frozen entry never replaces a known id (the old walk's rule)");
			Assert.That(board, Does.Contain("BotFogMemory.FrozenUnrememberable(fa.Hidden, fa.Shrouded, skipFrozen)"), "today's Hidden/Shrouded skip");
			Assert.That(run, Does.Contain("core.End(tick, anyMemberSees, writer.Fog.ObservationTimeoutTicks);"), "a cell counts as seen again when ANY living member sees it");
			Assert.That(board, Does.Contain("if (m.Player.Shroud.IsVisible(cell))"));
		}

		[Test]
		public void TheWriterIsTheOnlyPlaceThatReadsTheFrozenLayerAndNoActorListForTheMemory()
		{
			var board = Code(Source(BoardFile));
			var glue = Code(Source(GlueFile));
			Assert.That(Count(board, "FrozenActorLayer"), Is.EqualTo(1), "one read of each living member's layer per pass");
			Assert.That(Count(board, "FrozenActorsInRegion("), Is.EqualTo(1));
			Assert.That(glue, Does.Not.Contain("FrozenActorLayer").And.Not.Contain("FrozenActorsInRegion"), "the record builders take the frozen actor they are given");
			foreach (var text in new[] { board, glue })
				Assert.That(text, Does.Not.Contain("World.Actors").And.Not.Contain("world.Actors").And.Not.Contain("FindActorsInCircle").And.Not.Contain("CanBeViewedByPlayer"), "fog honesty: the visible set or a frozen layer, nothing live");

			Assert.That(board, Does.Not.Contain("Random"), "no draw");
			Assert.That(board, Does.Not.Contain("in covered)").And.Not.Contain("in nextCovered)").And.Not.Contain("covered.Keys").And.Not.Contain("covered.Values"), "the owner map is looked up, never iterated");
			Assert.That(board, Does.Not.Contain("ApparentInfo"), "the style hook is the record builders'");
			Assert.That(Count(board, "writer.Fog.RecordLive("), Is.EqualTo(1));
			Assert.That(Count(board, "writerFog.RecordFrozen("), Is.EqualTo(1));
			Assert.That(Count(glue, "ApparentInfo("), Is.EqualTo(2), "once per live record and once per frozen record, in the writer's fog memory");
			Assert.That(glue, Does.Contain("if (styleObserver?.CollectAppearance == true && !fa.Hidden && !fa.Shrouded && styleObserver.ApparentInfo(fa, enemy) is ActorInfo apparent)"), "the frozen rule of Observe");
		}

		[Test]
		public void TheDevVerifyIsADevBlockThatOnlyLogsAndNeverDecides()
		{
			var board = Source(BoardFile);
			var glue = Source(GlueFile);
			foreach (var text in new[] { board, glue, Source("mods/CA/Traits/BotModules/BotModuleLogic/TeamMemoryCore.cs") })
				Assert.That(DevBlockScan.ForbiddenCalls(text), Is.Empty, "no DEV block calls a method that may order, claim, release, grant, lease, request or draw");

			foreach (var text in new[] { Code(board), Code(glue) })
				Assert.That(text, Does.Not.Contain("Log.Write(").And.Not.Contain("TEAM-MEMORY").And.Not.Contain("CompareWith").And.Not.Contain("VerifyTeamMemory"), "the release view has no verify code");

			Assert.That(board, Does.Contain("TEAM-MEMORY MISMATCH missing in team table"));
			Assert.That(board, Does.Contain("TEAM-MEMORY MISMATCH extra record neither viewed nor frozen"));
			Assert.That(board, Does.Contain("tick - lastVerifyLogTick >= 250"), "one summary per 250 ticks");
			Assert.That(board, Does.Contain("if (AnyMemberSees(pair.Value.Location))"), "a record missing from the team table is explained by an ally seeing its cell now");
			Assert.That(board, Does.Contain("if (record.LastSeenTick < tick)"), "an older extra record is carried from an earlier pass");
			Assert.That(glue, Does.Contain("if (info.VerifyTeamMemory)\n\t\t\t\treturn false;"), "with the verify on the old walk keeps running next to the team pass");
			Assert.That(Source(FogFile), Does.Contain("VerifyAgainstTeam(enemy);"));
		}

		[Test]
		public void TheNeutralInterfaceDeclaresOnlyWhatSliceOneServesAndTheCoreIsWorldFree()
		{
			var contract = Source("mods/CA/Traits/BotModules/IBotTeamMemory.cs");
			Assert.That(contract, Does.Contain("bool Armed { get; }"));
			Assert.That(contract, Does.Contain("int Generation { get; }"));
			Assert.That(Code(contract), Does.Not.Contain("ObservedActor").And.Not.Contain("Regions").And.Not.Contain("Contacts"), "the members that need the internal record type or a later slice are not declared yet");
			Assert.That(contract, Does.Contain("bool TryEnemyIndiceView(ResourceMapBotModule map, out IndiceEnemyView view);"), "slice 5 declares the harvester view");
			Assert.That(contract, Does.Contain("bool TryKnownSiteCounts(ResourceMapBotModule map, int index, out int ownUnit, out int ownBase, out int neighbourCount, out int nearbyUnit, out int nearbyBase);"), "slice 5 declares the site-threat host (P1-T, by indice index)");

			var core = Code(Source("mods/CA/Traits/BotModules/BotModuleLogic/TeamMemoryCore.cs"));
			Assert.That(core, Does.Not.Contain("World").And.Not.Contain("Actor").And.Not.Contain("Player").And.Not.Contain("Shroud").And.Not.Contain("Random"), "world-free");
			Assert.That(core, Does.Contain("SortedDictionary<uint, TRecord>"), "records iterate by actor id");
		}

		// ---- Fable review of d9031be7: F1, F2, F3, N1, N2 ----

		[Test]
		public void F1_APassWalksTheFrozenLayerOfTheMemberThatAskedAndASecondAskerIsToppedUp()
		{
			var board = Code(Source(BoardFile));
			Assert.That(board, Does.Contain("bool Serve(World world, Member asker)"));
			Assert.That(Count(board, "GatherFrozen("), Is.EqualTo(3), "the definition, the pass (the asker only) and the top-up (the second asker only)");
			Assert.That(board, Does.Contain("GatherFrozen(asker, nextCovered, ref work)"), "the pass walks one layer: the asker's");
			Assert.That(board, Does.Contain("GatherFrozen(asker, covered, ref work)"), "the top-up walks one layer: the second asker's");
			Assert.That(board, Does.Not.Contain("foreach (var m in living)\n\t\t\t{\n\t\t\t\tvar layer"), "no loop over every living member's layer");
			Assert.That(board, Does.Contain("asker.FrozenWalkedTick == tick"), "one walk per member per tick");
			Assert.That(board, Does.Contain("core.Touch();"), "a top-up invalidates cached views");
			Assert.That(Source(BoardFile), Does.Contain("frozen_walks={frozenWalks}"), "the DEV pass line prints the walk count");
		}

		[Test]
		public void F3_ThePassIsDeclinedUnlessEveryLivingMemberIsAlliedWithEveryOther()
		{
			var run = Code(Source(BoardFile));
			run = run.Substring(run.IndexOf("void Run(World world, int tick, Member asker)", StringComparison.Ordinal));
			Assert.That(run, Does.Contain("!a.Player.IsAlliedWith(b.Player)"));
			Assert.That(run, Does.Contain("Decline(tick, span, \"not mutually allied\");"));
			Assert.That(run.IndexOf("not mutually allied", StringComparison.Ordinal), Is.LessThan(run.IndexOf("m.Observation.Armed", StringComparison.Ordinal)), "before any sighting is read");
		}

		[Test]
		public void F2b_OneTableOwnsAnEnemyAtATimeAndTheTeamRecordsReplaceTheOwnTableOnce()
		{
			var glue = Source(GlueFile);
			// GATE3-RES-02: M3-a slice 5 (358818c70) bumps the own table version on the hand-over, so the record pass keyed on it re-reads once.
			Assert.That(glue, Does.Contain("if (handOver.TakeOverByOwnWalk(enemy))\n\t\t\t{\n\t\t\t\tReplaceTable(Table(enemy), team.RememberedRaw(enemy));\n\t\t\t\townTableVersion++;\n\t\t\t}"));
			Assert.That(glue, Does.Contain("handOver.MarkTeamServed(enemy);"));
			Assert.That(glue.IndexOf("if (info.VerifyTeamMemory)\n\t\t\t\treturn false;", StringComparison.Ordinal), Is.LessThan(glue.IndexOf("handOver.MarkTeamServed(enemy);", StringComparison.Ordinal)), "verify mode never hands over: the own table stays the comparison base");
			Assert.That(glue, Does.Not.Contain("SeedTable"), "no per-Rebuild seeding");

			// Pure: a declined streak, a re-serve, a second streak, an enemy the own walk always owned.
			var owner = new TeamHandOver<string>();
			Assert.That(owner.TakeOverByOwnWalk("never served"), Is.False, "an enemy the own walk always maintained is never touched");
			owner.MarkTeamServed("e1");
			owner.MarkTeamServed("e1");
			Assert.That(owner.TakeOverByOwnWalk("e1"), Is.True, "first declined Rebuild: the one hand-over");
			Assert.That(owner.TakeOverByOwnWalk("e1"), Is.False, "second declined Rebuild: the own walk owns it, no seed");
			owner.MarkTeamServed("e1");
			Assert.That(owner.TakeOverByOwnWalk("e1"), Is.True, "served again, then declined: one more hand-over");
			Assert.That(owner.TakeOverByOwnWalk("e1"), Is.False);
		}

		[Test]
		public void F2b_ADeclineStreakDoesNotBringAForgottenRecordBackAndASecondHandOverEqualsTheTeamTable()
		{
			static ObservedActor Rec(uint id, int seen) => new ObservedActor { ActorID = id, LastSeenTick = seen };
			var owner = new TeamHandOver<string>();
			var own = new Dictionary<uint, ObservedActor> { [9] = Rec(9, 5) }; // an old own record from the first stretch
			var team1 = new[] { Rec(1, 100), Rec(2, 100) };
			owner.MarkTeamServed("e");

			// First declined Rebuild: replace once; the old own-only record 9 is gone.
			Assert.That(owner.TakeOverByOwnWalk("e"), Is.True);
			BotFogMemory.ReplaceTable(own, team1);
			Assert.That(own.Keys.OrderBy(k => k).ToArray(), Is.EqualTo(new uint[] { 1, 2 }));

			// The own walk forgets building 1 (its cell is seen empty). A second declined Rebuild must not bring it back.
			own.Remove(1);
			Assert.That(owner.TakeOverByOwnWalk("e"), Is.False);
			Assert.That(own.Keys.OrderBy(k => k).ToArray(), Is.EqualTo(new uint[] { 2 }), "the forgotten record stays forgotten for the whole streak");

			// The team serves again (its table moves on), then a second streak: the own table equals the team's records, not a mix.
			owner.MarkTeamServed("e");
			var team2 = new[] { Rec(2, 400), Rec(3, 400) };
			Assert.That(owner.TakeOverByOwnWalk("e"), Is.True);
			BotFogMemory.ReplaceTable(own, team2);
			Assert.That(own.Keys.OrderBy(k => k).ToArray(), Is.EqualTo(new uint[] { 2, 3 }));
			Assert.That(own[2].LastSeenTick, Is.EqualTo(400), "the team's newer record wins over the own older one");
		}

		[Test]
		public void N1_TheStepFourScanIsTakenBeforeThePassOpensItsSpan()
		{
			var board = Source(BoardFile);
			Assert.That(board.IndexOf("PrimeObservation();", StringComparison.Ordinal), Is.LessThan(board.IndexOf("Run(world, tick, asker);", StringComparison.Ordinal)));
			Assert.That(board, Does.Contain("_ = m.Observation?.Armed;"));
		}
	}
}
