#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BB-PERF-01 (DEV only, record only; PT1218 finding 5: BaseBuilder had 269 calls of 5 ms or more in game 1, 31 in game 2, no phase evidence). The same device as the planner's EXP-PERF-01:
	/// one BotTick call is timed and, at 5 ms or more after tick 10, one debug line splits it at fixed marks (the time from the previous recorded mark, or the call start, to each mark; a mark
	/// the call never reached is absent; <c>afterq</c> = from the last mark to the end: the refinery sell, and on a tick without a sweep the placement resumes). The marks sit in code order, one name per index. Every helper is
	/// [Conditional(CAMEO_DEV_LOGGING)]: a release build has no field, no clock read and no call. No value here is read by a decision. At most <see cref="BbPerfLineCap"/> lines per seat per game,
	/// whole microseconds only (culture-free). gc0 / gc2 are the collections that ran during the call (a call that carried a gen2 pause shows it).
	/// </summary>
	public partial class BaseBuilderBotModuleCA
	{
		// Mark order = the phase index. 0-3 are BotTickVisit's, 4-7 the queue manager's Tick. The rest of the call is "afterq": the refinery sell, and on a tick without a sweep the placement resumes
		// (that branch of the manager is pinned by PerfBbLaneC01Test and carries no mark).
		internal const int BbPerfPre = 0;       // SampleSpendIncome and the DEV samplers
		internal const int BbPerfHead = 1;      // first-tick setup, rally points, best resource location
		internal const int BbPerfPower = 2;     // the builders loop: power projection and in-flight recount, power assessment
		internal const int BbPerfEcon = 3;      // expansion prebuild, production scaling, refinery search pump, ref2 stall sample
		internal const int BbPerfMgrPre = 4;    // manager Tick: probes, latches, water check, before the sweep gate
		internal const int BbPerfMgrHead = 5;   // sweep: the player's building walk, crawl poll, power margin
		internal const int BbPerfMgrQueues = 6; // sweep: the per-queue visits (picks, starts, placement searches)
		internal const int BbPerfMgrTail = 7;   // sweep: ledger flushes, wait cooldown

#if CAMEO_DEV_LOGGING
		const double BbPerfCallMs = 5.0;
		const int BbPerfLineCap = 400;
		static readonly string[] BbPerfNames = { "pre", "head", "power", "econ", "mgrpre", "mgrhead", "mgrqueues", "mgrtail" };
		readonly long[] bbPerfMarks = new long[8];
		long bbPerfStart;
		int bbPerfVisits;
		int bbPerfGc0;
		int bbPerfGc2;
		int bbPerfLines;
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void BbPerfBegin()
		{
#if CAMEO_DEV_LOGGING
			System.Array.Clear(bbPerfMarks, 0, bbPerfMarks.Length);
			bbPerfVisits = 0;
			bbPerfGc0 = System.GC.CollectionCount(0);
			bbPerfGc2 = System.GC.CollectionCount(2);
			bbPerfStart = System.Diagnostics.Stopwatch.GetTimestamp();
			if (bbSpikeProbe != null)
				bbSpikeProbe.Begin(switchesActive && CrawlLog.Active && !bbSpikeAblation.Off(player, AblationIds.BbSpikeProbe));
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		internal void BbPerfMark(int mark)
		{
#if CAMEO_DEV_LOGGING
			bbPerfMarks[mark] = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
		}

		/// <summary>One queue visit of the sweep (a count on the line, to tell many cheap visits from one expensive one).</summary>
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		internal void BbPerfVisit()
		{
#if CAMEO_DEV_LOGGING
			bbPerfVisits++;
#endif
		}

		// BB-SWEEP-SPLIT-01: the steps inside econ_us (expansion prebuild, production scaling, refinery search pump, ref2 stall sample), each timed
		// from the previous one, the first from the power mark; what is left up to the econ mark is the tail. Read by the BB-SPIKE probe only.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void BbPerfEconMark(int mark)
		{
#if CAMEO_DEV_LOGGING
			BbSpikeActive?.EconMark(mark);
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void BbPerfEnd()
		{
#if CAMEO_DEV_LOGGING
			var end = System.Diagnostics.Stopwatch.GetTimestamp();
			if (bbSpikeProbe is { Active: true })
			{
				var gc0 = System.GC.CollectionCount(0) - bbPerfGc0;
				var gc2 = System.GC.CollectionCount(2) - bbPerfGc2;
				bbSpikeProbe.Finish(world.WorldTick, bbPerfStart, end, bbPerfMarks, bbPerfVisits, gc0, gc2);
				return;
			}

			var totalUs = (end - bbPerfStart) * 1000000 / System.Diagnostics.Stopwatch.Frequency;
			if (totalUs < (long)(BbPerfCallMs * 1000) || world.WorldTick <= 10 || bbPerfLines >= BbPerfLineCap)
				return;

			bbPerfLines++;
			var parts = new System.Text.StringBuilder();
			var last = bbPerfStart;
			for (var i = 0; i < bbPerfMarks.Length; i++)
			{
				if (bbPerfMarks[i] == 0)
					continue;

				parts.Append(' ').Append(BbPerfNames[i]).Append("_us=").Append((bbPerfMarks[i] - last) * 1000000 / System.Diagnostics.Stopwatch.Frequency);
				last = bbPerfMarks[i];
			}

			parts.Append(" afterq_us=").Append((end - last) * 1000000 / System.Diagnostics.Stopwatch.Frequency);
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"BB-PERF-01 player={player.ClientIndex} tick={world.WorldTick} total_us={totalUs} visits={bbPerfVisits} gc0={System.GC.CollectionCount(0) - bbPerfGc0} gc2={System.GC.CollectionCount(2) - bbPerfGc2}{parts}");
#endif
		}
	}
}
