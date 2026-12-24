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
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-WORLD-MODEL-01 step 4: the team visible-enemy set. Core rules are pure; the wiring is pinned from source text (no World fixture exists for these modules).
	[TestFixture]
	public sealed class TeamVisibleSetTest
	{
		sealed class Enemy
		{
			public readonly uint Id;
			public Enemy(uint id) { Id = id; }
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string what) => text.Split(new[] { what }, StringSplitOptions.None).Length - 1;

		static TeamVisibleSetCore<Enemy> Pass(int tick, params (uint Id, ulong Mask)[] candidates)
		{
			var core = new TeamVisibleSetCore<Enemy>();
			Fill(core, tick, candidates);
			return core;
		}

		static void Fill(TeamVisibleSetCore<Enemy> core, int tick, params (uint Id, ulong Mask)[] candidates)
		{
			core.Begin();
			foreach (var (id, mask) in candidates)
				core.Add(id, new Enemy(id), mask);

			core.End(tick);
		}

		[Test]
		public void TheSetIsTheUnionOfWhatMembersViewInTheOrderFed()
		{
			var core = Pass(7, (3, 0b001), (5, 0b100), (8, 0b000), (9, 0b110));
			Assert.That(core.Items.Select(e => e.Id), Is.EqualTo(new uint[] { 3, 5, 9 }), "a candidate nobody views is dropped; the rest keep the fed (actor-id) order");
			Assert.That(core.Tick, Is.EqualTo(7));
		}

		[Test]
		public void EachMemberSeesOnlyItsOwnBits()
		{
			var core = Pass(1, (3, 0b001), (5, 0b100), (9, 0b110));
			Assert.That(core.IsVisibleTo(3, 0), Is.True);
			Assert.That(core.IsVisibleTo(3, 1), Is.False, "detection differs per member: a member that does not view it does not get it");
			Assert.That(core.IsVisibleTo(5, 2), Is.True);
			Assert.That(core.IsVisibleTo(9, 1), Is.True);
			Assert.That(core.IsVisibleTo(9, 0), Is.False);
			Assert.That(core.IsVisibleTo(8, 0), Is.False, "an unknown actor is viewed by nobody");
			Assert.That(core.IsVisibleTo(3, -1), Is.False, "an unregistered member views nothing");
			Assert.That(core.IsVisibleTo(3, TeamVisibleSetCore<Enemy>.MaxMembers), Is.False);
		}

		[Test]
		public void AGroupOfOneIsItsOwnScan()
		{
			var core = Pass(1, (2, 0b1), (4, 0b1), (6, 0b0));
			Assert.That(core.Items.Select(e => e.Id), Is.EqualTo(new uint[] { 2, 4 }));
			Assert.That(core.Items.All(e => core.IsVisibleTo(e.Id, 0)), Is.True);
		}

		[Test]
		public void AReaderHoldingThePublishedListNeverSeesItChangeWhileTheNextPassBuilds()
		{
			var core = Pass(1, (2, 0b1), (4, 0b1));
			var held = core.Items;
			core.Begin();
			core.Add(10, new Enemy(10), 0b1);
			Assert.That(held.Select(e => e.Id), Is.EqualTo(new uint[] { 2, 4 }), "mid-pass the published list is the old one");
			Assert.That(core.IsVisibleTo(2, 0), Is.True, "and so is its overlay");
			core.End(2);
			Assert.That(core.Items.Select(e => e.Id), Is.EqualTo(new uint[] { 10 }));
			Assert.That(core.IsVisibleTo(2, 0), Is.False);
			Assert.That(core.Tick, Is.EqualTo(2));
		}

		[Test]
		public void ADefeatedMemberKeepsItsBitAndItsMaskBitStaysZero()
		{
			// The board never sets the bit of a defeated member (WinState != Undefined), so the survivors' answers and the list are exactly the survivors' union.
			var core = Pass(1, (3, 0b010), (5, 0b000));
			Assert.That(core.Items.Select(e => e.Id), Is.EqualTo(new uint[] { 3 }));
			Assert.That(core.IsVisibleTo(3, 0), Is.False, "the defeated member (bit 0) sees nothing");
			Assert.That(core.IsVisibleTo(3, 1), Is.True);
		}

		[Test]
		public void TheCoreAllocatesNothingOncePerPassBuffersHaveGrown()
		{
			var core = new TeamVisibleSetCore<Enemy>();
			var items = Enumerable.Range(1, 500).Select(i => new Enemy((uint)i)).ToArray();
			void One(int tick)
			{
				core.Begin();
				foreach (var e in items)
					core.Add(e.Id, e, 0b11);

				core.End(tick);
			}

			One(1);
			One(2);
			var before = GC.GetAllocatedBytesForCurrentThread();
			One(3);
			One(4);
			Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(2048), "after both buffers have grown a pass is allocation free");
		}

		[Test]
		public void BenchmarkSixVersusSixPassPrintOnly()
		{
			// Print only (no gate): the pass over a 6v6 mid-game world, 4000 actors, 6 members, about a third of the actors enemies viewed by some member.
			var actors = Enumerable.Range(1, 4000).Select(i => new Enemy((uint)i)).ToArray();
			var core = new TeamVisibleSetCore<Enemy>();
			var sw = Stopwatch.StartNew();
			const int Passes = 200;
			for (var p = 0; p < Passes; p++)
			{
				core.Begin();
				foreach (var e in actors)
				{
					var mask = 0UL;
					if (e.Id % 3 == 0)
						for (var m = 0; m < 6; m++)
							if (((e.Id >> m) & 1) == 0)
								mask |= TeamVisibleSetCore<Enemy>.BitOf(m);

					core.Add(e.Id, e, mask);
				}

				core.End(p);
			}

			TestContext.Out.WriteLine($"TeamVisibleSet core pass over {actors.Length} candidates x 6 members: {sw.Elapsed.TotalMilliseconds / Passes:F3} ms per pass (without the engine's CanBeViewedByPlayer calls); {core.Items.Count} kept");
			Assert.That(core.Items.Count, Is.GreaterThan(0));
		}

		[Test]
		public void AReaderNeverServesAnEntryThatLeftTheWorldOrDiedSinceThePass()
		{
			Assert.That(TeamVisibleSetRules.ServesEntry(true, false), Is.True);
			Assert.That(TeamVisibleSetRules.ServesEntry(false, false), Is.False, "entered a transport after the pass: CanBeViewedByPlayer could still answer true");
			Assert.That(TeamVisibleSetRules.ServesEntry(true, true), Is.False);
			Assert.That(TeamVisibleSetRules.ServesEntry(false, true), Is.False);

			var scan = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.EnemyScan.cs");
			var sm = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			var situation = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(Count(scan, "TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead)"), Is.EqualTo(3), "base scan, high-value list and the air-target pool (S4g TeamViewedEnemies)");
			Assert.That(Count(scan, "TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead)"), Is.EqualTo(Count(scan, "foreach (var a in obs.VisibleEnemies)")), "every walk of the team list skips the entries that left the world or died");
			Assert.That(Count(sm, "TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead)"), Is.EqualTo(2), "desire list and the M13 candidate (S4e)");
			Assert.That(Count(sm, "TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead)"), Is.EqualTo(Count(sm, "foreach (var a in obs.VisibleEnemies)") + Count(sm, "m13Obs.VisibleEnemies.Where(")), "every read of the team list skips the entries that left the world or died");
			Assert.That(Count(situation, "TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead)"), Is.EqualTo(1), "situation snapshot");
		}

		[Test]
		public void TheSwitchesAreOffInCodeAndArmedInTheYaml()
		{
			var module = Source("mods/Cameo/Traits/BotModules/BotTeamObservation.cs");
			Assert.That(module, Does.Contain("public readonly bool TeamVisibleSet01 = false;"));
			Assert.That(module, Does.Contain("if (!Info.TeamVisibleSet01 || !player.IsBot || IsTraitDisabled)\n\t\t\t\treturn;"), "nothing joins a board with the switch off, for a human or for a bot with the trait disabled");
			Assert.That(module, Does.Contain("public bool Armed => board != null && !IsTraitDisabled && board.Serves(world);"), "no board (switch off) or a disabled trait is never armed; S23 item 5 adds: nor a declined pass");

			var info = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.EnemyScan.cs");
			Assert.That(info, Does.Contain("public readonly bool UseTeamVisibleEnemyScan = false;"));
			Assert.That(info, Does.Not.Contain("AggTeamUseTeamVisible"), "not an AggTeam* int field: the parameter registry must not pick it up");

			var ai = Source("packaging/ai.yaml");
			Assert.That(ai, Does.Contain("\tBotTeamObservation:\n\t\tRequiresCondition: genericbot\n\t\tTeamVisibleSet01: true\n"));
			Assert.That(Count(ai, "\tBotTeamObservation:"), Is.EqualTo(1));
			foreach (var personality in new[] { "rush", "turtle", "tech", "expansion", "steamroller", "guerrilla" })
				Assert.That(ai, Does.Contain($"\tSquadManagerBotModuleCA@{personality}:\n\t\tNoBaitChase: true\n\t\tAggTargetThreat: true\n\t\tSquadFireEnabled: true\n\t\tUseSquadPoolFixes: true # ARM-DORMANT-01: switch group BN\n\t\tUseProtectionEpisodeGuard: true # ARM-DORMANT-01: switch group BL\n\t\tUseTeamVisibleEnemyScan: true\n"), personality);

			Assert.That(ai, Does.Not.Contain("SquadManagerBotModuleCA@classic:\n\t\tUseTeamVisibleEnemyScan"), "the classic reference keeps the per-bot scan");
		}

		[Test]
		public void TheWriterIsTheOnlyPlaceThatAsksWhoCanViewTheSet()
		{
			var board = Source("mods/Cameo/Traits/BotModules/BotTeamObservation.cs");
			Assert.That(Count(board, "CanBeViewedByPlayer("), Is.EqualTo(1), "the pass is the one place that builds the set from the engine's visibility");
			Assert.That(Count(board, "in world.Actors)"), Is.EqualTo(1), "one world walk per team pass");
			Assert.That(board, Does.Contain("if (core.Tick == tick || declinedTick == tick)\n\t\t\t\treturn;"), "idempotent per world tick (a published or, since S23 item 5, a declined tick)");
			Assert.That(board, Does.Not.Contain("Random"), "no draw: the pass changes no decision");
			Assert.That(board, Does.Not.Contain("Personality").And.Not.Contain("Condition("), "no internal state of an enemy is read");
		}

		[Test]
		public void TheEnemyScanReadsTheSetWhenArmedAndKeepsTheWalkOtherwise()
		{
			var scan = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.EnemyScan.cs");
			Assert.That(scan, Does.Contain("ArmedTeamObservation() => ArmedTeamObservation(Info.UseTeamVisibleEnemyScan, true);"), "the base scan needs fogged scans: the omniscient legacy scan is not narrowed");
			Assert.That(scan, Does.Contain("teamObservation != null && teamObservation.Armed ? teamObservation : null;"), "Armed is tested at every use");
			Assert.That(scan, Does.Contain("scan.Base ??= BuildScanBase(scan);"));
			Assert.That(Count(scan, "scan.Base ??= "), Is.EqualTo(2), "both Base readers go through BuildScanBase");
			Assert.That(scan, Does.Contain("var units = HighValueCandidatesShared(mainTarget);"));

			// The enemy walks that remain are the fallbacks: the base builder, the fresh reference path, the high-value reference path and the DEV verify.
			var baseBuilder = scan.Substring(scan.IndexOf("List<Actor> BuildScanBase(", StringComparison.Ordinal), 900);
			Assert.That(baseBuilder, Does.Contain("if (obs == null)\n\t\t\t\treturn World.Actors.Where(IsPreferredEnemyUnit).ToList();"), "the fallback is the old walk");
			var sharedStart = scan.IndexOf("List<Actor> HighValueCandidatesShared(", StringComparison.Ordinal);
			var shared = scan.Substring(sharedStart, scan.IndexOf("List<Actor> HighValueCandidatesFresh(", sharedStart, StringComparison.Ordinal) - sharedStart);
			Assert.That(shared, Does.Contain("return HighValueCandidatesFresh(mainTarget);"));
			Assert.That(shared, Does.Not.Contain("World.Actors"), "armed, the high-value list is not a world walk");
			Assert.That(scan, Does.Contain("&& obs.IsVisibleTo(a, Player)"), "the own-visibility test is the per-member overlay");
			Assert.That(scan, Does.Contain("\"team-base (known class: overlay as of the pass)\""), "the DEV verify compares the team base with a fresh walk");
		}

		[Test]
		public void TheSituationSnapshotObservesTheTeamListWhenArmedAndKeepsTheOldListsOtherwise()
		{
			var situation = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(situation, Does.Contain("public readonly bool UseTeamVisibleSituationScan = false;"), "off in code");
			Assert.That(situation, Does.Contain("var teamVisible = fogged ? TeamVisibleByOwner() : null;"), "only in fogged observation: the omniscient branch keeps every actor");
			Assert.That(situation, Does.Contain("if (teamObservation == null || !teamObservation.Armed)\n\t\t\t\treturn null;"), "Armed is tested at every rebuild");
			Assert.That(situation, Does.Contain("IEnumerable<Actor> observed = enemyActors;"), "the old list is the default");
			Assert.That(situation, Does.Contain("fogMemory.Observe(enemy, observed, tick, frozenSnapshot)"));
			Assert.That(situation, Does.Contain("if (!TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead) || !teamObservation.IsVisibleTo(a, player))"), "the list is narrowed to what this bot itself views (and, F1, to entries still in the world)");
			Assert.That(situation, Does.Contain("TEAM-VISIBLE MISMATCH"), "the DEV verify");
			Assert.That(Count(situation, "actorBuckets.Rebuild(player.World.Actors);"), Is.EqualTo(1), "own and allied readers keep the one walk (steps 5 and 8 move them; ALLOC-GC-01 batch 1 refills the lists in place)");

			var ai = Source("packaging/ai.yaml");
			Assert.That(ai, Does.Contain("\tMasterAiBotModule:\n\t\tUseTeamVisibleSituationScan: true\n"));
		}

		[Test]
		public void TheDesireListReadsTheTeamSetWhenArmed()
		{
			var sm = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			var scan = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.EnemyScan.cs");
			Assert.That(scan, Does.Contain("public readonly bool UseTeamVisibleDesireScan = false;"));
			Assert.That(scan, Does.Contain("if (!switchOn || (needFogged && !FoggedScans))\n\t\t\t\treturn null;"), "a fog-gated reader needs fogged scans; the unconditional-visibility readers do not");
			Assert.That(sm, Does.Contain("ArmedTeamObservation(Info.UseTeamVisibleDesireScan, false)"), "the desire list never required fogged scans");
			Assert.That(sm, Does.Contain("if (TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead) && IsPreferredEnemyUnit(a) && obs.IsVisibleTo(a, Player))"), "the old predicate plus the own overlay (and, F1, the in-world skip)");
			Assert.That(sm, Does.Contain("desireEnemies = DesireEnemiesFresh();"), "off = the old walk");
			Assert.That(Count(sm, "World.Actors.Where(a => a.IsInWorld && !a.IsDead\n\t\t\t&& a.CanBeViewedByPlayer(Player) && IsPreferredEnemyUnit(a))"), Is.EqualTo(1), "the walk exists only as the fallback");
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tUseTeamVisibleSeatArmies: true\n\t\tUseTeamVisibleDesireScan: true\n"));
		}

		[Test]
		public void TheSeatArmiesReadTheTeamSetUnderFoggedScans()
		{
			var agg = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.AggTeam.cs");
			Assert.That(Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.EnemyScan.cs"), Does.Contain("public readonly bool UseTeamVisibleSeatArmies = false;"));
			Assert.That(agg, Does.Contain("ArmedTeamObservation(Info.UseTeamVisibleSeatArmies, true)"), "the old test was fog-gated: only under fogged scans");
			Assert.That(agg, Does.Contain("TeamVisibleSetRules.ServesEntry(e.IsInWorld, e.IsDead) && e.Owner != null && obs.IsVisibleTo(e, Player) && IsPreferredEnemyUnit(e)"));
			Assert.That(Count(agg, "foreach (var e in World.Actors)"), Is.EqualTo(2), "the omniscient fallback and the DEV verify; the armed path walks no actor");
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tUseTeamVisibleDesireScan: true\n"));
		}

		[Test]
		public void TheM13CandidateReadsTheTeamSetWhenArmed()
		{
			var sm = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			Assert.That(Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.EnemyScan.cs"), Does.Contain("public readonly bool UseTeamVisibleM13Scan = false;"));
			Assert.That(sm, Does.Contain("ArmedTeamObservation(Info.UseTeamVisibleM13Scan, false)"), "M13LegalTarget was unconditional visibility");
			Assert.That(sm, Does.Contain("m13Obs.VisibleEnemies.Where(a => TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead) && m13Obs.IsVisibleTo(a, Player) && IsPreferredEnemyUnit(a))"));
			Assert.That(sm, Does.Contain(": World.Actors.Where(M13LegalTarget);"), "off = the old walk");
			Assert.That(sm, Does.Contain(".OrderBy(a => (a.CenterPosition - source).LengthSquared).ThenBy(a => a.ActorID)"), "a total order: the pick does not depend on the pool order");
		}

		[Test]
		public void TheStalemateObservationReadsTheTeamSetWhenArmed()
		{
			var st = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.Stalemate.cs");
			Assert.That(Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.EnemyScan.cs"), Does.Contain("public readonly bool UseTeamVisibleStalemateScan = false;"));
			Assert.That(st, Does.Contain("ArmedTeamObservation(Info.UseTeamVisibleStalemateScan, false)"), "the old test was unconditional visibility");
			Assert.That(st, Does.Contain("IEnumerable<Actor> observedSource = obs != null ? obs.VisibleEnemies : World.Actors;"));
			Assert.That(st, Does.Contain("|| !(obs != null ? obs.IsVisibleTo(a, Player) : a.CanBeViewedByPlayer(Player)))"), "the overlay replaces the live test only for the team list");
			Assert.That(st, Does.Contain("if (a.IsDead || !a.IsInWorld || a.OccupiesSpace == null"), "dead and out-of-world entries are skipped as before");
		}

		[Test]
		public void TheAirTargetSearchesReadTheTeamPoolWhenArmed()
		{
			var air = Source("mods/CA/Traits/BotModules/Squads/States/AirStatesCA.cs");
			var scan = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.EnemyScan.cs");
			Assert.That(scan, Does.Contain("public readonly bool UseTeamVisibleAirScan = false;"));
			Assert.That(scan, Does.Contain("ArmedTeamObservation(Info.UseTeamVisibleAirScan, needFogged)"));
			Assert.That(air, Does.Contain("owner.SquadManager.AirTargetPool(false).Where(a => owner.SquadManager.IsPreferredEnemyAircraft(a) &&"), "the closest-air-target search: its old visibility test was unconditional");
			Assert.That(air, Does.Contain("owner.SquadManager.AirTargetPool(true).Where(t => owner.SquadManager.IsPreferredObservedEnemyUnit(t)"), "the air-squad candidate list: its old test was fog-gated");
			Assert.That(Count(air, "World.Actors"), Is.EqualTo(0), "no air state walks the world itself any more");
			Assert.That(air, Does.Contain("owner.SquadManager.IsNotHiddenUnit(a) &&"), "the predicates are unchanged");
		}

		[Test]
		public void TheTurretSupportPictureReadsTheTeamSetWhenArmed()
		{
			var bb = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs"), Does.Contain("public readonly bool UseTeamVisibleTurretScan = false;"));
			Assert.That(bb, Does.Contain("foreach (var enemy in TurretScanEnemies())"), "the picture's loop reads the candidates through the one helper");
			Assert.That(bb, Does.Contain("if (baseBuilder.Info.UseTeamVisibleTurretScan)"));
			Assert.That(bb, Does.Contain("TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead) && obs.IsVisibleTo(a, player)"));
			Assert.That(bb, Does.Contain("return world.ActorsHavingTrait<Mobile>();"), "the off path is the old walk");
			Assert.That(bb, Does.Contain("|| !enemy.CanBeViewedByPlayer(player) || !enemy.Info.HasTraitInfo<AttackBaseInfo>() || !enemy.Info.HasTraitInfo<MobileInfo>())"), "the old predicates stay, plus Mobile for the team list");
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("UseTeamVisibleTurretScan: true"));
		}

		[Test]
		public void TheObservedMinelayerPicksFromTheTeamSetWhenArmed()
		{
			var ml = Source("mods/Cameo/Traits/BotModules/ObservedMinelayerBotModule.cs");
			Assert.That(ml, Does.Contain("public readonly bool UseTeamVisibleMinelayerScan = false;"));
			Assert.That(ml, Does.Contain("foreach (var a in ObservedScanActors())"), "the pick walks the candidates through the one helper");
			Assert.That(ml, Does.Contain("if (Info.UseTeamVisibleMinelayerScan)"));
			Assert.That(ml, Does.Contain("TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead) && obs.IsVisibleTo(a, player)"));
			Assert.That(ml, Does.Contain("return world.Actors;"), "the off path is the old walk");
			Assert.That(ml, Does.Contain("if (actor == null || !actor.CanBeViewedByPlayer(player))"), "the predicate keeps its visibility test");
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("UseTeamVisibleMinelayerScan: true"));
		}

		[Test]
		public void TheBoardPassIsBoundedAndAllOrNothing()
		{
			Assert.That(TeamVisibleBoard.WithinBudget(4000, 6), Is.True, "6v6 with 4000 enemy actors: 24000 calls");
			Assert.That(TeamVisibleBoard.WithinBudget(4001, 6), Is.False, "one over: declined whole");
			Assert.That(TeamVisibleBoard.WithinBudget(0, 0), Is.True);
			Assert.That(TeamVisibleBoard.WithinBudget(int.MaxValue, 2), Is.False, "no overflow");

			var board = Source("mods/Cameo/Traits/BotModules/BotTeamObservation.cs");
			Assert.That(board, Does.Contain("var span = SimAgg.Begin();"), "the writer has its own SIM-AGG span");
			Assert.That(Count(board, "SimAgg.End(span, SimPass.BotModule, typeof(TeamVisibleBoard));"), Is.EqualTo(2), "closed on the declined path and on the published path");
			Assert.That(board, Does.Contain("if (core.Tick == tick || declinedTick == tick)"), "a declined tick is not retried by the next reader");
			Assert.That(board, Does.Contain("public bool Armed => board != null && !IsTraitDisabled && board.Serves(world);"), "a declined pass leaves every reader on its own scan");
			Assert.That(board, Does.Contain("TEAM-VISIBLE declined tick={tick} candidates={candidates.Count} living={living}"), "S1: a declined pass is logged in DEV");
			Assert.That(board, Does.Contain("tick - lastDeclineLogTick >= 250"), "S1: the decline line is rate-limited");
			Assert.That(board, Does.Contain("if (!WithinBudget(candidates.Count, living))"));
			var refresh = board.Substring(board.IndexOf("public void Refresh(World world)", StringComparison.Ordinal));
			Assert.That(refresh.IndexOf("core.Begin();", StringComparison.Ordinal), Is.GreaterThan(refresh.IndexOf("if (!WithinBudget(", StringComparison.Ordinal)), "nothing is written before the budget check, so no partial list exists");
			Assert.That(board, Does.Contain("Every bit of the mask is that member's OWN"), "S23 (a): the group is not a visibility claim");
			Assert.That(Source("mods/CA/Traits/BotModules/IBotTeamObservation.cs"), Does.Contain("AND the board served this tick"));
			var brain = Source("mods/Cameo/Traits/BotModules/TeamBrain.cs");
			Assert.That(brain, Does.Contain("BotTeam.SameTeam(player, p)"), "the group key is the alliance by mask (TEAM-SEATS-01): the Ally relation without the engine's defeated-player shortcut");
		}

		[Test]
		public void TheRegistryHasBothRowsAndTheReaderNeedsTheWriter()
		{
			var spec = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools/tests/fixtures/increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(spec, Does.Contain("team_visible_set: neutral"));
			Assert.That(spec, Does.Contain("team_visible_enemy_scan: neutral"));
			Assert.That(spec, Does.Contain("team_visible_enemy_scan: [team_visible_set]"));
			Assert.That(spec, Does.Contain("team_visible_situation_scan: neutral"));
			Assert.That(spec, Does.Contain("team_visible_situation_scan: [team_visible_set]"));
			Assert.That(spec, Does.Contain("    MasterAiBotModule:\n      UseTeamVisibleSituationScan: true"));
			Assert.That(spec, Does.Contain("    BotTeamObservation:\n      TeamVisibleSet01: true"));
			Assert.That(spec, Does.Contain("    SquadManagerBotModuleCA:\n      UseTeamVisibleEnemyScan: true"));
		}
	}
}
