#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

// E1-c (design a6f14862 sections 6 and 7, addenda 03 and 05): the DEV half of the estimate host. The whole file is compiled only with CAMEO_DEV_LOGGING,
// so a release build has no timer, no counter and no knob log.
#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.Diagnostics;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	internal sealed partial class BotFogMemory
	{
		static readonly string[] EstimateKnobOrder =
		[
			EnemyEstimateKnobs.Hold, EnemyEstimateKnobs.Memory, EnemyEstimateKnobs.Mirror, EnemyEstimateKnobs.BaseStale, EnemyEstimateKnobs.UnseenCap,
			EnemyEstimateKnobs.SpendShareFloor, EnemyEstimateKnobs.IncomePerRefinery, EnemyEstimateKnobs.IncomePerHarvester, EnemyEstimateKnobs.OwnWindow,
			EnemyEstimateKnobs.KillBlindTrust, EnemyEstimateKnobs.UnlocatedPlace,
		];

		// The last resolved value and the prior of every knob the host read (written by EstimateKnob). Setting an existing key allocates nothing.
		readonly Dictionary<string, (int Prior, int Value)> estimateKnobLog = new(StringComparer.Ordinal);
		bool estimateKnobsRowWritten;

		// Two timers per pass. pass_us = the estimate's own parts: EstimateFrameBegin, EstimatePassBegin and AdvanceEstimate for every enemy, EstimateFrameEnd. The
		// per-record calls inside Observe (EstimateSighted, EstimateForgotten) are NOT in it: timing each would cost more than the call. scope_us = EstimateFrameBegin to
		// EstimateFrameEnd, the whole enemy loop of the situation (Observe, profiles, regions), so it holds those calls and errs high. The time and bytes of the DEV
		// rows written inside the pass are taken out of both. The 0.5 ms budget and the allocation count read the parts; the 5 ms spike count reads the scope.
		long estimatePassStamp;
		long estimatePartStamp;
		long estimatePartAllocStamp;
		long estimatePassPartTicks;
		long estimatePassPartBytes;
		long estimatePassRowTicks;
		long estimatePassRowBytes;
		long estimateRowStamp;
		long estimateRowAllocStamp;
		int estimatePassTick;
		int estimatePassRecordCalls;
		int estimatePasses;

		// Uncapped counters for the whole game (addendum 03 item 3, addendum 05): plain fields, so a capped or dropped row cannot hide the worst value.
		internal long EstimatePassUsMax;
		internal long EstimateScopeUsMax;
		internal int EstimatePassOver500;
		internal int EstimatePassOver1000;
		internal int EstimateOver5Ms;
		internal long EstimatePassAllocBytesMax;
		internal int EstimatePassAllocPasses;

		// E1-c2b: the calls outside the pass (addendum 03 item 3, addendum 05). hook = the two world events (every actor added or removed in the world goes through
		// them); kill_note = NoteKill; unlocated_at = the place query of the seam. seam_reads = reads of the published frame through EstimateCurrent (every place query
		// is one of them, so seam_reads >= unlocated_at_reads); the host's own rows read the frame directly and are not counted. nested_calls = a timed call that began
		// while another was open or while a pass was open (wanted: 0; such a call is not timed). over_5ms also counts any of these calls of 5 ms or more after tick 10.
		internal long EstimateHookUsMax;
		internal long EstimateHookAllocBytesMax;
		internal long EstimateKillNoteUsMax;
		internal long EstimateKillNoteAllocBytesMax;
		internal long EstimateUnlocatedAtUsMax;
		internal int EstimateUnlocatedAtReadsMaxPerTick;
		internal long EstimateSeamReads;
		internal long EstimateUnlocatedAtReads;
		internal int EstimateNestedCalls;
		int estimateCallDepth;
		long estimateCallStamp;
		long estimateCallAllocStamp;
		int estimateReadTick = -1;
		int estimateReadsThisTick;
		bool estimateCompareWritten;
		int estimateCompareTick;
		bool estimateCompareFlip;
		bool parityHeld;

		internal bool TryEstimateRow(int tick, bool regular, ref bool held, out int capped)
		{
			var admitted = estimateRows.Admit(tick, regular, ref held);
			capped = estimateRows.RowsCapped;
			return admitted;
		}

		void EstimateKnobNote(string key, int prior, int value) => estimateKnobLog[key] = (prior, value);

		void OnActorRemovedTimed(Actor actor)
		{
			EstimateCallStart();
			OnActorRemoved(actor);
			EstimateCallStop(ref EstimateHookUsMax, ref EstimateHookAllocBytesMax);
		}

		void OnActorAddedTimed(Actor actor)
		{
			EstimateCallStart();
			OnActorAdded(actor);
			EstimateCallStop(ref EstimateHookUsMax, ref EstimateHookAllocBytesMax);
		}

		void EstimateKillNoteStart() => EstimateCallStart();

		void EstimateKillNoteStop() => EstimateCallStop(ref EstimateKillNoteUsMax, ref EstimateKillNoteAllocBytesMax);

		// None of these calls should run inside another one or inside the pass, so one pair of stamps serves all of them. The depth count checks that claim: a
		// nested call is counted and left untimed, and the outer call's stamps stay whole.
		void EstimateCallStart()
		{
			if (estimateCallDepth++ > 0 || estimatePassOpen)
			{
				EstimateNestedCalls++;
				if (estimateCallDepth > 1)
					return;
			}

			estimateCallAllocStamp = GC.GetAllocatedBytesForCurrentThread();
			estimateCallStamp = Stopwatch.GetTimestamp();
		}

		void EstimateCallStop(ref long usMax, ref long bytesMax)
		{
			if (--estimateCallDepth > 0)
				return;

			var us = EstimatePassMath.Microseconds(Stopwatch.GetTimestamp() - estimateCallStamp, Stopwatch.Frequency);
			var bytes = GC.GetAllocatedBytesForCurrentThread() - estimateCallAllocStamp;
			if (us > usMax)
				usMax = us;
			if (bytes > bytesMax)
				bytesMax = bytes;
			if (us >= 5000 && viewer.World.WorldTick > 10)
				EstimateOver5Ms++;
		}

		long EstimateUnlocatedAtTimed(EnemyEstimateFrame frame, CPos cell)
		{
			var stamp = Stopwatch.GetTimestamp();
			var value = frame.UnlocatedAt(cell);
			var us = EstimatePassMath.Microseconds(Stopwatch.GetTimestamp() - stamp, Stopwatch.Frequency);
			if (us > EstimateUnlocatedAtUsMax)
				EstimateUnlocatedAtUsMax = us;

			var now = viewer.World.WorldTick;
			if (us >= 5000 && now > 10)
				EstimateOver5Ms++;

			EstimateUnlocatedAtReads++;
			if (now != estimateReadTick)
			{
				estimateReadTick = now;
				estimateReadsThisTick = 0;
			}

			if (++estimateReadsThisTick > EstimateUnlocatedAtReadsMaxPerTick)
				EstimateUnlocatedAtReadsMaxPerTick = estimateReadsThisTick;

			return value;
		}

		/// <summary>
		/// E1-c: the per-bot DEV row `estimate_compare` (design section 6): what a reader uses today beside what it would use with the estimate. Values only: no reader
		/// reads the estimate here, and `live` is 0 until a reader's own switch exists (the `outmatch` block comes with its reader in E1-d). Called by the situation
		/// after each rebuild; written every 750 ticks and when the parity verdict changes. A regular row also carries the whole-game counters, so the last row that
		/// reached the file is a lower bound of every one of them.
		/// parity: old = the situation's team ratio; new = old x remembered / estimate; the floor is the learned crawl floor on the prior the situation passes in
		/// (the planner's cover exemption is planner state and is not applied here). place_*: old = the merged region threat of all this bot's providers at the cell (what the place readers use, MergedThreatAt), new =
		/// max(old, UnlocatedAt), and own = this bot's own provider alone (Workhorse R1: the readers merge every provider). The target cell is the main target's base point of this frame (a mean point); without one, place_mid and place_target read -1.
		/// prod_rate: old = the fixed per-building term of EnemyProductionPerGameMin, new = the sum of the enemies' assumed rates, both per game minute.
		/// </summary>
		internal void EstimateCompare(int tick, OpenRA.Player target, int parityOldPct, long remembered, int floorPriorPct, IBotRegionThreatProvider own,
			IBotRegionThreatProvider[] merged, long prodOldPerGameMin, long ticksPerGameMin)
		{
			if (!EstimateOn || !estimatePublished)
				return;

			var sink = viewer.World.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			var frame = estimateFront;
			var floor = CrawlParityTeam.Floor(estimateKnobs, floorPriorPct);
			var parityNew = EstimateCompareMath.ParityNew(parityOldPct, remembered, frame.Total);
			var flip = EstimateCompareMath.ParityFlip(parityOldPct, parityNew, floor);
			if (!EstimateCompareMath.Due(estimateCompareWritten, estimateCompareTick, tick, estimateCompareFlip, flip))
				return;

			var regular = EstimateCompareMath.Regular(estimateCompareWritten, estimateCompareTick, tick);
			if (!estimateRows.Admit(tick, regular, ref parityHeld))
				return;

			estimateCompareWritten = true;
			estimateCompareTick = tick;
			estimateCompareFlip = flip;

			var home = viewer.HomeLocation;
			var homeOwn = own?.RememberedEnemyThreatAt(home) ?? 0;
			var homeOld = merged.MergedThreatAt(home);
			var hasTarget = frame.TryBasePoint(EstimateSlot(target), out var targetCell);
			var midCell = EstimateCompareMath.Mid(home, targetCell);
			long midOwn = -1, midOld = -1, midNew = -1, targetOwn = -1, targetOld = -1, targetNew = -1;
			if (hasTarget)
			{
				midOwn = own?.RememberedEnemyThreatAt(midCell) ?? 0;
				midOld = merged.MergedThreatAt(midCell);
				midNew = EstimateCompareMath.PlaceNew(midOld, frame.UnlocatedAt(midCell));
				targetOwn = own?.RememberedEnemyThreatAt(targetCell) ?? 0;
				targetOld = merged.MergedThreatAt(targetCell);
				targetNew = EstimateCompareMath.PlaceNew(targetOld, frame.UnlocatedAt(targetCell));
			}

			long rateMilli = 0;
			foreach (var pair in estimateSlots)
				rateMilli = EnemyEstimateFrame.SatAdd(rateMilli, frame.RateMilli(pair.Value));

			var line = BotDecisionLine.Begin("decision", tick, "fog_memory")
				.Int("seat", Array.IndexOf(viewer.World.Players, viewer))
				.Str("topic", "estimate_compare")
				.Str("why", regular ? "regular" : "flip")
				.Int("frame_tick", frame.Tick)
				.Int("parity.old", parityOldPct)
				.Int("parity.new", parityNew)
				.Int("parity.floor", floor)
				.Long("parity.remembered", remembered)
				.Long("parity.estimate", frame.Total)
				.Int("parity.flip", flip ? 1 : 0)
				.Int("parity.live", 0)
				.Long("place_home.own", homeOwn)
				.Long("place_home.old", homeOld)
				.Long("place_home.new", EstimateCompareMath.PlaceNew(homeOld, frame.UnlocatedAt(home)))
				.Int("place_target.known", hasTarget ? 1 : 0)
				.Long("place_mid.own", midOwn)
				.Long("place_mid.old", midOld)
				.Long("place_mid.new", midNew)
				.Long("place_target.own", targetOwn)
				.Long("place_target.old", targetOld)
				.Long("place_target.new", targetNew)
				.Long("prod_rate.old", prodOldPerGameMin)
				.Long("prod_rate.new", EstimateCompareMath.RatePerGameMin(rateMilli, ticksPerGameMin));
			if (regular)
				line = EstimateCounters(line);

			sink.Commit(line);
		}

		/// <summary>
		/// E1-c2c: the whole-game counters once more at the end of the log (addendum 05: a read-out without this row, or with any dropped batch, is INCONCLUSIVE).
		/// Called through IBotDecisionFinalRows from inside the sink's finish step. Written whenever the estimate is on, also for a bot that never published a pass
		/// (`passes` 0 says so).
		/// </summary>
		internal void WriteEstimateFinalRow(IBotDecisionSink sink, int tick)
		{
			if (!EstimateOn || sink == null || !sink.Enabled)
				return;

			sink.Commit(EstimateCounters(BotDecisionLine.Begin("decision", tick, "fog_memory")
				.Int("seat", Array.IndexOf(viewer.World.Players, viewer))
				.Str("topic", "estimate_final")
				.Int("passes", estimatePasses)
				.Int("published", estimatePublished ? 1 : 0)));
		}

		// The whole-game counters (plain fields: a capped or dropped row cannot hide the worst value). On every regular compare row and on the final row.
		BotDecisionLine EstimateCounters(BotDecisionLine line) => line
			.Long("pass_us_max", EstimatePassUsMax)
			.Long("scope_us_max", EstimateScopeUsMax)
			.Int("pass_over_500", EstimatePassOver500)
			.Int("pass_over_1000", EstimatePassOver1000)
			.Long("pass_alloc_bytes_max", EstimatePassAllocBytesMax)
			.Int("pass_alloc_passes", EstimatePassAllocPasses)
			.Long("hook_us_max", EstimateHookUsMax)
			.Long("hook_alloc_bytes_max", EstimateHookAllocBytesMax)
			.Long("kill_note_us_max", EstimateKillNoteUsMax)
			.Long("kill_note_alloc_bytes_max", EstimateKillNoteAllocBytesMax)
			.Long("unlocated_at_us_max", EstimateUnlocatedAtUsMax)
			.Int("unlocated_at_reads_max_per_tick", EstimateUnlocatedAtReadsMaxPerTick)
			.Long("seam_reads", EstimateSeamReads)
			.Long("unlocated_at_reads", EstimateUnlocatedAtReads)
			.Int("over_5ms", EstimateOver5Ms)
			.Int("nested_calls", EstimateNestedCalls)
			.Int("rows_capped", estimateRows.RowsCapped);


		void EstimatePassTimerStart(int tick)
		{
			estimatePassTick = tick;
			estimatePassRowTicks = 0;
			estimatePassRowBytes = 0;
			estimatePassPartTicks = 0;
			estimatePassPartBytes = 0;
			estimatePassRecordCalls = 0;
			estimatePassStamp = Stopwatch.GetTimestamp();
		}

		// One per-record call inside Observe (EstimateSighted or EstimateForgotten). Their time is in scope_us only; the count lets a reader judge what pass_us leaves out.
		void EstimateRecordNote() => estimatePassRecordCalls++;

		void EstimatePartStart()
		{
			estimatePartAllocStamp = GC.GetAllocatedBytesForCurrentThread();
			estimatePartStamp = Stopwatch.GetTimestamp();
		}

		void EstimatePartStop()
		{
			estimatePassPartTicks += Stopwatch.GetTimestamp() - estimatePartStamp;
			estimatePassPartBytes += GC.GetAllocatedBytesForCurrentThread() - estimatePartAllocStamp;
		}

		void EstimatePassTimerStop()
		{
			var scopeUs = EstimatePassMath.Microseconds(Stopwatch.GetTimestamp() - estimatePassStamp - estimatePassRowTicks, Stopwatch.Frequency);
			var us = EstimatePassMath.Microseconds(estimatePassPartTicks - estimatePassRowTicks, Stopwatch.Frequency);
			var bytes = estimatePassPartBytes - estimatePassRowBytes;
			estimatePassUs = us;
			estimateScopeUs = scopeUs;
			estimatePassRecords = estimatePassRecordCalls;
			estimatePasses++;
			if (us > EstimatePassUsMax)
				EstimatePassUsMax = us;
			if (scopeUs > EstimateScopeUsMax)
				EstimateScopeUsMax = scopeUs;
			if (us > 500)
				EstimatePassOver500++;
			if (us > 1000)
				EstimatePassOver1000++;
			if (scopeUs >= 5000 && estimatePassTick > 10)
				EstimateOver5Ms++;

			// The first three passes may allocate (first-use paths: the frames, the cores, the tables growing).
			if (estimatePasses > 3 && bytes > 0)
			{
				EstimatePassAllocPasses++;
				if (bytes > EstimatePassAllocBytesMax)
					EstimatePassAllocBytesMax = bytes;
			}
		}

		void EstimateRowTimerStart()
		{
			estimateRowAllocStamp = GC.GetAllocatedBytesForCurrentThread();
			estimateRowStamp = Stopwatch.GetTimestamp();
		}

		void EstimateRowTimerStop()
		{
			estimatePassRowTicks += Stopwatch.GetTimestamp() - estimateRowStamp;
			estimatePassRowBytes += GC.GetAllocatedBytesForCurrentThread() - estimateRowAllocStamp;
		}

		// The runtime-read proof (training gate step 4): once per game, at the first pass that has read all eleven knobs, the resolved values and their priors.
		void WriteEstimateKnobsRow(IBotDecisionSink sink, int tick)
		{
			if (estimateKnobsRowWritten || estimateKnobLog.Count < EstimateKnobOrder.Length)
				return;

			estimateKnobsRowWritten = true;
			var line = BotDecisionLine.Begin("decision", tick, "fog_memory")
				.Int("seat", Array.IndexOf(viewer.World.Players, viewer))
				.Str("topic", "estimate_knobs")
				.Int("learned_provider", estimateKnobs != null ? 1 : 0);
			foreach (var key in EstimateKnobOrder)
			{
				var (prior, value) = estimateKnobLog[key];
				line = line.Int(key, value).Int(key + ".prior", prior);
			}

			sink.Commit(line);
		}
	}

	/// <summary>Pure helper of the pass timer.</summary>
	internal static class EstimatePassMath
	{
		public static long Microseconds(long ticks, long frequency) => ticks <= 0 || frequency <= 0 ? 0 : ticks * 1000000 / frequency;
	}
}
#endif
