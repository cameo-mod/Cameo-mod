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
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>ARMY-BLOB-01 F1c (row tl_blob_all): the quiet guard above its floor and idle raiders join the blob before it engages.</summary>
	[TestFixture]
	public sealed class ArmyBlob01cTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Bots = "mods/CA/Traits/BotModules/";

		[Test]
		public void F1cIsOffInCodeAndArmedInTheSixGenericBlocks()
		{
			Assert.That(AblationIds.TeamLeadBlobAll, Is.EqualTo("tl_blob_all"));
			Assert.That(Source(Bots + "SquadManagerBotModuleCAInfo.ArmyBlob.cs"), Does.Contain("public readonly bool TeamLeadBlobAll = false;"));
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tTeamLeadBlobAll: true\n").Count, Is.EqualTo(6), "armed in the six generic blocks, not in classic");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.ArmyBlob.cs"),
				Does.Contain("internal bool TeamLeadBlobAllOn => TeamLeadOn && Info.TeamLeadBlobAll && !ablateTlBlobAll.Off(Player, AblationIds.TeamLeadBlobAll);"));
		}

		[Test]
		public void TheQuietGuardSendsEveryJoinableUnitButTheFloorStillKeepsItsMinimum()
		{
			var lend = Source(Bots + "SquadManagerBotModuleCA.GuardLend.cs");
			var late = lend.IndexOf("lend = LatePushLend(guard, lend);", StringComparison.Ordinal);
			var all = lend.IndexOf("if (TeamLeadBlobAllOn && GuardFloorOn)\n\t\t\t\tlend = armyGuardLend.Count;", StringComparison.Ordinal);
			var floor = lend.IndexOf("if (GuardFloorOn)\n\t\t\t\tlend = GuardFloorLend(guard, lend);", StringComparison.Ordinal);
			Assert.That(late, Is.GreaterThan(0));
			Assert.That(all, Is.GreaterThan(late), "after the ordinary share and the late-push commit");
			Assert.That(floor, Is.GreaterThan(all), "the floor narrows the whole guard: the learned minimum stays home");
			Assert.That(lend, Does.Contain("if (!ArmyGuardLendOn || order.Pushed || ArmyGuardLentFor(order) || !ArmyGuardPick(out var guard))"), "only before the push");
		}

		[Test]
		public void ANewGuerrillaSquadThatPicksItsOwnTargetIsNotTaken()
		{
			// Fable FIX F1: the squad is born idle with no target; the clock starts, the window is not over, the squad updates and picks its raid; the clock is cleared.
			var since = TeamLeadRaider.NoJobSince(-1, idleNoTarget: true, now: 100);
			Assert.That(since, Is.EqualTo(100));
			Assert.That(TeamLeadRaider.HasNoJob(since, 100, 250), Is.False, "not on its first pass");
			since = TeamLeadRaider.NoJobSince(since, idleNoTarget: false, now: 140);
			Assert.That(since, Is.EqualTo(-1), "its own pick found a raid: it has a job");
			Assert.That(TeamLeadRaider.HasNoJob(since, 9000, 250), Is.False);
		}

		[Test]
		public void ARaiderIdleWithNoTargetForTheWholeWindowHasNoJob()
		{
			var since = TeamLeadRaider.NoJobSince(-1, true, 100);
			since = TeamLeadRaider.NoJobSince(since, true, 200);
			Assert.That(since, Is.EqualTo(100), "the clock keeps its start");
			Assert.That(TeamLeadRaider.HasNoJob(since, 349, 250), Is.False);
			Assert.That(TeamLeadRaider.HasNoJob(since, 350, 250), Is.True);
		}

		[Test]
		public void TheRaidBlobSplitKeepsTheLearnedShareRaiding()
		{
			Assert.That(TeamLeadRaider.ShareAllows(0, 4, 10, 50), Is.True);
			Assert.That(TeamLeadRaider.ShareAllows(4, 2, 10, 50), Is.False, "6 of 10 is over half");
			Assert.That(TeamLeadRaider.ShareAllows(3, 2, 10, 50), Is.True, "5 of 10 is half");
			Assert.That(TeamLeadRaider.ShareAllows(0, 1, 10, 0), Is.False, "0 = no raider joins");
			Assert.That(TeamLeadRaider.ShareAllows(6, 4, 10, 100), Is.True);
			Assert.That(TeamLeadRaider.ShareAllows(0, 0, 10, 100), Is.False, "an empty squad never joins");

			var table = new TeamLeadRaiderTable(50, 250);
			Assert.That((table.BlobPct, table.IdleTicks), Is.EqualTo((50, 250)), "the prior is the yaml");
			table.Override(TeamLeadRaiderTable.BlobPercentKey, 140);
			table.Override(TeamLeadRaiderTable.IdleKey, 99999);
			Assert.That((table.BlobPct, table.IdleTicks), Is.EqualTo((100, TeamLeadRaiderTable.MaxIdleTicks)), "the learner is clamped");
			table.Override(TeamLeadRaiderTable.IdleKey, 0);
			Assert.That(table.IdleTicks, Is.EqualTo(TeamLeadRaiderTable.MinIdleTicks), "never below the safety floor");
			Assert.That(new TeamLeadRaiderTable(50, 0).IdleTicks, Is.EqualTo(75), "a prior of 0 is lifted to the floor");
		}

		[Test]
		public void AtTheFloorWindowANewSquadIsNotTakenOnItsFirstPass()
		{
			// Fable FIX (review be12fdb4): the learner may reach the floor; a squad with no target before its first update is still not taken on its first prepare pass.
			var floor = new TeamLeadRaiderTable(50, 0).IdleTicks;
			Assert.That(floor, Is.GreaterThan(0));
			var since = TeamLeadRaider.NoJobSince(-1, idleNoTarget: true, now: 500);
			Assert.That(TeamLeadRaider.HasNoJob(since, 500, floor), Is.False, "first pass: not taken");
			Assert.That(TeamLeadRaider.HasNoJob(since, 500 + floor - 1, floor), Is.False);
			Assert.That(TeamLeadRaider.HasNoJob(since, 500 + floor, floor), Is.True, "still idle with no target for the whole floor window: no job");
		}

		[Test]
		public void ARaiderWithNoJobJoinsOnlyAGatheringOrderWithinTheShareAndAMarchingOneKeepsRaiding()
		{
			var lead = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var recall = lead.IndexOf("DiagnosticSquadEvent(s, \"team_join\", reason: \"raider_recall seq=\" + recalled.Seq);", StringComparison.Ordinal);
			var join = lead.IndexOf("if (TeamLeadBlobAllOn && TeamLeadQuietRaider(s, World.WorldTick) && TeamLeadOpenOrder() is { Pushed: false } gathering && TeamLeadRaiderShareAllows(s))\n" +
				"\t\t\t{\n\t\t\t\tDiagnosticSquadEvent(s, \"team_join\", reason: \"blob_all seq=\" + gathering.Seq);\n" +
				"\t\t\t\ts.FuzzyStateMachine.ChangeState(s, new TeamLeadGatherStateCA(gathering), false);\n\t\t\t\treturn true;\n\t\t\t}", StringComparison.Ordinal);
			var joint = lead.IndexOf("if (s.IsValid && s.Type is SquadCAType.Guerrilla or SquadCAType.Harass && TeamLeadJointHarassOn)", StringComparison.Ordinal);
			Assert.That(recall, Is.GreaterThan(0));
			Assert.That(join, Is.GreaterThan(recall), "after the late recall");
			Assert.That(joint, Is.GreaterThan(join), "before the joint harass group takes the squad");
			Assert.That(lead.IndexOf("if (s.PressureHeld)\n\t\t\t\treturn true;", StringComparison.Ordinal), Is.LessThan(join), "a pressure play answers to the director first");

			var blob = Source(Bots + "SquadManagerBotModuleCA.ArmyBlob.cs");
			Assert.That(blob, Does.Contain("if (!s.IsValid || s.Type != SquadCAType.Guerrilla || s.IsHunting\n" +
				"\t\t\t\t|| ReferenceEquals(s, stalemateSquad) || s.M13Response || ReferenceEquals(s, m13IntentSquad) || ReferenceEquals(s, m13ResponseSquad))\n\t\t\t{\n\t\t\t\ts.TlNoJobSinceTick = -1;\n\t\t\t\treturn false;\n\t\t\t}"),
				"guerrilla only (a harass squad idles in its own state)");
			Assert.That(blob, Does.Contain("var idleNoTarget = AggTeamIsQuietState(s.FuzzyStateMachine?.CurrentState) && !AggTeamSquadDefends(s) && !s.IsTargetValid;\n" +
				"\t\t\ts.TlNoJobSinceTick = TeamLeadRaider.NoJobSince(s.TlNoJobSinceTick, idleNoTarget, now);\n" +
				"\t\t\treturn TeamLeadRaider.HasNoJob(s.TlNoJobSinceTick, now, TeamLeadRaiderParameters.IdleTicks);"), "idle with no target for the learned window; a marching or fighting raider has a job");
			Assert.That(blob, Does.Contain("return TeamLeadRaider.ShareAllows(joined, s.Units.Count, total, TeamLeadRaiderParameters.BlobPct);"));
			// Fable FIX F3: both numbers are learned values through the knob seam, with the yaml prior and the registry bounds.
			Assert.That(blob, Does.Contain("TeamLeadRaiderKnob(TeamLeadRaiderTable.BlobPercentKey, Info.TeamLeadRaiderBlobPercent, 0, 100),\n" +
				"\t\t\tTeamLeadRaiderKnob(TeamLeadRaiderTable.IdleKey, Info.TeamLeadRaiderIdleTicks, TeamLeadRaiderTable.MinIdleTicks, TeamLeadRaiderTable.MaxIdleTicks));"));
			Assert.That(blob, Does.Contain("teamLeadRaiderKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();"));
			Assert.That(blob, Does.Contain("return RefineryLearn.Resolve(teamLeadRaiderKnobs, key, prior, min, max);"));
			Assert.That(TeamLeadRaiderTable.BlobPercentKey, Is.EqualTo("tl.raider_blob_pct"));
			Assert.That(TeamLeadRaiderTable.IdleKey, Is.EqualTo("tl.raider_idle_ticks"));

			var registry = Source("packaging/learnables.yaml");
			Assert.That(registry, Does.Contain("\n    tl.raider_blob_pct:\n        rank: 97\n"));
			Assert.That(registry, Does.Contain("\n        knob: TeamLeadRaiderBlobPercent\n        bounds: min=0,max=100,safety_floor=0,unit=percent\n        prior: 50\n"));
			Assert.That(registry, Does.Contain("\n    tl.raider_idle_ticks:\n        rank: 98\n"));
			Assert.That(registry, Does.Contain("\n        knob: TeamLeadRaiderIdleTicks\n        bounds: min=75,max=3000,safety_floor=75,unit=ticks\n        prior: 250\n"));
			var info = Source(Bots + "SquadManagerBotModuleCAInfo.ArmyBlob.cs");
			Assert.That(info, Does.Contain("public readonly int TeamLeadRaiderIdleTicks = 250;"));
			Assert.That(info, Does.Contain("public readonly int TeamLeadRaiderBlobPercent = 50;"));
		}
	}
}
