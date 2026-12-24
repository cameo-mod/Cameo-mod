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
			Assert.That(Source(UbFile), Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid RollExclude(string name, string reason)" +
				"\n\t\t{\n#if CAMEO_DEV_LOGGING\n\t\t\tif (!InfantryRejectLogOn)\n\t\t\t\treturn;\n#endif\n\n\t\t\t" +
				"rollExcluded.Add(name + \":\" + reason);"), "the DEV preference must be checked before formatting");
		}

		[Test]
		public void TheSplitReplacesNoCandidateOnlyInADevBuildWithTheLogOn()
		{
			var log = Source(LogFile);
			Assert.That(log, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t// IDLE-QUEUE F0 (DEV only)"));
			Assert.That(log, Does.Contain("NotePick(queue, DecisionLogOn ? IdleQueueF0CA.UnderNoneAffordable(F0NoCandidateReason(refused)) : \"none_affordable\", null, 0, refused, false);"));
			Assert.That(log, Does.Contain("#else\n\t\t\tNotePick(queue, \"none_affordable\", null, 0, refused, false);\n#endif\n\t\t\tNoteTerminal(UnitPickTerminal.NoneAffordable);\n\t\t\tPickTraceNone(queue, refused, held, batch);"),
				"a release build writes the one UNIT-PICK reason (gate 3 ruling)");

			var release = ReleaseText(log);
			Assert.That(release, Does.Not.Contain("F0NoCandidateReason"));
			Assert.That(release, Does.Contain("NotePick(queue, \"none_affordable\", null, 0, refused, false);"));
			Assert.That(log, Does.Not.Contain(": \"no_candidate\", null, 0, refused, false);"), "the old token is never written at this site");

			var f0 = Source(F0File);
			Assert.That(f0, Does.Contain("return IdleQueueF0CA.NoCandidateReason(rollNoneAffordable, refused, excluded, capped);"));
			Assert.That(f0, Does.Contain("NotePick(queue, IdleQueueF0CA.CapSkipReason(buildable, capped) ?? IdleQueueF0CA.PoolEmptyCappedOut, null, 0, 0, false);"),
				"the whole-queue cap skip names its reason too, told apart by the set it saw");
			Assert.That(Source(UbFile), Does.Contain("F0CappedPick(queue); // IDLE-QUEUE F0"));
		}

		// Sol F3: the release cap skip also fires on an EMPTY buildable list; the DEV reason says which set it saw.
		[Test]
		public void TheDevSplitIsWrittenUnderTheUnitPickName()
		{
			// gate 3 ruling: the DEV reason is none_affordable or none_affordable.<split>, never the old no_candidate token
			Assert.That(IdleQueueF0CA.UnderNoneAffordable(IdleQueueF0CA.NoneAffordable), Is.EqualTo("none_affordable"));
			Assert.That(IdleQueueF0CA.UnderNoneAffordable(IdleQueueF0CA.AllRefused), Is.EqualTo("none_affordable.all_refused"));
			Assert.That(IdleQueueF0CA.UnderNoneAffordable(IdleQueueF0CA.PoolEmptyAllExcluded), Is.EqualTo("none_affordable.pool_empty:all_excluded"));
			Assert.That(IdleQueueF0CA.UnderNoneAffordable(IdleQueueF0CA.PoolEmptyNoneListedBuildable), Is.EqualTo("none_affordable.pool_empty:none_listed_buildable"));
			Assert.That(IdleQueueF0CA.UnderNoneAffordable(IdleQueueF0CA.PoolEmptyCappedOut), Is.EqualTo("none_affordable.pool_empty:cappedout"));
		}

		[Test]
		public void TheCapSkipReasonTellsAnEmptySetFromAnAllCappedSetAndAMixedSetDoesNotSkip()
		{
			// empty: the release skip fires (no uncapped item exists), but no cap held anything
			Assert.That(IdleQueueF0CA.CapSkipFires(0, 0), Is.True);
			Assert.That(IdleQueueF0CA.CapSkipReason(0, 0), Is.EqualTo("pool_empty:no_buildable"));
			Assert.That(IdleQueueF0CA.PoolEmptyNoBuildable, Is.EqualTo("pool_empty:no_buildable"));

			// all capped: the skip fires and the cap is the reason
			Assert.That(IdleQueueF0CA.CapSkipFires(3, 3), Is.True);
			Assert.That(IdleQueueF0CA.CapSkipReason(3, 3), Is.EqualTo("pool_empty:cappedout"));
			Assert.That(IdleQueueF0CA.CapSkipFires(1, 1), Is.True);
			Assert.That(IdleQueueF0CA.CapSkipReason(1, 1), Is.EqualTo("pool_empty:cappedout"));

			// mixed: one uncapped item, so the skip does not fire and the roll names its own reason
			Assert.That(IdleQueueF0CA.CapSkipFires(3, 2), Is.False);
			Assert.That(IdleQueueF0CA.CapSkipReason(3, 2), Is.Null);
			Assert.That(IdleQueueF0CA.CapSkipFires(2, 0), Is.False);
			Assert.That(IdleQueueF0CA.CapSkipReason(2, 0), Is.Null);

			// the release skip itself is unchanged: same predicate, same continue
			Assert.That(Source(UbFile), Does.Contain("if (cappedOut.Length > 0 && !queue.BuildableItems().Any(a => !CappedOut(a)))\n\t\t\t\t{\n\t\t\t\t\tF0CappedPick(queue);"));

			// the DEV count reads the same per-item cap the skip reads
			var f0 = Source(F0File);
			var start = f0.IndexOf("void F0CappedPick(ProductionQueue queue)", StringComparison.Ordinal);
			var body = f0.Substring(start, f0.IndexOf("void F0McvStarted(", start, StringComparison.Ordinal) - start);
			Assert.That(body, Does.Contain("foreach (var a in queue.BuildableItems())"));
			Assert.That(body, Does.Contain("if (CappedOut(a))"));
		}

		// ---- (ii) the busy row ----

		[Test]
		public void TheBusyClassificationIsBusyEmptyBuildableOrEmptyNothingBuildable()
		{
			Assert.That(IdleQueueF0CA.Classify(true, true), Is.EqualTo(IdleQueueF0CA.QueueState.Busy));
			Assert.That(IdleQueueF0CA.Classify(true, false), Is.EqualTo(IdleQueueF0CA.QueueState.Busy), "an item in the queue is busy whatever the buildable list says");
			Assert.That(IdleQueueF0CA.Classify(false, true), Is.EqualTo(IdleQueueF0CA.QueueState.EmptyBuildable));
			Assert.That(IdleQueueF0CA.Classify(false, false), Is.EqualTo(IdleQueueF0CA.QueueState.EmptyNothingBuildable));

			// Sol F2: a disabled queue is Disabled whatever it holds or offers; an enabled one is classified as above
			Assert.That(IdleQueueF0CA.Classify(false, true, true), Is.EqualTo(IdleQueueF0CA.QueueState.Disabled));
			Assert.That(IdleQueueF0CA.Classify(false, false, false), Is.EqualTo(IdleQueueF0CA.QueueState.Disabled));
			Assert.That(IdleQueueF0CA.Classify(true, true, false), Is.EqualTo(IdleQueueF0CA.QueueState.Busy));
			Assert.That(IdleQueueF0CA.Classify(true, false, true), Is.EqualTo(IdleQueueF0CA.QueueState.EmptyBuildable));
			Assert.That(IdleQueueF0CA.Classify(true, false, false), Is.EqualTo(IdleQueueF0CA.QueueState.EmptyNothingBuildable), "enabled with no legal item is not disabled");
		}

		sealed class FakeQueue
		{
			public readonly string Type;

			public FakeQueue(string type)
			{
				Type = type;
			}
		}

		// Sol F2: same-actor same-type siblings get distinct keys from the actor's trait order.
		[Test]
		public void TheOccurrenceIsTheTraitOrderIndexAmongSameTypeSiblings()
		{
			var v0 = new FakeQueue("Vehicle");
			var inf = new FakeQueue("Infantry");
			var v1 = new FakeQueue("Vehicle");
			var traits = new[] { v0, inf, v1 };
			Assert.That(IdleQueueF0CA.Occurrence(traits, v0, q => q.Type), Is.EqualTo(0));
			Assert.That(IdleQueueF0CA.Occurrence(traits, inf, q => q.Type), Is.EqualTo(0), "another type does not count");
			Assert.That(IdleQueueF0CA.Occurrence(traits, v1, q => q.Type), Is.EqualTo(1));
			Assert.That(IdleQueueF0CA.Occurrence(traits, new FakeQueue("Vehicle"), q => q.Type), Is.EqualTo(-1), "a queue not on the actor");

			var f0 = Source(F0File);
			Assert.That(f0, Does.Contain("IdleQueueF0CA.Occurrence(queue.Actor.TraitsImplementing<ProductionQueue>(), queue, F0QueueType)"), "read from the actor's trait order");
		}

		// Sol F2: one busy and one empty sibling keep two rows with their own tallies, in a deterministic order.
		[Test]
		public void ABusyAndAnEmptySiblingKeepTheirOwnTalliesAndADeterministicOrder()
		{
			var busy = new IdleQueueF0CA.QueueTally(7, "Vehicle", 0);
			var empty = new IdleQueueF0CA.QueueTally(7, "Vehicle", 1);
			busy.Sample(0, IdleQueueF0CA.QueueState.Busy);
			empty.Sample(0, IdleQueueF0CA.QueueState.EmptyBuildable);
			busy.Sample(100, IdleQueueF0CA.QueueState.Busy);
			empty.Sample(100, IdleQueueF0CA.QueueState.EmptyBuildable);

			Assert.That(busy.Busy, Is.EqualTo(100));
			Assert.That(busy.EmptyBuildable, Is.EqualTo(0));
			Assert.That(empty.EmptyBuildable, Is.EqualTo(100));
			Assert.That(empty.Busy, Is.EqualTo(0));

			// same factory, same type: the occurrence breaks the tie, both ways round
			Assert.That(IdleQueueF0CA.CompareTallies(busy, empty), Is.LessThan(0));
			Assert.That(IdleQueueF0CA.CompareTallies(empty, busy), Is.GreaterThan(0));
			var rows = new List<IdleQueueF0CA.QueueTally> { empty, new IdleQueueF0CA.QueueTally(3, "Vehicle", 0), busy, new IdleQueueF0CA.QueueTally(7, "Infantry", 0) };
			rows.Sort(IdleQueueF0CA.CompareTallies);
			Assert.That(rows[0].FactoryId, Is.EqualTo(3u));
			Assert.That(rows[1].QueueType, Is.EqualTo("Infantry"));
			Assert.That(rows[2], Is.SameAs(busy));
			Assert.That(rows[3], Is.SameAs(empty));

			var f0 = Source(F0File);
			Assert.That(f0, Does.Contain(".Int(\"occurrence\", t.Occurrence)"), "the row carries the occurrence");
			Assert.That(f0, Does.Contain("static readonly Comparison<IdleQueueF0CA.QueueTally> F0ByFactory = IdleQueueF0CA.CompareTallies;"));
			Assert.That(f0, Does.Contain("f0DumpTallies.Sort(F0ByFactory);"));
		}

		// Sol F2: a disabled interval is not charged as idle, also when the queue is enabled again.
		[Test]
		public void ADisabledIntervalIsNeverChargedAsIdle()
		{
			var t = new IdleQueueF0CA.QueueTally(9, "Vehicle", 0);
			t.Sample(0, IdleQueueF0CA.QueueState.EmptyBuildable);
			t.Sample(50, IdleQueueF0CA.QueueState.Disabled);
			t.Sample(100, IdleQueueF0CA.QueueState.Disabled);
			t.Sample(150, IdleQueueF0CA.QueueState.EmptyBuildable); // re-enabled: the interval since the disabled sample is still disabled
			Assert.That(t.Disabled, Is.EqualTo(150));
			Assert.That(t.EmptyBuildable, Is.EqualTo(0));

			t.Sample(200, IdleQueueF0CA.QueueState.EmptyBuildable);
			Assert.That(t.EmptyBuildable, Is.EqualTo(50), "the first fully enabled interval is idle again");
			Assert.That(t.Observed, Is.EqualTo(200));
		}

		// Sol F2: the observed coverage of a queue that appears inside a window is less than the window; the clock carries over the reset.
		[Test]
		public void TheObservedCoverageCountsOnlySampledIntervals()
		{
			var t = new IdleQueueF0CA.QueueTally(9, "Vehicle", 0);
			t.Sample(120, IdleQueueF0CA.QueueState.Busy); // first sample: the clock starts, nothing charged
			Assert.That(t.Observed, Is.EqualTo(0));
			Assert.That(t.Samples, Is.EqualTo(1));

			t.Sample(120, IdleQueueF0CA.QueueState.EmptyBuildable); // the dump on a visit tick: not a second sample
			t.Sample(300, IdleQueueF0CA.QueueState.Busy);
			Assert.That(t.Observed, Is.EqualTo(180), "a 300-tick window observed for 180 ticks");
			Assert.That(t.Busy, Is.EqualTo(180));
			Assert.That(t.Samples, Is.EqualTo(2));

			t.ResetWindow();
			Assert.That(t.Observed + t.Busy + t.Samples, Is.EqualTo(0));
			t.Sample(310, IdleQueueF0CA.QueueState.EmptyNothingBuildable);
			Assert.That(t.EmptyNothingBuildable, Is.EqualTo(10), "the clock carries over the window reset");
			Assert.That(t.Observed, Is.EqualTo(10));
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
			foreach (var field in new[] { "\"seat\"", "\"queue\"", "\"factory_id\"", "\"occurrence\"", "\"type\"", "\"ticks_empty_buildable\"", "\"ticks_empty_nothing_buildable\"",
				"\"ticks_busy\"", "\"ticks_disabled\"", "\"ticks_observed\"", "\"samples\"", "\"window\"", "\"gate\"" })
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
			// Sol F2: the shared array keeps disabled queues; only an enabled empty queue is asked for its buildable list
			Assert.That(body, Does.Contain("var enabled = queue.Enabled;"));
			Assert.That(body, Does.Contain("var hasItem = enabled && IdleQueueF0CA.HasAny(queue.AllQueued());"));
			Assert.That(body, Does.Contain("IdleQueueF0CA.Classify(enabled, hasItem, enabled && !hasItem && IdleQueueF0CA.HasAny(queue.BuildableItems()))"));
			Assert.That(body, Does.Contain("F0TallyOf(queue).Sample(now, state);"));
			Assert.That(f0, Does.Contain("const int F0SampleMinTicks = 10;"), "the per-seat sampling is no more often than before");
			foreach (var banned in new[] { "ActorsWithTrait", "ActorsHavingTrait", ".Any(", ".Where(", ".Select(", ".ToList(", ".ToArray(", "QueueOrder", "Next(" })
				Assert.That(body, Does.Not.Contain(banned), banned);

			Assert.That(Source(UbFile), Does.Contain("\t\t\t\tfirstTick = false;\n\t\t\t}\n\n\t\t\t// IDLE-QUEUE F0 (DEV only, [Conditional])"), "every visit samples, a held one too");
			Assert.That(Source(UbFile), Does.Contain("\t\t\tF0SampleQueues(false);\n"));
			// INF-STARVE-01 added its own DEV state rows (CatSkipDescribeState) after the F0 call; the F0 rows stay in the state dump, the dump's tail may follow.
			Assert.That(Source(LogFile), Does.Match(@"\t\t\tF0DescribeState\(sink, tick\);\n(\n\t\t\t//[^\n]*\n\t\t\tCatSkipDescribeState\(sink, tick\);\n)?\t\t}"), "the rows are written at the state dump");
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
		public void TheMcvPaygoRowHasOrderTickFinishAndOutcomePerFactoryQueue()
		{
			var f0 = Source(F0File);
			Assert.That(IdleQueueF0CA.McvRowKind, Is.EqualTo("mcv_paygo"));
			Assert.That(f0, Does.Contain("BotDecisionLine.Begin(IdleQueueF0CA.McvRowKind, tick, ModuleId)"));
			foreach (var field in new[] { "\"queue\"", "\"factory_id\"", "\"producer_id\"", "\"unit\"", "\"order_tick\"", "\"finish\"", "\"outcome\"", "\"candidates\"" })
				Assert.That(f0, Does.Contain(field), field);

			// Sol F1: the start field says plainly that it is the ORDER tick
			Assert.That(f0, Does.Not.Contain(".Int(\"start\""));

			// the three MCV start paths each note a start; the stamp writers are unchanged (McvPaygo01Test counts them)
			var ub = Source(UbFile);
			Assert.That(ub, Does.Contain("F0McvStarted(best, bestItem.Name);"), "the no-yard rebuild");
			Assert.That(ub, Does.Contain("F0McvStarted(queue, name);"), "BuildUnit's external request");
			Assert.That(Source(PaygoFile), Does.Contain("PaygoNoteStart(best);\n\t\t\tF0McvStarted(best, intent.Name);"), "the paygo request step");
			Assert.That(f0, Does.Contain("if (!DecisionLogOn || queue == null || !F0IsMcv(unit))"), "any other unit is ignored");
			Assert.That(f0, Does.Contain("f0McvStarts.Add(new F0McvStart(queue, unit, queue.Actor == player.PlayerActor, world.WorldTick));"), "the order tick and the player-level flag");
			Assert.That(f0, Does.Contain("sink.Commit(F0McvLine(tick, open.Queue, -1L, open.Unit, open.OrderTick, -1, IdleQueueF0CA.LeftQueueOutcome(open), 0));"),
				"a start that left its queue with no matched completion ends with finish -1 and an explicit outcome");

			// the shared MCV manager cache is not written by the measurement
			Assert.That(f0, Does.Not.Contain("mcvManager ??="));
			Assert.That(f0, Does.Not.Contain("mcvManager ="));
		}

		// Sol F1: the completion comes from the production notification (real producer, real produced actor), never from a world entry.
		[Test]
		public void TheMcvCompletionIsTheProductionNotificationNotAWorldEntry()
		{
			var f0 = Source(F0File);
			Assert.That(f0, Does.Contain("#if CAMEO_DEV_LOGGING\n\t// Sol F1 and the re-review of e9016642"));
			Assert.That(f0, Does.Contain("\tpublic partial class UnitBuilderBotModuleCA : INotifyOtherProduction\n\t{\n\t\tvoid INotifyOtherProduction.UnitProducedByOther(Actor self, Actor producer, Actor produced, string productionType, TypeDictionary init)\n\t\t{\n\t\t\tF0McvProduced(producer, produced);\n\t\t}\n\t}\n#endif"),
				"the interface and its callback exist only in a DEV build (Sol re-review of e9016642)");
			Assert.That(f0, Does.Contain("if (producer == null || produced == null || produced.Owner != player || !DecisionLogOn || !F0IsMcv(produced.Info.Name))"));
			Assert.That(f0, Does.Contain("IdleQueueF0CA.MatchProduced(f0McvStarts, unit, producer.ActorID, out var index, out var candidates);"));

			// one caller: the notification. A non-production world entry (ActorAdded: a transport unload, a spawn) closes nothing
			var first = f0.IndexOf("F0McvProduced(producer, produced);", StringComparison.Ordinal);
			Assert.That(first, Is.GreaterThan(0));
			Assert.That(f0.IndexOf("F0McvProduced(producer, produced);", first + 1, StringComparison.Ordinal), Is.LessThan(0));
			Assert.That(f0, Does.Not.Contain("F0McvBuilt"));
			var ub = Source(UbFile);
			Assert.That(ub, Does.Not.Contain("F0McvBuilt"));
			var built = ub.IndexOf("void RollUnitBuilt(Actor a)", StringComparison.Ordinal);
			var builtBody = ub.Substring(built, ub.IndexOf("#endif", built, StringComparison.Ordinal) - built);
			Assert.That(builtBody, Does.Not.Contain("F0"), "the world-entry hook writes ub_unit_built only");

			// release text: no production listener at all, so the engine dispatches each production to no new trait (Sol re-review of e9016642)
			var release = ReleaseText(f0);
			Assert.That(release, Does.Not.Contain(": INotifyOtherProduction"));
			Assert.That(release, Does.Not.Contain("UnitProducedByOther"));
			Assert.That(release, Does.Not.Contain("using OpenRA.Primitives;"));
			Assert.That(release, Does.Contain("\tpublic partial class UnitBuilderBotModuleCA\n\t{\n"));
		}

		// Sol F1: cancel A, then a same-type B from another factory completes. B closes B, never A.
		[Test]
		public void ACancelThenAReplacementFromAnotherFactoryClosesTheReplacementOnly()
		{
			var a = new IdleQueueF0CA.McvStart("mcv", 10, false, 100);
			var b = new IdleQueueF0CA.McvStart("mcv", 20, false, 150);
			var starts = new List<IdleQueueF0CA.McvStart> { a, b };

			// A was cancelled (its start stays open until it leaves the queue); B finishes at factory 20
			Assert.That(IdleQueueF0CA.MatchProduced(starts, "mcv", 20, out var index, out var candidates), Is.EqualTo(IdleQueueF0CA.McvMatch.Matched));
			Assert.That(index, Is.EqualTo(1), "B, not the older A");
			Assert.That(candidates, Is.EqualTo(1));
			Assert.That(starts[index].OrderTick, Is.EqualTo(150));
			starts.RemoveAt(index);

			// A later leaves its queue with no completion: an explicit left_queue, not a loss of B
			Assert.That(IdleQueueF0CA.LeftQueueOutcome(a), Is.EqualTo("left_queue"));

			// the replacement's start was never seen: unmatched, A is not a candidate for a factory-20 completion
			var onlyA = new List<IdleQueueF0CA.McvStart> { new("mcv", 10, false, 100) };
			Assert.That(IdleQueueF0CA.MatchProduced(onlyA, "mcv", 20, out index, out candidates), Is.EqualTo(IdleQueueF0CA.McvMatch.Unmatched));
			Assert.That(index, Is.EqualTo(-1));
			Assert.That(candidates, Is.EqualTo(0));
		}

		// Sol F1: two factories finish in the reverse of their order sequence; each completion closes its own start.
		[Test]
		public void AReversedCompletionOrderClosesEachStartAtItsOwnFactory()
		{
			var a = new IdleQueueF0CA.McvStart("mcv", 10, false, 100);
			var b = new IdleQueueF0CA.McvStart("mcv", 20, false, 120);
			var starts = new List<IdleQueueF0CA.McvStart> { a, b };

			Assert.That(IdleQueueF0CA.MatchProduced(starts, "mcv", 20, out var index, out _), Is.EqualTo(IdleQueueF0CA.McvMatch.Matched));
			Assert.That(starts[index], Is.SameAs(b));
			starts.RemoveAt(index);

			Assert.That(IdleQueueF0CA.MatchProduced(starts, "mcv", 10, out index, out _), Is.EqualTo(IdleQueueF0CA.McvMatch.Matched));
			Assert.That(starts[index], Is.SameAs(a));
		}

		// Sol F1: more than one candidate, or a player-level queue, is ambiguous: no duration is given and the candidates are flagged.
		[Test]
		public void SameFactoryTwinsAndPlayerLevelQueuesAreAmbiguous()
		{
			// two open starts of the type at the producer
			var twins = new List<IdleQueueF0CA.McvStart> { new("mcv", 10, false, 100), new("mcv", 10, false, 130), new("harv", 10, false, 90) };
			Assert.That(IdleQueueF0CA.MatchProduced(twins, "mcv", 10, out var index, out var candidates), Is.EqualTo(IdleQueueF0CA.McvMatch.Ambiguous));
			Assert.That(index, Is.EqualTo(-1));
			Assert.That(candidates, Is.EqualTo(2), "another type is not a candidate");
			IdleQueueF0CA.NoteAmbiguous(twins, "mcv", 10);
			Assert.That(twins[0].AmbiguousSeen && twins[1].AmbiguousSeen, Is.True);
			Assert.That(twins[2].AmbiguousSeen, Is.False);
			Assert.That(IdleQueueF0CA.LeftQueueOutcome(twins[0]), Is.EqualTo("left_queue_after_ambiguous"));

			// a player-level queue (recorded actor = the player actor 1) produces from a building (30): ambiguous, never guessed
			var playerLevel = new List<IdleQueueF0CA.McvStart> { new("mcv", 1, true, 100) };
			Assert.That(IdleQueueF0CA.MatchProduced(playerLevel, "mcv", 30, out index, out candidates), Is.EqualTo(IdleQueueF0CA.McvMatch.Ambiguous));
			Assert.That(candidates, Is.EqualTo(1));

			// an exact factory match is still ambiguous while a player-level start of the type is open (its producer could be the same building)
			var mixed = new List<IdleQueueF0CA.McvStart> { new("mcv", 30, false, 100), new("mcv", 1, true, 110) };
			Assert.That(IdleQueueF0CA.MatchProduced(mixed, "mcv", 30, out index, out candidates), Is.EqualTo(IdleQueueF0CA.McvMatch.Ambiguous));
			Assert.That(candidates, Is.EqualTo(2));

			// an ambiguous or unmatched row carries no order tick (no false duration)
			var f0 = Source(F0File);
			Assert.That(f0, Does.Contain("decisionHub.Decisions.Commit(F0McvLine(now, null, producer.ActorID, unit, -1, now, outcome, candidates));"));
			Assert.That(IdleQueueF0CA.McvMatched, Is.EqualTo("matched"));
			Assert.That(IdleQueueF0CA.McvAmbiguous, Is.EqualTo("ambiguous"));
			Assert.That(IdleQueueF0CA.McvUnmatched, Is.EqualTo("unmatched"));
		}

		// ---- DEV only ----

		[Test]
		public void EveryNewFieldAndBodySitsInsideTheDevLoggingBlocks()
		{
			var f0 = Source(F0File);
			Assert.That(f0, Does.Contain("{\n#if CAMEO_DEV_LOGGING\n\t\t// The bot visits closer than this"), "the fields and helpers open with the DEV block");

			// every hook is [Conditional] and its body is one DEV block
			foreach (var hook in new[] { "void F0SampleQueues(bool force)", "void F0NoteGate(ProductionQueue queue, string reason)", "void F0CappedPick(ProductionQueue queue)",
				"void F0McvStarted(ProductionQueue queue, string unit)", "void F0McvProduced(Actor producer, Actor produced)", "void F0DescribeState(IBotDecisionSink sink, int tick)" })
			{
				Assert.That(f0, Does.Contain("[Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\t" + hook + "\n\t\t{\n#if CAMEO_DEV_LOGGING\n"), hook);
			}

			// what a release build compiles of the file: the empty hooks only
			var release = ReleaseText(f0);
			foreach (var devOnly in new[] { "f0Tallies", "f0McvStarts", "Commit(", "SharedQueues", "NotePick(", "F0NoCandidateReason", "F0IsMcv", "BuildableItems", "AllQueued",
				"F0McvProduced(producer, produced);", "MatchProduced(", "IdleQueueF0CA.Occurrence(", "TraitsImplementing" })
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
