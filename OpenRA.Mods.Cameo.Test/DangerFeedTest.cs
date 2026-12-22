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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-WORLD-MODEL-01 step 6 (M3-b) S1/S2: the world-free ring (order, cursors, overflow, two readers), the team board, and the source pins for
	// the writer (K1: the first statement of DeliverAttack's unsynced block; Damaged never writes; one writer call site).
	[TestFixture]
	public sealed class DangerFeedTest
	{
		static BotDangerEvent Hit(int tick, uint victim, int damage) =>
			new(tick, victim, null, null, true, false, true, new CPos(1, 1), 0u, null, null, false, false, false, false, CPos.Zero, CPos.Zero, false, damage);

		[Test]
		public void Ring_ReturnsAppendedItemsOldestFirstAndAdvancesTheCursor()
		{
			var core = new DangerFeedCore<int>(8);
			core.Append(1);
			core.Append(2);
			core.Append(3);

			var into = new List<int>();
			var cursor = core.ReadSince(0, into, out var dropped);
			Assert.That(into, Is.EqualTo(new[] { 1, 2, 3 }));
			Assert.That(cursor, Is.EqualTo(3));
			Assert.That(dropped, Is.EqualTo(0));

			core.Append(4);
			into.Clear();
			cursor = core.ReadSince(cursor, into, out dropped);
			Assert.That(into, Is.EqualTo(new[] { 4 }), "a cursor reads only what came after it");
			Assert.That(cursor, Is.EqualTo(4));
			Assert.That(dropped, Is.EqualTo(0));
		}

		[Test]
		public void Ring_AnEmptyReadKeepsTheCursor()
		{
			var core = new DangerFeedCore<int>(4);
			core.Append(7);
			var into = new List<int>();
			var cursor = core.ReadSince(1, into, out var dropped);
			Assert.That(into, Is.Empty);
			Assert.That(cursor, Is.EqualTo(1));
			Assert.That(dropped, Is.EqualTo(0));
		}

		[Test]
		public void Ring_OverflowKeepsTheNewestItemsAndCountsTheLoss()
		{
			var core = new DangerFeedCore<int>(4);
			for (var i = 1; i <= 10; i++)
				core.Append(i);

			var into = new List<int>();
			var cursor = core.ReadSince(0, into, out var dropped);
			Assert.That(into, Is.EqualTo(new[] { 7, 8, 9, 10 }), "the ring holds the newest capacity items");
			Assert.That(dropped, Is.EqualTo(6), "items 1..6 were overwritten before the first read");
			Assert.That(cursor, Is.EqualTo(10));
		}

		[Test]
		public void Ring_TwoReadersWithDifferentCursorsEachGetTheirOwnTail()
		{
			var core = new DangerFeedCore<int>(4);
			core.Append(1);
			core.Append(2);
			core.Append(3);

			var a = new List<int>();
			var cursorA = core.ReadSince(0, a, out _);
			Assert.That(cursorA, Is.EqualTo(3));

			core.Append(4);
			core.Append(5);

			var b = new List<int>();
			var cursorB = core.ReadSince(0, b, out var droppedB);
			Assert.That(b, Is.EqualTo(new[] { 2, 3, 4, 5 }));
			Assert.That(droppedB, Is.EqualTo(1), "reader B fell behind by one item");
			Assert.That(cursorB, Is.EqualTo(5));

			var againA = new List<int>();
			cursorA = core.ReadSince(cursorA, againA, out var droppedA);
			Assert.That(againA, Is.EqualTo(new[] { 4, 5 }), "reader A is unaffected by reader B's cursor");
			Assert.That(droppedA, Is.EqualTo(0));
			Assert.That(cursorA, Is.EqualTo(5));
		}

		[Test]
		public void Ring_RejectsAnEmptyCapacity()
		{
			Assert.That(() => new DangerFeedCore<int>(0), Throws.TypeOf<ArgumentOutOfRangeException>());
		}

		[Test]
		public void Board_IsArmedPerOwnerAndRecordsInOrder()
		{
			var board = new DangerFeedBoard();
			Assert.That(board.Sequence, Is.EqualTo(0));
			Assert.That(board.ArmedFor(null), Is.False, "nothing is armed until a writer arms it");

			var ev1 = Hit(10, 1u, 5);
			var ev2 = Hit(11, 2u, 7);
			board.Record(ev1);
			board.Record(ev2);
			Assert.That(board.Sequence, Is.EqualTo(2));

			var into = new List<BotDangerEvent>();
			var cursor = board.ReadSince(0, into, out var dropped);
			Assert.That(into, Is.EqualTo(new[] { ev1, ev2 }));
			Assert.That(cursor, Is.EqualTo(2));
			Assert.That(dropped, Is.EqualTo(0));
		}

		[Test]
		public void Board_RingCapacityIsTheDocumentedBudget()
		{
			Assert.That(DangerFeedBoard.RingCapacity, Is.EqualTo(512), "a fixed perf budget: change it only with a parity re-run");
		}

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		static string Between(string text, string start, string end)
		{
			var from = text.IndexOf(start, StringComparison.Ordinal);
			Assert.That(from, Is.GreaterThanOrEqualTo(0), "start marker: " + start);
			var to = text.IndexOf(end, from + start.Length, StringComparison.Ordinal);
			Assert.That(to, Is.GreaterThan(from), "end marker: " + end);
			return text.Substring(from, to - from);
		}

		static int Count(string text, string term) => text.Split(new[] { term }, StringSplitOptions.None).Length - 1;

		[Test]
		public void K1_TheWriterIsTheFirstStatementOfTheUnsyncedBlockOfDeliverAttack()
		{
			var bot = RepoFile("OpenRA.Mods.Cameo/Traits/ModularBot.cs");
			var deliver = Between(bot, "void DeliverAttack(Actor self, AttackInfo e, bool gatedPath, int hitTick)", "/// <summary>HOTFIX-RR-01 B");
			var block = Between(deliver, "Sync.RunUnsynced(", "foreach (var t in attackResponseModules)");
			Assert.That(block, Does.Contain("RecordDangerEvent(self, e);"), "the writer sits in the unsynced block");
			var before = block.Substring(0, block.IndexOf("RecordDangerEvent(self, e);", StringComparison.Ordinal));
			Assert.That(before, Does.Not.Contain(";"), "no statement runs before the writer (it is the first statement of the block)");
			Assert.That(Count(bot, "RecordDangerEvent(self, e);"), Is.EqualTo(1), "one writer call site (DeliverAttack), so one record per delivered notice");
		}

		[Test]
		public void K1_DamagedNeverWritesTheFeed()
		{
			var bot = RepoFile("OpenRA.Mods.Cameo/Traits/ModularBot.cs");
			var damaged = Between(bot, "void INotifyDamage.Damaged(Actor self, AttackInfo e)", "// 6.3: today's Damaged body");
			Assert.That(damaged, Does.Not.Contain("RecordDangerEvent"), "a writer in Damaged would record notices the readers never receive (queued drops)");
			Assert.That(damaged, Does.Not.Contain("dangerBoard"));
		}

		[Test]
		public void S2_TheWriterIsArmedOnceFromActivateAndOnlyWithTheSwitch()
		{
			var bot = RepoFile("OpenRA.Mods.Cameo/Traits/ModularBot.cs");
			Assert.That(Count(bot, "ArmDangerFeed(p);"), Is.EqualTo(1), "armed once, from Activate, before any hit");
			Assert.That(bot, Does.Contain("public readonly bool DangerFeed01 = false;"), "the writer switch is off in code");

			var feed = RepoFile("OpenRA.Mods.Cameo/Traits/ModularBot.DangerFeed.cs");
			Assert.That(feed, Does.Contain("if (!info.DangerFeed01)"), "no board and no arming without the switch");
			Assert.That(feed, Does.Contain("if (dangerBoard == null || !dangerBoard.ArmedFor(self.Owner))"));
		}

		[Test]
		public void S2_TheWriterRecordsRawFactsOnly()
		{
			var feed = RepoFile("OpenRA.Mods.Cameo/Traits/ModularBot.DangerFeed.cs");
			var body = Between(feed, "void RecordDangerEvent(Actor self, AttackInfo e)", "\t}\n}");
			Assert.That(body, Does.Not.Contain("new List"), "no allocation per hit");
			Assert.That(body, Does.Not.Contain("ToString"), "no string work per hit");
			Assert.That(body, Does.Contain("attacker.CanBeViewedByPlayer(self.Owner)"), "the visibility fact is computed once, at delivery");
		}

		[Test]
		public void S3c_LanesDrainsBeforeEveryReadAndItsAttackResponseIsIdleWhenFed()
		{
			var lanes = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/DefenseCoveragePlanner.Lanes.cs");
			Assert.That(Count(lanes, "DrainLaneFeed();"), Is.EqualTo(3), "the three reads: ExtraDefencePermille, PickLane, IssueTraitData");
			var extra = Between(lanes, "int IBotDefenceLaneBudget.ExtraDefencePermille", "int PickLane(");
			Assert.That(extra.IndexOf("DrainLaneFeed();", StringComparison.Ordinal), Is.LessThan(extra.IndexOf("RefreshLaneKnobs();", StringComparison.Ordinal)),
				"the drain runs before the knobs and the decay of the read");
			Assert.That(lanes, Does.Contain("if (!Info.LaneDefences || !LanesArmed || (DangerFeedArmed && !DangerFeedParity.Verify))"), "the attack response is idle when fed");
			var planner = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/DefenseCoveragePlanner.cs");
			Assert.That(planner, Does.Contain("public readonly bool DangerFeedLanes = false;"), "the switch is in the info, default off");
		}

		[Test]
		public void S3c_TheLaneDrainAppliesOnlyOwnVictimsAtTheEventTick()
		{
			var lanes = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/DefenseCoveragePlanner.Lanes.cs");
			var drain = Between(lanes, "void DrainLaneFeed()", "// DEV parity and the drop check");
			Assert.That(drain, Does.Contain("if (ev.VictimOwner == player)"), "K2: one owner filter per reader");
			var apply = Between(lanes, "void ApplyLaneHit(BotDangerEvent ev)", "void IBotRespondToAttack.RespondToAttack");
			Assert.That(apply, Does.Not.Contain("world.WorldTick"), "K3: each hit is applied at its own tick, never at the drain's tick");
			Assert.That(apply, Does.Contain("target.Hit(bucket, ev.Tick, ev.Damage,"));
		}

		[Test]
		public void S3c_TheTeamBoardDrainsEachMemberBeforeItReadsItsLanes()
		{
			var brain = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/TeamBrain.cs");
			var sync = Between(brain, "public void SyncMembers(", "public void Decay(int tick");
			Assert.That(sync, Does.Contain("m.Sync();"));
			var lanes = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/DefenseCoveragePlanner.Lanes.cs");
			Assert.That(Count(lanes, "laneBoard.SyncMembers(LaneMemberAdmitted);"), Is.EqualTo(2), "before the ally read in ExtraDefencePermille and in PickLane");
			Assert.That(lanes, Does.Contain("laneMember.Sync = DrainLaneFeed;"));
		}

		[Test]
		public void S3a_ArmyStagingDrainsAtBotTickBeforeTheGateAndItsAttackResponseIsIdleWhenFed()
		{
			var src = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/ArmyStagingBotModule.cs");
			var botTick = Between(src, "void IBotTick.BotTick(IBot bot)", "var tick = world.WorldTick;");
			Assert.That(botTick, Does.Contain("DrainDangerFeed();"), "the drain runs first, before the trait gate");
			Assert.That(botTick.IndexOf("DrainDangerFeed();", StringComparison.Ordinal), Is.LessThan(botTick.IndexOf("IsTraitDisabled", StringComparison.Ordinal)));
			Assert.That(Count(src, "DrainDangerFeed();"), Is.EqualTo(1), "one drain site: Recompute is only called from BotTick");
			var respond = Between(src, "void IBotRespondToAttack.RespondToAttack(", "var plan = Plan;");
			Assert.That(respond, Does.Contain("if (DangerFeedArmed && !DangerFeedParity.Verify)\n\t\t\t\treturn;"));
		}

		[Test]
		public void S3a_ArmyStagingAppliesOnlyOwnVictimsAtTheEventTick()
		{
			var src = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/ArmyStagingBotModule.cs");
			var drain = Between(src, "void DrainDangerFeed()", "// DEV parity and the drop check");
			Assert.That(drain, Does.Contain("if (ev.VictimOwner == player && !IsTraitDisabled)"), "K2: one owner filter");
			var apply = Between(src, "void ApplyAttack(BotDangerEvent ev, bool shadow)","void IBotRespondToAttack.RespondToAttack(");
			Assert.That(apply, Does.Not.Contain("world.WorldTick"), "K3: the event's own tick");
			Assert.That(apply, Does.Contain("var tick = ev.Tick;"));
			Assert.That(apply, Does.Contain("table[ev.AttackerId] = known;"));
		}

		[Test]
		public void S3b_ScoutDrainsBeforeEveryReadAndBeforeItsMembershipChanges()
		{
			var scout = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/ScoutBotModule.cs");
			Assert.That(Count(scout, "DrainDangerFeed();"), Is.EqualTo(5),
				"BotTick (after the scan gate), TryPickScoutCell, RememberedEnemyThreatAt, its recent-only overload (CRAWL FULL COMMIT S3-d 98467b650: a new read, so it drains too), DangerByRegion");
			var botTick = Between(scout, "void IBotTick.BotTick(IBot bot)", "scouts.RemoveAll(");
			Assert.That(botTick, Does.Contain("DrainDangerFeed();"), "the drain precedes the first membership change of the tick");
			var respond = Between(scout, "void IBotRespondToAttack.RespondToAttack(", "if (e.Attacker == null");
			Assert.That(respond, Does.Contain("if (DangerFeedArmed && !DangerFeedParity.Verify)\n\t\t\t\treturn;"));
		}

		[Test]
		public void S3b_ScoutAppliesOwnVictimsAtTheEventTickAndKeepsTheScoutGate()
		{
			var scout = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/ScoutBotModule.cs");
			var drain = Between(scout, "void DrainDangerFeed()", "// DEV parity and the drop check");
			Assert.That(drain, Does.Contain("if (ev.VictimOwner == player)"), "K2: one owner filter");
			var apply = Between(scout, "void ApplyAttack(BotDangerEvent ev, bool shadow)","void IBotRespondToAttack.RespondToAttack(");
			Assert.That(apply, Does.Not.Contain("world.WorldTick"), "K3: the event's own tick");
			Assert.That(apply, Does.Contain("scouts.Any(u => u.Actor.ActorID == ev.VictimId)"), "the scout gate, on the victim's id");
			Assert.That(apply, Does.Contain("if (ScoutFogGuardOn && !ev.AttackerVisibleToVictimOwner)"), "the fog rule is the module's own, on the recorded visibility");
		}

		[Test]
		public void S3b_ScoutNotesTheN2DropAndDefersTheCheckAcrossARegionRecut()
		{
			var scout = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/ScoutBotModule.cs");
			Assert.That(scout, Does.Contain("if (DangerFeedParity.Verify && e.Attacker.Disposed)\n\t\t\t\tn2Noted = true;"),
				"N2: the feed drops a disposed attacker (AttackerAlive), so the legacy mark for one is the expected difference");
			var check = Between(scout, "void CheckMarksParity()", "static string MarksDigest(");
			Assert.That(check, Does.Contain("expectedN2++;"), "N2 is counted, never a mismatch");
			Assert.That(check, Does.Contain("regions.Generation != lastRegionsGeneration"), "F2: the check defers while the region index space has moved");
			Assert.That(check, Does.Contain("deferredChecks++;"), "F2 is counted, never a mismatch");
		}

		[Test]
		public void S3d_CombatAnalysisDrainsAtBotTickAndBeforeEveryWeightOrNemesisRead()
		{
			var src = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/CombatAnalysisBotModule.cs");
			Assert.That(Count(src, "DrainDangerFeed();"), Is.EqualTo(8), "BotTick, GetThreatWeight, HasActiveThreat, GetHighestThreatRole, GetNemesis, GetNemesisScore, RegisterAllyAttack, and RecordDealt (its DEV verify drain only)");
			var botTick = Between(src, "void IBotTick.BotTick(IBot bot)", "if (--decayTicks > 0)");
			Assert.That(botTick.IndexOf("DrainDangerFeed();", StringComparison.Ordinal), Is.LessThan(botTick.IndexOf("IsTraitDisabled", StringComparison.Ordinal)),
				"the drain precedes the gate and the decay");
			var respond = Between(src, "void IBotRespondToAttack.RespondToAttack(", "if (IsTraitDisabled)");
			Assert.That(respond, Does.Contain("if (DangerFeedArmed && !DangerFeedParity.Verify)\n\t\t\t\treturn;"));
		}

		[Test]
		public void S3d_CombatAnalysisAppliesOwnVictimsAtTheEventTickWithTheSameThrottles()
		{
			var src = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/CombatAnalysisBotModule.cs");
			var drain = Between(src, "void DrainDangerFeed()", "// DEV parity and the drop check");
			Assert.That(drain, Does.Contain("if (ev.VictimOwner == self && !IsTraitDisabled)"), "K2: one owner filter");
			var apply = Between(src, "void ApplyAttack(BotDangerEvent ev, bool shadow)","void IBotRespondToAttack.RespondToAttack(");
			Assert.That(apply, Does.Not.Contain("world.WorldTick"), "K3: each hit at its own tick");
			Assert.That(apply, Does.Contain("if (ev.Tick >= throttleTick)"));
			Assert.That(apply, Does.Contain("ev.Tick < nextTick"));
			Assert.That(apply, Does.Contain("if (ev.Damage < Info.MinDamageThreshold)"), "the damage threshold of the old path");
		}

		[Test]
		public void S3d_TheInfoClassifierReadsTheSameTargetTypesAndTheSwitchIsOffInCode()
		{
			var src = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/CombatAnalysisBotModule.cs");
			var classify = Between(src, "string ClassifyAttackerInfo(ActorInfo info)", "void IBotTick.BotTick(IBot bot)");
			Assert.That(classify, Does.Contain("info.TraitInfos<ITargetableInfo>()"));
			Assert.That(classify, Does.Contain("targetable.GetTargetTypes()"));
			Assert.That(src, Does.Contain("public readonly bool DangerFeedCombat = false;"));
			Assert.That(src, Does.Contain("ReportThreatTransition(role, before, self.Info, e.Attacker.Info, isSubstance);"), "the old path logs the same names");
		}
	}
}
