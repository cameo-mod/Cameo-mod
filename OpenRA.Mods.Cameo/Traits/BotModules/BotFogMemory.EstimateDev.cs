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

		void EstimateKnobNote(string key, int prior, int value) => estimateKnobLog[key] = (prior, value);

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
