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
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ENG-FOG-COMPETENCE-01 D0a: the per-game capture counters. The ledger is pure and measurement-only; the source pins keep every
	// hook inside the DEV guard and keep the ledger free of randomness, world references and clocks.
	[TestFixture]
	public class EngineerCaptureLedgerTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Engineer() => Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");

		[Test]
		public void RefusalsAreCountedPerReasonAndPerCaller()
		{
			var l = new EngineerCaptureLedger();
			l.Refuse(EngRefusal.RouteOverrun, EngineerCaptureLedger.CallerIndex("gate"));
			l.Refuse(EngRefusal.RouteOverrun, EngineerCaptureLedger.CallerIndex("rank"));
			l.Refuse(EngRefusal.RouteOverrun, EngineerCaptureLedger.CallerIndex("rank"));
			l.Refuse(EngRefusal.CallCap, EngineerCaptureLedger.CallerIndex("recheck"));
			Assert.That(l.Refusals(EngRefusal.RouteOverrun), Is.EqualTo(3));
			Assert.That(l.Refusals(EngRefusal.RouteOverrun, 0), Is.EqualTo(1));
			Assert.That(l.Refusals(EngRefusal.RouteOverrun, 1), Is.EqualTo(2));
			Assert.That(l.Refusals(EngRefusal.CallCap), Is.EqualTo(1));
			Assert.That(l.Refusals(EngRefusal.CallCap, 2), Is.EqualTo(1));
			Assert.That(l.Refusals(EngRefusal.Exposed), Is.EqualTo(0));
		}

		[Test]
		public void AnUnknownCallerCountsAsOther()
		{
			Assert.That(EngineerCaptureLedger.CallerIndex("gate"), Is.EqualTo(0));
			Assert.That(EngineerCaptureLedger.CallerIndex("rank"), Is.EqualTo(1));
			Assert.That(EngineerCaptureLedger.CallerIndex("recheck"), Is.EqualTo(2));
			Assert.That(EngineerCaptureLedger.CallerIndex(""), Is.EqualTo(3));
			Assert.That(EngineerCaptureLedger.CallerIndex("anything"), Is.EqualTo(3));

			var l = new EngineerCaptureLedger();
			l.Refuse(EngRefusal.NoPath, 99);
			l.Refuse(EngRefusal.NoPath, -1);
			Assert.That(l.Refusals(EngRefusal.NoPath, 3), Is.EqualTo(2));
		}

		[TestCase(-5, 0)]
		[TestCase(0, 0)]
		[TestCase(1, 1)]
		[TestCase(499, 1)]
		[TestCase(500, 2)]
		[TestCase(999, 2)]
		[TestCase(1000, 3)]
		[TestCase(1999, 3)]
		[TestCase(2000, 4)]
		[TestCase(3999, 4)]
		[TestCase(4000, 5)]
		[TestCase(100000, 5)]
		public void ValueBucketsAreReportGroupings(int value, int bucket)
		{
			Assert.That(EngineerCaptureLedger.ValueBucket(value), Is.EqualTo(bucket));
		}

		[Test]
		public void TheHalfIsTheNearerStartAndATieIsOwn()
		{
			Assert.That(EngineerCaptureLedger.HalfOf(100, 200), Is.EqualTo(EngHalf.Own));
			Assert.That(EngineerCaptureLedger.HalfOf(200, 200), Is.EqualTo(EngHalf.Own));
			Assert.That(EngineerCaptureLedger.HalfOf(201, 200), Is.EqualTo(EngHalf.Enemy));
			Assert.That(EngineerCaptureLedger.HalfOf(5, long.MaxValue), Is.EqualTo(EngHalf.Own), "no enemy start: own");
		}

		[Test]
		public void AttemptsAndSuccessesAreCountedPerClassAndAFailureIsNotASuccess()
		{
			var l = new EngineerCaptureLedger();
			l.Attempt(10, 3000, EngKind.Yard, EngHalf.Enemy, true);
			l.Attempt(20, 3000, EngKind.Yard, EngHalf.Enemy, true);
			l.Attempt(30, 300, EngKind.Tech, EngHalf.Own, false);
			l.Result(100, 3000, EngKind.Yard, EngHalf.Enemy, true, true);
			l.Result(110, 3000, EngKind.Yard, EngHalf.Enemy, true, false);
			Assert.That(l.TotalAttempts(), Is.EqualTo(3));
			Assert.That(l.TotalSuccesses(), Is.EqualTo(1));
			Assert.That(l.Attempts(4, EngKind.Yard, EngHalf.Enemy, true), Is.EqualTo(2));
			Assert.That(l.Successes(4, EngKind.Yard, EngHalf.Enemy, true), Is.EqualTo(1));
			Assert.That(l.Attempts(1, EngKind.Tech, EngHalf.Own, false), Is.EqualTo(1));
			Assert.That(l.Successes(1, EngKind.Tech, EngHalf.Own, false), Is.EqualTo(0));
			Assert.That(l.FirstAttemptTick, Is.EqualTo(10));
		}

		[Test]
		public void TheFirstEnemyBaseCaptureNeedsAnEnemyOwnedYardOrProductionSuccess()
		{
			var l = new EngineerCaptureLedger();
			l.Result(10, 3000, EngKind.Yard, EngHalf.Enemy, false, true);
			l.Result(20, 3000, EngKind.Refinery, EngHalf.Enemy, true, true);
			l.Result(30, 3000, EngKind.Yard, EngHalf.Enemy, true, false);
			Assert.That(l.FirstEnemyBaseCaptureTick, Is.EqualTo(-1), "neutral yard, enemy refinery and a failed attempt do not count");

			l.Result(40, 1500, EngKind.Production, EngHalf.Own, true, true);
			l.Result(50, 3000, EngKind.Yard, EngHalf.Enemy, true, true);
			Assert.That(l.FirstEnemyBaseCaptureTick, Is.EqualTo(40), "the first one stays");
		}

		[Test]
		public void TheFirstTechCaptureNeedsATechSiteSuccess()
		{
			var l = new EngineerCaptureLedger();
			l.Result(10, 300, EngKind.Other, EngHalf.Own, false, true);
			l.Result(20, 300, EngKind.Tech, EngHalf.Own, false, false);
			Assert.That(l.FirstTechCaptureTick, Is.EqualTo(-1));
			l.Result(30, 300, EngKind.Tech, EngHalf.Own, false, true);
			l.Result(40, 300, EngKind.Tech, EngHalf.Enemy, false, true);
			Assert.That(l.FirstTechCaptureTick, Is.EqualTo(30));
		}

		[Test]
		public void TheEnemyHalfEnemyOwnedCountsSeparateAttemptsAndSuccesses()
		{
			var l = new EngineerCaptureLedger();
			l.Attempt(1, 3000, EngKind.Yard, EngHalf.Enemy, true);
			l.Attempt(2, 800, EngKind.Production, EngHalf.Enemy, true);
			l.Attempt(3, 800, EngKind.Production, EngHalf.Enemy, false);
			l.Attempt(4, 300, EngKind.Tech, EngHalf.Own, true);
			l.Result(9, 3000, EngKind.Yard, EngHalf.Enemy, true, true);
			Assert.That(l.EnemyHalfEnemyOwned(false), Is.EqualTo(2));
			Assert.That(l.EnemyHalfEnemyOwned(true), Is.EqualTo(1));
		}

		[Test]
		public void EngineerTicksAreTheStepFunctionOfTheLiveCount()
		{
			var l = new EngineerCaptureLedger();
			l.SampleEngineers(0, 2);
			Assert.That(l.EngineerTicks, Is.EqualTo(0), "the first sample only sets the level");
			l.SampleEngineers(10, 3);
			Assert.That(l.EngineerTicks, Is.EqualTo(20));
			l.SampleEngineers(15, 1);
			Assert.That(l.EngineerTicks, Is.EqualTo(35));
			l.SampleEngineers(15, 4);
			Assert.That(l.EngineerTicks, Is.EqualTo(35), "a tick that does not advance adds nothing");
			l.SampleEngineers(12, 9);
			Assert.That(l.EngineerTicks, Is.EqualTo(35), "an older tick is ignored");
			l.SampleEngineers(20, 0);
			Assert.That(l.EngineerTicks, Is.EqualTo(35 + 4 * 5), "the level of the last accepted sample holds");
		}

		[Test]
		public void TheSummaryNamesEveryCounterAndTheClassRowsListOnlyUsedClasses()
		{
			var l = new EngineerCaptureLedger();
			l.Refuse(EngRefusal.RouteOverrun, 0);
			l.Attempt(5, 3000, EngKind.Yard, EngHalf.Enemy, true);
			l.Result(9, 3000, EngKind.Yard, EngHalf.Enemy, true, true);
			l.SampleEngineers(0, 1);
			l.SampleEngineers(100, 1);
			var summary = l.Summary(100);
			foreach (var key in new[] { "attempts=1", "successes=1", "enemy_half_enemy_attempts=1", "enemy_half_enemy_successes=1", "first_attempt=5",
				"first_enemy_base_capture=9", "first_tech_capture=-1", "engineer_ticks=100", "game_tick=100", "RouteOverrun=1[1,0,0,0]", "CallCap=0[0,0,0,0]" })
				Assert.That(summary, Does.Contain(key), key);

			var rows = l.ClassRows();
			Assert.That(rows.Count, Is.EqualTo(1));
			Assert.That(rows[0], Is.EqualTo("bucket=4 kind=Yard half=Enemy enemy_owned=1 attempts=1 successes=1"));
		}

		[Test]
		public void TheSummaryIsStableForTheSameCounters()
		{
			var a = new EngineerCaptureLedger();
			var b = new EngineerCaptureLedger();
			foreach (var l in new[] { a, b })
			{
				l.Refuse(EngRefusal.Guarded, 3);
				l.Attempt(7, 100, EngKind.Other, EngHalf.Own, false);
			}

			Assert.That(a.Summary(50), Is.EqualTo(b.Summary(50)));
		}

		// ---- source pins ----

		static bool InsideDevGuard(string text, int index)
		{
			// Walks the preprocessor lines before the index: each #if pushes its text, #else flips the top, #endif pops.
			var stack = new Stack<bool>();
			var upTo = text.Substring(0, index).Split('\n');
			foreach (var raw in upTo)
			{
				var line = raw.TrimStart();
				if (line.StartsWith("#if ", StringComparison.Ordinal))
					stack.Push(line.Contains("CAMEO_DEV_LOGGING") && !line.Contains("!CAMEO_DEV_LOGGING"));
				else if (line.StartsWith("#else", StringComparison.Ordinal) && stack.Count > 0)
					stack.Push(!stack.Pop());
				else if (line.StartsWith("#endif", StringComparison.Ordinal) && stack.Count > 0)
					stack.Pop();
			}

			foreach (var dev in stack)
				if (dev)
					return true;

			return false;
		}

		[Test]
		public void EveryLedgerUseInTheEngineerIsInsideTheDevGuard()
		{
			var e = Engineer();
			var from = 0;
			var uses = 0;
			while ((from = e.IndexOf("captureLedger.", from, StringComparison.Ordinal)) >= 0)
			{
				uses++;
				Assert.That(InsideDevGuard(e, from), Is.True, "captureLedger use at offset " + from + " is outside #if CAMEO_DEV_LOGGING");
				from += 10;
			}

			Assert.That(uses, Is.GreaterThanOrEqualTo(12), "the hooks exist");
			foreach (var member in new[] { "ClassifyCaptureAttempt(job, target);", "RecordCaptureResult(job, state == BotMissionAttemptState.Success);", "LogCaptureLedger(false);" })
			{
				var at = e.IndexOf(member, StringComparison.Ordinal);
				Assert.That(at, Is.GreaterThan(0), member);
				Assert.That(InsideDevGuard(e, at), Is.True, member + " is outside the DEV guard");
			}
		}

		[Test]
		public void TheLedgerSourceIsGuardedOutOfTheReleaseAssembly()
		{
			var text = Source("mods/Cameo/Traits/BotModules/EngineerCaptureLedger.cs");
			var open = text.IndexOf("#if CAMEO_DEV_LOGGING || CAMEO_DEV_TEST_COMPILE", StringComparison.Ordinal);
			var firstType = text.IndexOf("public enum EngRefusal", StringComparison.Ordinal);
			Assert.That(open, Is.GreaterThanOrEqualTo(0));
			Assert.That(open, Is.LessThan(firstType), "the guard opens before the first type");
			Assert.That(text.TrimEnd().EndsWith("#endif", StringComparison.Ordinal), "the guard closes after the last type");
		}

		[Test]
		public void ClassificationHappensOnceInStartMissionForBothAssignmentPaths()
		{
			var e = Engineer();
			Assert.That(Count(e, "ClassifyCaptureAttempt(job, target);"), Is.EqualTo(1));
			var start = e.IndexOf("void StartMission(Assignment job", StringComparison.Ordinal);
			Assert.That(e.IndexOf("ClassifyCaptureAttempt(job, target);", StringComparison.Ordinal), Is.GreaterThan(start));
			Assert.That(Count(e, "ClassifyCaptureAttempt(assignment, target)"), Is.EqualTo(0), "the walking-path hook is gone");
			Assert.That(Count(e, "StartMission(job, passengers[k], \"Transport\");"), Is.EqualTo(1), "the transport path goes through StartMission");
		}

		[Test]
		public void TheGameEndFlushesAFinalSummaryAfterTheLastOutcome()
		{
			var e = Engineer();
			Assert.That(e, Does.Contain("captureLedgerFinal = true;"));
			Assert.That(e, Does.Contain("LogCaptureLedger(true);"));
			Assert.That(e, Does.Contain("IBotGameOverFlush.FlushGameOver()"), "the module has a terminal callback of its own");
			Assert.That(e, Does.Contain("if (captureLedgerFinal)\n				return;"), "idempotent: a second notification writes nothing");
			var flush = e.IndexOf("void IBotGameOverFlush.FlushGameOver()", StringComparison.Ordinal);
			var flushEnd = e.IndexOf("void LogCaptureLedger(bool force)", flush, StringComparison.Ordinal);
			Assert.That(e.Substring(flush, flushEnd - flush), Does.Not.Contain("SampleEngineers"), "no dead time is added at the end");
			var scheduler = Source("mods/Cameo/Traits/World/BotRoundRobinScheduler.cs");
			Assert.That(scheduler, Does.Contain("Bot.FlushGameOverModules();"), "the scheduler's game-over reaches every registered seat");
			Assert.That(Source("mods/Cameo/Traits/ModularBot.cs"), Does.Contain("TraitsImplementing<BotModules.IBotGameOverFlush>()"));
			Assert.That(e, Does.Contain("final={(captureLedgerFinal ? 1 : 0)}"));
		}

		[Test]
		public void RefusalsKeepCallCountsAndDistinctTargetsApart()
		{
			var l = new EngineerCaptureLedger();
			l.Refuse(EngRefusal.EscortBlocked, 3, 7);
			l.Refuse(EngRefusal.EscortBlocked, 3, 7);
			l.Refuse(EngRefusal.EscortBlocked, 3, 8);
			l.Refuse(EngRefusal.NoRecord, 3);
			Assert.That(l.Refusals(EngRefusal.EscortBlocked), Is.EqualTo(3));
			Assert.That(l.RefusedTargets(EngRefusal.EscortBlocked), Is.EqualTo(2));
			Assert.That(l.RefusedTargets(EngRefusal.NoRecord), Is.EqualTo(0), "a call without a target adds no target");
			Assert.That(l.Summary(0), Does.Contain("EscortBlocked=3[0,0,0,3]t2"));
		}

		[Test]
		public void APriorityListedNonYardCountsAsTheFirstEnemyBaseCapture()
		{
			var l = new EngineerCaptureLedger();
			l.Result(40, 1500, EngKind.Other, EngHalf.Enemy, true, true);
			Assert.That(l.FirstEnemyBaseCaptureTick, Is.EqualTo(-1), "a plain other building does not");
			l.Result(50, 1500, EngKind.Other, EngHalf.Enemy, true, true, priority: true);
			Assert.That(l.FirstEnemyBaseCaptureTick, Is.EqualTo(50));
		}

		[Test]
		public void TheEscortBlockIsEvaluatedOnceAndCountedForEveryBlockedCase()
		{
			var e = Engineer();
			var at = e.IndexOf("bool BlockedByEscort(Actor target)", StringComparison.Ordinal);
			var end = e.IndexOf("void ConsiderEscort(", at, StringComparison.Ordinal);
			var body = e.Substring(at, end - at);
			Assert.That(Count(body, "EngRefusal.EscortBlocked"), Is.EqualTo(1), "one count site");
			Assert.That(body, Does.Contain("var blocked = escort == null || escort.Target != target;"), "absent plan and wrong target block");
			Assert.That(body, Does.Contain("blocked = !EscortReady("), "a matching but unready plan blocks");
			Assert.That(Count(body, "EscortReady("), Is.EqualTo(1), "readiness is evaluated once");
			Assert.That(body, Does.Contain("if (blocked)\n				captureLedger.Refuse"), "a ready plan is not counted");
			Assert.That(body.TrimEnd(), Does.Contain("return blocked;"));
		}

		[Test]
		public void TheRefusedTargetSetsArePreSized()
		{
			Assert.That(Source("mods/Cameo/Traits/BotModules/EngineerCaptureLedger.cs"), Does.Contain("new HashSet<uint>(TargetCap)"));
		}

		static int Count(string text, string needle)
		{
			var n = 0;
			for (var i = 0; (i = text.IndexOf(needle, i, StringComparison.Ordinal)) >= 0; i += needle.Length)
				n++;

			return n;
		}

		[Test]
		public void TheHooksSitAtTheRefusalAndAttemptSites()
		{
			var e = Engineer();
			foreach (var reason in new[] { "RouteOverrun", "OverrunMemo", "CallCap", "Exposed", "NoPath", "Guarded", "RetryHeld", "AssignFailed", "EscortBlocked", "NoRecord" })
				Assert.That(e, Does.Contain("captureLedger.Refuse(EngRefusal." + reason + ","), reason);

			Assert.That(e, Does.Contain("captureLedger.SampleEngineers(world.WorldTick, liveCapturers);"));
			Assert.That(e, Does.Contain("eng_capture_result target="), "real capture outcomes are their own rows");
			Assert.That(e, Does.Contain("eng_capture_summary"));
		}

		[Test]
		public void TheLedgerAndItsDevHelpersDrawNoRandomNumberAndReadNoClock()
		{
			var ledger = Source("mods/Cameo/Traits/BotModules/EngineerCaptureLedger.cs");
			foreach (var forbidden in new[] { "BotRng", "Random", "Stopwatch", "DateTime", "Environment.TickCount", "World", "Actor " })
				Assert.That(ledger, Does.Not.Contain(forbidden), forbidden);

			var e = Engineer();
			var start = e.IndexOf("readonly EngineerCaptureLedger captureLedger = new();", StringComparison.Ordinal);
			var end = e.IndexOf("DropScheduler DropTiers", start, StringComparison.Ordinal);
			var helpers = e.Substring(start, end - start);
			foreach (var forbidden in new[] { "BotRng", ".Random(", "QueueOrder", "QueueActivity", "Stopwatch" })
				Assert.That(helpers, Does.Not.Contain(forbidden), "the DEV helpers are observers: " + forbidden);
		}

		[Test]
		public void TheRetryHeldWrapperKeepsTheEngineCall()
		{
			var e = Engineer();
			Assert.That(e, Does.Contain("var held = RouteRetryRules.Held(routeRetry, target.ActorID, RouteRetryOn, world.WorldTick, ref retriesThisPass);"));
			Assert.That(e, Does.Contain("return held;"));
		}
	}
}
