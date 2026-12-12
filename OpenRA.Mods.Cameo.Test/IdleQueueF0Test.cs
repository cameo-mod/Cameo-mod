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
using System.Text;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// IDLE-QUEUE F0-reduced (IDLE_QUEUE_01_DESIGN_01 section F0 + DESIGN_02, Orchestrator ruling 12-12): a DEV measurement only. (i) the pick's no-candidate reason
	// split, (ii) the unit_queue_busy row (no cash split), (iii) the factory queues in the match-log idle gauge and the mcv_paygo row. Pure checks plus source pins.
	[TestFixture]
	public sealed class IdleQueueF0Test
	{
		const string F0File = "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.IdleQueueF0.cs";
		const string LogFile = "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.DecisionLog.cs";
		const string UbFile = "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs";
		const string PaygoFile = "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.NwPaygo.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string testPath = "") =>
			Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testPath), ".."));

		static IEnumerable<int> Yield(int n)
		{
			for (var i = 0; i < n; i++)
				yield return i;
		}

		// The text a release build compiles: every `#if CAMEO_DEV_LOGGING` block (up to its #else or #endif, nested #if counted) removed.
		static string ReleaseText(string source)
		{
			var kept = new StringBuilder();
			var inBlock = false;
			var depth = 0;
			foreach (var line in source.Split('\n'))
			{
				var s = line.Trim();
				if (!inBlock)
				{
					if (s.StartsWith("#if CAMEO_DEV_LOGGING", StringComparison.Ordinal))
					{
						inBlock = true;
						depth = 0;
					}
					else
						kept.Append(line).Append('\n');

					continue;
				}

				if (s.StartsWith("#if", StringComparison.Ordinal))
					depth++;
				else if (s.StartsWith("#endif", StringComparison.Ordinal) && depth-- == 0)
					inBlock = false;
				else if (s.StartsWith("#else", StringComparison.Ordinal) && depth == 0)
					inBlock = false;
			}

			return kept.ToString();
		}

		// ---- (i) the reason split ----

		[Test]
		public void TheNoCandidateReasonSplitsIntoTheFiveRuledReasons()
		{
			// the cash filter emptied the pool: none_affordable wins over everything else
			Assert.That(IdleQueueF0CA.NoCandidateReason(true, 0, 0, 0), Is.EqualTo("none_affordable"));
			Assert.That(IdleQueueF0CA.NoCandidateReason(true, 3, 5, 5), Is.EqualTo("none_affordable"));

			// a candidate of this fill was refused before the pool ran dry
			Assert.That(IdleQueueF0CA.NoCandidateReason(false, 1, 0, 0), Is.EqualTo("all_refused"));
			Assert.That(IdleQueueF0CA.NoCandidateReason(false, 2, 4, 4), Is.EqualTo("all_refused"));

			// nothing offered: no listed type buildable, every exclusion the item-aware cap, or other rules
			Assert.That(IdleQueueF0CA.NoCandidateReason(false, 0, 0, 0), Is.EqualTo("pool_empty:none_listed_buildable"));
			Assert.That(IdleQueueF0CA.NoCandidateReason(false, 0, 3, 3), Is.EqualTo("pool_empty:cappedout"));
			Assert.That(IdleQueueF0CA.NoCandidateReason(false, 0, 3, 2), Is.EqualTo("pool_empty:all_excluded"));
			Assert.That(IdleQueueF0CA.NoCandidateReason(false, 0, 1, 0), Is.EqualTo("pool_empty:all_excluded"));
		}

		[Test]
		public void TheReasonConstantsAreTheRuledNames()
		{
			Assert.That(IdleQueueF0CA.NoneAffordable, Is.EqualTo("none_affordable"));
			Assert.That(IdleQueueF0CA.AllRefused, Is.EqualTo("all_refused"));
			Assert.That(IdleQueueF0CA.PoolEmptyAllExcluded, Is.EqualTo("pool_empty:all_excluded"));
			Assert.That(IdleQueueF0CA.PoolEmptyNoneListedBuildable, Is.EqualTo("pool_empty:none_listed_buildable"));
			Assert.That(IdleQueueF0CA.PoolEmptyCappedOut, Is.EqualTo("pool_empty:cappedout"));

			// the cap suffix matches what the roll writes for a capped type ("name:" + ShouldBuildReject's "cappedout")
			Assert.That(IdleQueueF0CA.CappedOutSuffix, Is.EqualTo(":cappedout"));
			Assert.That(Source(UbFile), Does.Contain("return \"cappedout\";"));
			Assert.That(Source(UbFile), Does.Contain("void RollExclude(string name, string reason) => rollExcluded.Add(name + \":\" + reason);"));
		}

		[Test]
		public void TheSplitReplacesNoCandidateOnlyInADevBuildWithTheLogOn()
		{
			var log = Source(LogFile);
			Assert.That(log, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t// IDLE-QUEUE F0 (DEV only)"));
			Assert.That(log, Does.Contain("NotePick(queue, DecisionLogOn ? F0NoCandidateReason(refused) : \"no_candidate\", null, 0, refused, false);"));
			Assert.That(log, Does.Contain("#else\n\t\t\tNotePick(queue, \"no_candidate\", null, 0, refused, false);\n#endif\n\t\t\tPickTraceNone(queue, refused, held, batch);"),
				"a release build writes the one old reason");

			var release = ReleaseText(log);
			Assert.That(release, Does.Not.Contain("F0NoCandidateReason"));
			Assert.That(release, Does.Contain("NotePick(queue, \"no_candidate\", null, 0, refused, false);"));

			var f0 = Source(F0File);
			Assert.That(f0, Does.Contain("return IdleQueueF0CA.NoCandidateReason(rollNoneAffordable, refused, excluded, capped);"));
			Assert.That(f0, Does.Contain("NotePick(queue, IdleQueueF0CA.PoolEmptyCappedOut, null, 0, 0, false);"), "the whole-queue cap skip names its reason too");
			Assert.That(Source(UbFile), Does.Contain("F0CappedPick(queue); // IDLE-QUEUE F0"));
		}

		// ---- (ii) the busy row ----

		[Test]
		public void TheBusyClassificationIsBusyEmptyBuildableOrEmptyNothingBuildable()
		{
			Assert.That(IdleQueueF0CA.Classify(true, true), Is.EqualTo(IdleQueueF0CA.QueueState.Busy));
			Assert.That(IdleQueueF0CA.Classify(true, false), Is.EqualTo(IdleQueueF0CA.QueueState.Busy), "an item in the queue is busy whatever the buildable list says");
			Assert.That(IdleQueueF0CA.Classify(false, true), Is.EqualTo(IdleQueueF0CA.QueueState.EmptyBuildable));
			Assert.That(IdleQueueF0CA.Classify(false, false), Is.EqualTo(IdleQueueF0CA.QueueState.EmptyNothingBuildable));
		}

		[Test]
		public void HasAnyAnswersForCollectionsAndSequences()
		{
			Assert.That(IdleQueueF0CA.HasAny<int>(null), Is.False);
			Assert.That(IdleQueueF0CA.HasAny(new List<int>()), Is.False);
			Assert.That(IdleQueueF0CA.HasAny(new List<int> { 1 }), Is.True);
			Assert.That(IdleQueueF0CA.HasAny(Array.Empty<string>()), Is.False);
			Assert.That(IdleQueueF0CA.HasAny(Yield(0)), Is.False);
			Assert.That(IdleQueueF0CA.HasAny(Yield(3)), Is.True);
		}

		[Test]
		public void TheBusyRowCarriesTheRuledFieldsAndNoCashSplit()
		{
			var f0 = Source(F0File);
			Assert.That(IdleQueueF0CA.BusyRowKind, Is.EqualTo("unit_queue_busy"));
			Assert.That(f0, Does.Contain("BotDecisionLine.Begin(IdleQueueF0CA.BusyRowKind, tick, ModuleId)"));
			foreach (var field in new[] { "\"seat\"", "\"queue\"", "\"factory_id\"", "\"type\"", "\"ticks_empty_buildable\"", "\"ticks_empty_nothing_buildable\"",
				"\"ticks_busy\"", "\"window\"", "\"gate\"" })
				Assert.That(f0, Does.Contain(field), field);

			// USER 12-12: no saving and no reserves, so the old cash split is dropped
			Assert.That(f0, Does.Not.Contain("ticks_empty_with_cash"));
			Assert.That(f0, Does.Not.Contain("ticks_empty_no_cash"));

			// gate = the last non-queued pick reason of the window, else "none"
			Assert.That(IdleQueueF0CA.NoGate, Is.EqualTo("none"));
			Assert.That(f0, Does.Contain(".Str(\"gate\", t.Gate ?? IdleQueueF0CA.NoGate)"));
			Assert.That(f0, Does.Contain("if (queue == null || reason == \"queued\")\n\t\t\t\treturn;"));
			Assert.That(Source(LogFile), Does.Contain("\t\t\t\treason += why;\n\n\t\t\tF0NoteGate(queue, reason);"), "the gate is noted with the joined reason, after the log check");
		}

		[Test]
		public void TheBusySampleReadsTheSharedQueueArrayAndAsksBuildableOnlyOfAnEmptyQueue()
		{
			var f0 = Source(F0File);
			var start = f0.IndexOf("void F0SampleQueues(bool force)", StringComparison.Ordinal);
			var body = f0.Substring(start, f0.IndexOf("void F0NoteGate(", start, StringComparison.Ordinal) - start);
			Assert.That(body, Does.Contain("foreach (var pair in AIUtils.SharedQueues(world))"), "no new world scan");
			Assert.That(body, Does.Contain("IdleQueueF0CA.Classify(hasItem, !hasItem && IdleQueueF0CA.HasAny(queue.BuildableItems()))"));
			foreach (var banned in new[] { "ActorsWithTrait", "ActorsHavingTrait", ".Any(", ".Where(", ".Select(", ".ToList(", ".ToArray(", "QueueOrder", "Next(" })
				Assert.That(body, Does.Not.Contain(banned), banned);

			Assert.That(Source(UbFile), Does.Contain("\t\t\t\tfirstTick = false;\n\t\t\t}\n\n\t\t\t// IDLE-QUEUE F0 (DEV only, [Conditional])"), "every visit samples, a held one too");
			Assert.That(Source(UbFile), Does.Contain("\t\t\tF0SampleQueues(false);\n"));
			Assert.That(Source(LogFile), Does.Contain("\t\t\tF0DescribeState(sink, tick);\n\t\t}"), "the rows are written at the state dump");
		}

		// ---- (iii) the match-log gauge and the mcv_paygo row ----

		[Test]
		public void TheMatchLogIdleGaugeCountsFactoryQueues()
		{
			var writer = File.ReadAllText(Path.Combine(RepoRoot(), "OpenRA.Mods.Cameo.Dev", "AiMatchLogWriterDev.cs")).Replace("\r\n", "\n");
			var start = writer.IndexOf("static int IdleQueues(OpenRA.Player player)", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			var body = writer.Substring(start, writer.IndexOf("return idle;", start, StringComparison.Ordinal) - start);
			Assert.That(body, Does.Contain("foreach (var pair in OpenRA.Mods.CA.AIUtils.SharedQueues(player.World))"), "player-level and building-level queues");
			Assert.That(body, Does.Contain("pair.Actor.Owner == player && q.Enabled && !q.AllQueued().Any() && q.BuildableItems().Any()"));
			Assert.That(body, Does.Not.Contain("player.PlayerActor.TraitsImplementing<ProductionQueue>()"), "no longer the player-level queues only");
		}

		[Test]
		public void TheMcvPaygoRowHasStartAndFinishPerFactoryQueue()
		{
			var f0 = Source(F0File);
			Assert.That(IdleQueueF0CA.McvRowKind, Is.EqualTo("mcv_paygo"));
			Assert.That(f0, Does.Contain("BotDecisionLine.Begin(IdleQueueF0CA.McvRowKind, tick, ModuleId)"));
			foreach (var field in new[] { "\"queue\"", "\"factory_id\"", "\"unit\"", "\"start\"", "\"finish\"" })
				Assert.That(f0, Does.Contain(field), field);

			// the three MCV start paths each note a start; the completion closes it; the stamp writers are unchanged (McvPaygo01Test counts them)
			var ub = Source(UbFile);
			Assert.That(ub, Does.Contain("F0McvStarted(best, bestItem.Name);"), "the no-yard rebuild");
			Assert.That(ub, Does.Contain("F0McvStarted(queue, name);"), "BuildUnit's external request");
			Assert.That(Source(PaygoFile), Does.Contain("PaygoNoteStart(best);\n\t\t\tF0McvStarted(best, intent.Name);"), "the paygo request step");
			Assert.That(ub, Does.Contain("F0McvBuilt(a);"), "the completion (DEV ActorAdded hook)");
			Assert.That(f0, Does.Contain("if (!DecisionLogOn || queue == null || !F0IsMcv(unit))"), "any other unit is ignored");
			Assert.That(f0, Does.Contain("sink.Commit(F0McvLine(tick, open.Queue, open.Unit, open.Start, -1));"), "a start whose MCV never appeared ends with finish -1");

			// the shared MCV manager cache is not written by the measurement
			Assert.That(f0, Does.Not.Contain("mcvManager ??="));
			Assert.That(f0, Does.Not.Contain("mcvManager ="));
		}

		// ---- DEV only ----

		[Test]
		public void EveryNewFieldAndBodySitsInsideTheDevLoggingBlocks()
		{
			var f0 = Source(F0File);
			Assert.That(f0, Does.Contain("{\n#if CAMEO_DEV_LOGGING\n\t\t// The bot visits closer than this"), "the fields and helpers open with the DEV block");

			// every hook is [Conditional] and its body is one DEV block
			foreach (var hook in new[] { "void F0SampleQueues(bool force)", "void F0NoteGate(ProductionQueue queue, string reason)", "void F0CappedPick(ProductionQueue queue)",
				"void F0McvStarted(ProductionQueue queue, string unit)", "void F0McvBuilt(Actor a)", "void F0DescribeState(IBotDecisionSink sink, int tick)" })
			{
				Assert.That(f0, Does.Contain("[Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\t" + hook + "\n\t\t{\n#if CAMEO_DEV_LOGGING\n"), hook);
			}

			// what a release build compiles of the file: the empty hooks only
			var release = ReleaseText(f0);
			foreach (var devOnly in new[] { "f0Tallies", "f0McvStarts", "Commit(", "SharedQueues", "NotePick(", "F0NoCandidateReason", "F0IsMcv", "BuildableItems", "AllQueued" })
				Assert.That(release, Does.Not.Contain(devOnly), devOnly);

			// the hooks in the shared files are [Conditional] calls (dropped with their arguments in a release build) or inside a DEV block
			Assert.That(ReleaseText(Source(LogFile)), Does.Not.Contain("F0NoCandidateReason"));
		}

		[Test]
		public void TheNewDevBlocksCallNothingThatOrdersClaimsOrDraws()
		{
			Assert.That(DevBlockScan.ForbiddenCalls(Source(F0File)), Is.Empty);
			Assert.That(DevBlockScan.ForbiddenCalls(Source(LogFile)), Is.Empty);
			Assert.That(DevBlockScan.ForbiddenCalls(Source(PaygoFile)), Is.Empty);

			var f0 = Source(F0File);
			foreach (var banned in new[] { "QueueOrder", "BotRng", "Next(", ".Off(", "StartProduction" })
				Assert.That(f0, Does.Not.Contain(banned), banned);
		}
	}
}
