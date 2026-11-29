#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// TEAM-WAVE-01 slice 1 (rows team_wave_trigger and team_wave_fallback; Orchestrator rulings on pending/TEAM_WAVE_01.md). The decisions are pure; the wiring keeps the old text of the pick and the publish behind
	/// the rows, reads only public map data (fog-safe), and ships OFF in code and in classic, armed in the six personality blocks.
	/// </summary>
	[TestFixture]
	public class TeamWaveTest
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		static int Count(string text, string term) => text.Split(new[] { term }, StringSplitOptions.None).Length - 1;

		// ---- the pure rules ----

		[Test]
		public void TheTriggerRowKeepsTheFloorAndOffKeepsTheAgedBars()
		{
			var floor = (Units: 20, Value: 6000);
			var aged = (Units: 55, Value: 16500);
			Assert.That(TeamWaveCA.TriggerBars(true, floor, aged), Is.EqualTo(floor), "row on: the floor only, no age ratchet above it");
			Assert.That(TeamWaveCA.TriggerBars(false, floor, aged), Is.EqualTo(aged), "row off: the bars as before");
		}

		[Test]
		public void EnemyStartsAreTheMapStartsNoOwnOrAlliedHomeHolds()
		{
			var starts = new[] { (10, 10), (50, 10), (90, 10), (10, 60), (90, 60) };
			var homes = new[] { (10, 10), (50, 12) };   // own home on a start; an ally 2 cells off one
			Assert.That(TeamWaveCA.EnemyStarts(starts, homes), Is.EqualTo(new[] { (90, 10), (10, 60), (90, 60) }), "map order, friendly starts dropped");
			Assert.That(TeamWaveCA.EnemyStarts(starts, Array.Empty<(int, int)>()), Is.EqualTo(starts), "no home known: every start may hold an enemy");
		}

		[Test]
		public void AStartOfAFormerAllyBecomesEligibleWhenTheRelationshipTurnsHostile()
		{
			// Terra FIX_STATIC 642f8cad: the module caches only the raw map starts and filters against the CURRENT friendly homes at every use.
			var allStarts = new[] { (10, 10), (50, 10), (90, 10) };   // cached once, before the Backstab switch
			var homesBefore = new[] { (10, 10), (50, 10) };            // own home and an ally
			Assert.That(TeamWaveCA.EnemyStarts(allStarts, homesBefore), Is.EqualTo(new[] { (90, 10) }));

			// Backstab: the ally at (50,10) is an enemy now, so it is no longer a friendly home; the same cached list yields its start.
			var homesAfter = new[] { (10, 10) };
			Assert.That(TeamWaveCA.EnemyStarts(allStarts, homesAfter), Is.EqualTo(new[] { (50, 10), (90, 10) }), "the former ally's start is eligible again");

			// Only the enemy side left: a fallback that used to idle (no unvisited start) now has a target.
			Assert.That(TeamWaveCA.EnemyStarts(new[] { (50, 10) }, homesBefore), Is.Empty);
			Assert.That(TeamWaveCA.EnemyStarts(new[] { (50, 10) }, homesAfter), Has.Count.EqualTo(1));
		}

		[Test]
		public void AStartTenCellsFromAHomeIsFriendlyAndElevenIsNot()
		{
			Assert.That(TeamWaveCA.EnemyStarts(new[] { (10, 0) }, new[] { (0, 0) }), Is.Empty, "exactly 10 cells: the same match as the retreat rally");
			Assert.That(TeamWaveCA.EnemyStarts(new[] { (11, 0) }, new[] { (0, 0) }), Has.Count.EqualTo(1));
			Assert.That(TeamWaveCA.EnemyStarts(new[] { (8, 6) }, new[] { (0, 0) }), Is.Empty, "diagonal: 8-6-10 triangle is 10 cells");
		}

		[Test]
		public void TheHuntOrderTriesTheNearestNeverSentStartFirstAndSkipsASeenOne()
		{
			// (Visible, LastAssigned, DistSq): the order the fallback gets from the shared hunt rule.
			var candidates = new (bool Visible, int LastAssigned, long DistSq)[]
			{
				(false, -1, 900), (false, -1, 400), (true, -1, 100), (false, 500, 50),
			};
			Assert.That(Stalemate01CA.HuntOrder(candidates).ToArray(), Is.EqualTo(new[] { 1, 0, 3 }), "never sent first (nearest first), the one sent before last, the seen one never");
		}

		// ---- the wiring ----

		[Test]
		public void BothRowsAreOffInCodeAndInClassicAndArmedInTheSixBlocksWithTheirOwnAblationIds()
		{
			Assert.That(AblationIds.TeamWaveTrigger, Is.EqualTo("team_wave_trigger"));
			Assert.That(AblationIds.TeamWaveFallback, Is.EqualTo("team_wave_fallback"));

			var info = RepoFile(Bots + "SquadManagerBotModuleCAInfo.TeamWave.cs");
			Assert.That(info, Does.Contain("public readonly bool TeamWaveTriggerEnabled = false;"));
			Assert.That(info, Does.Contain("public readonly bool TeamWaveFallbackEnabled = false;"));

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			var classic = yaml.IndexOf("SquadManagerBotModuleCA@classic:", StringComparison.Ordinal);
			Assert.That(classic, Is.GreaterThan(0));
			Assert.That(yaml[classic..], Does.Not.Contain("TeamWave"), "classic untouched");
			Assert.That(Count(yaml[..classic], "\n\t\tTeamWaveTriggerEnabled: true\n"), Is.EqualTo(6));
			Assert.That(Count(yaml[..classic], "\n\t\tTeamWaveFallbackEnabled: true\n"), Is.EqualTo(6));

			var wiring = RepoFile(Bots + "SquadManagerBotModuleCA.TeamWave.cs");
			Assert.That(wiring, Does.Contain("internal bool TeamWaveTriggerOn => ArmyLaunchArbiterOn && WaveMinActive && Info.TeamWaveTriggerEnabled && !ablateTeamWaveTrigger.Off(Player, AblationIds.TeamWaveTrigger);"));
			Assert.That(wiring, Does.Contain("internal bool TeamWaveFallbackOn => ArmyLaunchArbiterOn && Info.TeamWaveFallbackEnabled && !ablateTeamWaveFallback.Off(Player, AblationIds.TeamWaveFallback);"));
		}

		[Test]
		public void ThePickAndThePublishKeepTheirOldTextAndTheFallbackIsOneLateStepBehindTheRow()
		{
			var team = RepoFile(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(team, Does.Contain("bool TeamLeadPickTarget(WPos from, int now, out WPos target, out uint actorId)"), "the pick itself is untouched");
			Assert.That(team, Does.Contain("var picked = TeamLeadPickTarget(home, now, out var target, out var targetId);\n\t\t\t// TEAM-WAVE-01"));
			Assert.That(team, Does.Contain("if (!picked && why == TeamLeadCA.PublishWhy.Ready && TeamWaveFallbackOn)\n\t\t\t\tpicked = TeamWaveFallbackTarget(now, out target, out targetId);\n\t\t\tteamLeadAllInPicking = false;"),
				"only a ready attack publish whose every tier failed, only with the row on");
			Assert.That(Count(team, "TeamWave"), Is.EqualTo(2), "the row test and the target call, nothing else in the team file");
		}

		[Test]
		public void TheTriggerRowOnlyChoosesBetweenTheFloorAndTheAgedBarAndTheDevRowStillShowsTheAgedFigure()
		{
			var bars = RepoFile(Bots + "SquadManagerBotModuleCA.LatePushBars.cs");
			Assert.That(bars, Does.Contain("return TeamWaveCA.TriggerBars(TeamWaveTriggerOn, bars, (units, value));"));
			Assert.That(bars, Does.Contain("(TeamWaveTriggerOn ? \" team_wave_floor=\" + bars.Units + \"/\" + bars.Value : \"\")"));
			Assert.That(bars.IndexOf("return TeamWaveCA.TriggerBars(", StringComparison.Ordinal), Is.GreaterThan(bars.IndexOf("var cap = LatePushArmyCapNow();", StringComparison.Ordinal)),
				"the all-in and the row-off exits still return before anything is computed");
		}

		[Test]
		public void TheFallbackReadsOnlyPublicMapDataAndTheBotsOwnShroudAndDrawsNoRandomNumber()
		{
			var text = RepoFile(Bots + "SquadManagerBotModuleCA.TeamWave.cs");
			Assert.That(text, Does.Contain("d.Value.Value != \"mpspawn\""), "the map's start positions (public map data)");
			Assert.That(text, Does.Contain("Player.Shroud.IsVisible(cell)"), "what the bot sees now");
			foreach (var banned in new[] { "FindClosestEnemy", "FindActorsInCircle", "World.Actors", "ActorsWithTrait", "FrozenActorLayer", "Random", "Trait<", "ActorMap" })
				Assert.That(text, Does.Not.Contain(banned), "no enemy state, no scan, no RNG (" + banned + ")");

			Assert.That(text, Does.Not.Contain("#if"), "release code: the DEV rows are guarded by the writer, like the other team events");
			Assert.That(text, Does.Contain("DiagnosticTeamEvent(\"team_wave_\" + verdict"), "a DEV line says what the fallback did");
		}
	}
}
