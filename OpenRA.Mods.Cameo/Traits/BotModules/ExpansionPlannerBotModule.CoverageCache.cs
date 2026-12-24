#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// P1 coverage cache S1 (design 77ced8db, addendum 01 6d7a6559): the coverage input step (the refinery, buildable-area and spreader scans and the
	/// model build) runs only when an input changed since the last full build. The inputs are the own refineries and buildable-area actors (cell, tiles,
	/// docks), the spreaders (any owner, F2), the dock enabled states and RefDemandOn (N1). Actor edges bump <c>coverageInputEpoch</c>; the rest is polled
	/// per visit over cached arrays (no allocation). The pure rule is <see cref="CoverageInputEpoch.CanSkip"/>. DEV: the D0 timings and the verify switch.
	/// </summary>
	public partial class ExpansionPlannerBotModule
	{
		// DEV timing slots: the input step (polls, scans, lists), the EnsureAnchorModel call, the witness-survival block inside it, AssignRefineries (both calls) and the evaluation.
		// cov_model_us contains cov_reopen_us and the model's share of cov_assign_us; cov_eval_us contains its own share of cov_assign_us.
		const int CovSlotInputs = 0;
		const int CovSlotModel = 1;
		const int CovSlotReopen = 2;
		const int CovSlotAssign = 3;
		const int CovSlotEval = 4;

		int coverageInputEpoch;
		bool covHooked;
		bool covBuilt;
		int covLastEpoch;
		long covLastPoll;

		// B1: per-ActorInfo answer of CovIsSpreader (an actor's trait set is fixed by its rules).
		readonly Dictionary<ActorInfo, bool> covSpreaderInfo = new();

		// The last full build's inputs, the cached actors the per-visit poll walks (own refineries with their docks in trait order, own buildable-area actors, every spreader actor).
		Actor[] covRefineries = Array.Empty<Actor>();
		CPos[] covRefineryCells = Array.Empty<CPos>();
		DockHost[][] covRefineryDocks = Array.Empty<DockHost[]>();

		// The dock enabled states of the last full build, in the same order as covRefineryDocks flattened. Compared one by one (exact): a folded
		// value could collide once the dock count is large, and a missed change would break parity.
		bool[] covDockStates = Array.Empty<bool>();
		Actor[] covAreas = Array.Empty<Actor>();
		CPos[] covAreaCells = Array.Empty<CPos>();
		Actor[] covSpreaders = Array.Empty<Actor>();
		CPos[] covSpreaderCells = Array.Empty<CPos>();
		IDisabledTrait[] covSpreaderTraits = Array.Empty<IDisabledTrait>();
		bool[] covSpreaderKept = Array.Empty<bool>();
		readonly List<Actor> covRefineryBuf = new();
		readonly List<DockHost[]> covDockBuf = new();
		readonly List<Actor> covAreaBuf = new();

		void CovHook()
		{
			if (covHooked)
				return;

			covHooked = true;
			world.ActorAdded += CovActorAdded;
			world.ActorRemoved += CovActorRemoved;
		}

		void UnhookCoverageEpoch()
		{
			if (!covHooked)
				return;

			covHooked = false;
			world.ActorAdded -= CovActorAdded;
			world.ActorRemoved -= CovActorRemoved;
		}

		void CovActorAdded(Actor a)
		{
			if (CovAffectsInputs(a))
				coverageInputEpoch++;
		}

		void CovActorRemoved(Actor a)
		{
			if (CovAffectsInputs(a))
				coverageInputEpoch++;
		}

		// An own refinery or buildable-area actor, or any spreader whatever its owner (F2). An owner change is a remove then an add, so both edges are seen.
		bool CovAffectsInputs(Actor a) =>
			(a.Owner == player && (a.Info.HasTraitInfo<RefineryInfo>() || a.Info.HasTraitInfo<GivesBuildableAreaInfo>()))
			|| CovIsSpreader(a);

		// B1 (Fable 214979fa): one actor may carry several ISeedableResource traits (starwars.yaml SeedsResource@C/@N/@M), and the single-trait query throws on those.
		// An actor's trait set is fixed by its ActorInfo, so the answer is found once per ActorInfo (TraitsImplementing, several traits allowed) and then read:
		// the add/remove hooks allocate nothing after the first actor of each type.
		bool CovIsSpreader(Actor a)
		{
			if (!covSpreaderInfo.TryGetValue(a.Info, out var spreads))
			{
				spreads = a.TraitsImplementing<ISeedableResource>().Any();
				covSpreaderInfo[a.Info] = spreads;
			}

			return spreads;
		}

		/// <summary>
		/// The per-visit poll over the cached actors. Returns true when a cached actor is dead, out of the world or moved, or a spreader's kept state
		/// (alive, in the world, not disabled: the SpreaderCells filter) differs from the build, or a cached dock's IsEnabledAndInWorld (trait order) differs from the build's state (compared one by one, exact).
		/// <paramref name="poll"/> folds RefDemandOn (N1). For-loops over arrays only: nothing is allocated.
		/// </summary>
		bool CovPoll(out long poll)
		{
			poll = 0;
			var gone = false;
			var refineries = covRefineries;
			var k = 0;
			for (var i = 0; i < refineries.Length; i++)
			{
				var a = refineries[i];
				if (a.IsDead || !a.IsInWorld || a.Location != covRefineryCells[i])
					gone = true;

				var docks = covRefineryDocks[i];
				for (var d = 0; d < docks.Length; d++, k++)
					if (k >= covDockStates.Length || covDockStates[k] != docks[d].IsEnabledAndInWorld)
						gone = true;
			}

			if (k != covDockStates.Length)
				gone = true;

			var areas = covAreas;
			for (var i = 0; i < areas.Length; i++)
			{
				var a = areas[i];
				if (a.IsDead || !a.IsInWorld || a.Location != covAreaCells[i])
					gone = true;
			}

			var spreaders = covSpreaders;
			for (var i = 0; i < spreaders.Length; i++)
			{
				var a = spreaders[i];
				var t = covSpreaderTraits[i];
				var kept = !(a.IsDead || !a.IsInWorld || (t != null && t.IsTraitDisabled));
				if (kept != covSpreaderKept[i] || a.Location != covSpreaderCells[i])
					gone = true;
			}

			poll = CoverageInputEpoch.Fold(poll, RefDemandOn);
			return gone;
		}

		// After a full build: cache the actors it read and the poll value it saw. A build the same-tick guard refused leaves the cache unbuilt, so the next visit is a full one.
		void CovCommit(bool willBuild)
		{
			covRefineries = covRefineryBuf.ToArray();
			covRefineryDocks = covDockBuf.ToArray();
			covRefineryCells = new CPos[covRefineries.Length];
			for (var i = 0; i < covRefineries.Length; i++)
				covRefineryCells[i] = covRefineries[i].Location;

			var dockStates = new List<bool>();
			foreach (var docks in covRefineryDocks)
				foreach (var dock in docks)
					dockStates.Add(dock.IsEnabledAndInWorld);

			covDockStates = dockStates.ToArray();

			covAreas = covAreaBuf.ToArray();
			covAreaCells = new CPos[covAreas.Length];
			for (var i = 0; i < covAreas.Length; i++)
				covAreaCells[i] = covAreas[i].Location;

			var spreaders = new List<Actor>();
			var traits = new List<IDisabledTrait>();
			var kept = new List<bool>();
			foreach (var tp in world.ActorsWithTrait<ISeedableResource>())
			{
				var a = tp.Actor;
				var d = tp.Trait as IDisabledTrait;
				spreaders.Add(a);
				traits.Add(d);
				kept.Add(!(a.IsDead || !a.IsInWorld || (d != null && d.IsTraitDisabled)));
			}

			covSpreaders = spreaders.ToArray();
			covSpreaderTraits = traits.ToArray();
			covSpreaderKept = kept.ToArray();
			covSpreaderCells = new CPos[covSpreaders.Length];
			for (var i = 0; i < covSpreaders.Length; i++)
				covSpreaderCells[i] = covSpreaders[i].Location;

			CovDevSnapshot();
			if (!willBuild)
			{
				covBuilt = false;
				return;
			}

			covLastEpoch = coverageInputEpoch;
			CovPoll(out covLastPoll);
			covBuilt = true;
		}

		// ---- DEV only: D0 marks, the sweep line and the D5 verify switch. Record only: no value here is read by a decision. ----
#if CAMEO_DEV_LOGGING
		sealed class CovDevInputs
		{
			public readonly List<CPos> RefineryCells = new();
			public readonly HashSet<CPos> Blockers = new();
			public readonly List<bool> DockEnabled = new();
			public List<CPos> Spreaders;
			public bool RefDemand;
		}

		const int CovDevSweepLineCap = 200;
		const int CovDevMismatchCap = 20;

		readonly long[] covDevStart = new long[5];
		readonly long[] covDevTicks = new long[5];
		int covDevSkip = -1;
		int covDevProbes;
		int covDevHits;
		RefineryProbeBudget covDevBudget;
		int covDevProbes0;
		int covDevHits0;
		int covDevVisitsSinceReopen;
		int covDevVisitsSinceSweep;
		int covDevReopens;
		int covDevSweepLines;
		int covDevMismatches;
		CovDevInputs covDevLast;

		static long CovDevUs(long ticks) => (long)(ticks * 1000000.0 / System.Diagnostics.Stopwatch.Frequency);

		// The fields appended to the EXP-PERF-01 and EXP-SLOW-01 lines (whole microseconds, culture-free). cov_skip is -1 when the call made no coverage visit.
		string CovDevFields() =>
			$" cov_skip={covDevSkip} cov_inputs_us={CovDevUs(covDevTicks[CovSlotInputs])} cov_model_us={CovDevUs(covDevTicks[CovSlotModel])} cov_reopen_us={CovDevUs(covDevTicks[CovSlotReopen])}"
			+ $" cov_assign_us={CovDevUs(covDevTicks[CovSlotAssign])} cov_eval_us={CovDevUs(covDevTicks[CovSlotEval])} cov_probes={covDevProbes} cov_hits={covDevHits}";

		void CovDevResetCall()
		{
			Array.Clear(covDevTicks, 0, covDevTicks.Length);
			covDevSkip = -1;
			covDevProbes = 0;
			covDevHits = 0;
		}

		// The inputs the way the replan reads them today: a fresh scan, no cache.
		CovDevInputs CovDevGather()
		{
			var g = new CovDevInputs();
			foreach (var tp in world.ActorsWithTrait<Refinery>())
			{
				var a = tp.Actor;
				if (a.Owner != player || a.IsDead || !a.IsInWorld || !CountsAsFieldRefinery(a.Info))
					continue;

				g.RefineryCells.Add(a.Location);
				var tiles = a.Info.TraitInfos<BuildingInfo>().FirstOrDefault()?.Tiles(a.Location);
				if (tiles != null)
					foreach (var c in tiles)
						g.Blockers.Add(c);

				var geometry = RefineryDockGeometry(a);
				foreach (var c in geometry.Cells)
					g.Blockers.Add(c);

				foreach (var e in geometry.Enabled)
					g.DockEnabled.Add(e);
			}

			foreach (var tp in world.ActorsWithTrait<GivesBuildableArea>())
			{
				var a = tp.Actor;
				if (a.Owner != player || a.IsDead || !a.IsInWorld)
					continue;

				var tiles = a.Info.TraitInfos<BuildingInfo>().FirstOrDefault()?.Tiles(a.Location);
				if (tiles != null)
					foreach (var c in tiles)
						g.Blockers.Add(c);
			}

			g.Spreaders = SpreaderCells();
			g.RefDemand = RefDemandOn;
			return g;
		}

		// The first difference between the last full build's inputs and a fresh gather, or null.
		static string CovDevDiff(CovDevInputs last, CovDevInputs now)
		{
			if (last.RefDemand != now.RefDemand)
				return $"refdemand last={last.RefDemand} now={now.RefDemand}";

			if (!last.RefineryCells.SequenceEqual(now.RefineryCells))
				return $"refinery_cells last={last.RefineryCells.Count} now={now.RefineryCells.Count}";

			if (!last.Blockers.SetEquals(now.Blockers))
				return $"blockers last={last.Blockers.Count} now={now.Blockers.Count}";

			if (!last.DockEnabled.SequenceEqual(now.DockEnabled))
				return $"dock_enabled last={string.Join(",", last.DockEnabled.Select(e => e ? 1 : 0))} now={string.Join(",", now.DockEnabled.Select(e => e ? 1 : 0))}";

			if (!last.Spreaders.SequenceEqual(now.Spreaders))
				return $"spreaders last={last.Spreaders.Count} now={now.Spreaders.Count}";

			return null;
		}
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CovDevStart(int slot)
		{
#if CAMEO_DEV_LOGGING
			covDevStart[slot] = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CovDevStop(int slot)
		{
#if CAMEO_DEV_LOGGING
			covDevTicks[slot] += System.Diagnostics.Stopwatch.GetTimestamp() - covDevStart[slot];
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CovDevVisit()
		{
#if CAMEO_DEV_LOGGING
			covDevVisitsSinceReopen++;
			covDevVisitsSinceSweep++;
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CovDevSkipped(bool skipped)
		{
#if CAMEO_DEV_LOGGING
			covDevSkip = skipped ? 1 : 0;
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CovDevReopened()
		{
#if CAMEO_DEV_LOGGING
			covDevReopens++;
			covDevVisitsSinceReopen = 0;
#endif
		}

		// The evaluation's probe and witness-hit counts for this call (the budget is replaced when a pass re-arms: then its counters are this call's alone).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CovDevEvalBegin()
		{
#if CAMEO_DEV_LOGGING
			covDevBudget = coverageBudget;
			covDevProbes0 = coverageBudget.ProbesUsed;
			covDevHits0 = coverageBudget.CacheHits;
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CovDevEvalEnd()
		{
#if CAMEO_DEV_LOGGING
			var same = ReferenceEquals(coverageBudget, covDevBudget);
			covDevProbes += coverageBudget.ProbesUsed - (same ? covDevProbes0 : 0);
			covDevHits += coverageBudget.CacheHits - (same ? covDevHits0 : 0);
#endif
		}

		// A sweep completed: its length in visits since the last re-open, the re-opens since the last completed sweep (a re-open restarts the sweep) and the visits since then.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CovDevSweepDone()
		{
#if CAMEO_DEV_LOGGING
			if (covDevSweepLines < CovDevSweepLineCap)
			{
				covDevSweepLines++;
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"EXP-COV-SWEEP player={player.ClientIndex} tick={world.WorldTick} sweep_visits={covDevVisitsSinceReopen} reopens={covDevReopens} visits_since_last_sweep={covDevVisitsSinceSweep} anchors={anchors.Count} scanned={coverageSweepScanned}");
			}

			covDevReopens = 0;
			covDevVisitsSinceSweep = 0;
#endif
		}

		// The verify copy of a full build's inputs, kept only while the switch is on.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CovDevSnapshot()
		{
#if CAMEO_DEV_LOGGING
			covDevLast = Info.VerifyCoverageCache ? CovDevGather() : null;
#endif
		}

		// D5: on a skipped visit, gather the inputs the old way and compare them with the last full build's. Never rebuilds the model.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CovDevVerify()
		{
#if CAMEO_DEV_LOGGING
			if (!Info.VerifyCoverageCache || covDevLast == null)
				return;

			var diff = CovDevDiff(covDevLast, CovDevGather());
			if (diff == null)
				return;

			covDevMismatches++;
			if (covDevMismatches <= CovDevMismatchCap || covDevMismatches % 100 == 0)
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"COVERAGE-CACHE MISMATCH player={player.ClientIndex} tick={world.WorldTick} n={covDevMismatches} first={diff}");
#endif
		}
		// end CovDevVerify
	}
}
