#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// EXP-FOLLOWUP-01 (c) (row exp_yard_p1_refinery; EXP_FOLLOWUP_01_RULING amendments A1 + A2). The pure decisions of the expansion yard's P1 refinery pre-step
	/// (BaseBuilderQueueManagerCA.ExpYardP1.cs): whether the pre-step wants a start, the A2 "truly unsafe" test and the refinery's ETA. No world, no RNG.
	/// A1: the refinery skips every bot-side gate (cash, economy interval, power-first, failed set, rescue exclusion, shared-queue yield, adequacy, latch,
	/// one start per category, the old unsafe-field hold). What stays: producibility, the engine's own queue admission (BuildLimit) and the placement ladder.
	/// A2: the only bot-side hold is a TRULY unsafe site: (1) observed enemy strength near the site (2) beats the site's defending strength by the engage margin
	/// (3) and arrives before the refinery would complete. Any missing input (no provider, no ETA) means the threat is not proven: no hold.
	/// </summary>
	public static class ExpYardP1RefineryCA
	{
		/// <summary>The engage margin when no IBotFightThresholds provider answers (the squad manager's own default, SquadManagerBotModuleCA.Info.EngageMarginPct).</summary>
		public const int EngageMarginFallbackPct = 150;

		/// <summary>Below this observed enemy value (credits) nothing counts as a threat: a lone scout or one infantry unit never holds the refinery (A2).
		/// A constant, not a learned knob (reported to the Leader).</summary>
		public const int MinThreatValue = 500;

		/// <summary>The per-site strength scans (the circle scan and the queued-defence walk) are reused for this many ticks; the verdict itself is re-taken every sweep.</summary>
		public const int SiteScanCacheTicks = 25;

		/// <summary>A start that did not show up in the queue (order dropped or refused by the engine) is not repeated for this many ticks: the
		/// ordinary path runs meanwhile, so a refused order can never hold the queue every sweep. Also covers the order latency (no double start).</summary>
		public const int RestartGuardTicks = 100;

		public enum Step { Pass, Hold, Start }

		/// <summary>The pre-step's own conditions (A1). Cash is deliberately not an input.</summary>
		public readonly record struct Want(bool Armed, bool HandoffWanted, bool RefineryQueued, bool PrebuiltElsewhere, bool RestartGuarded, bool Producible, bool EngineAdmits);

		/// <summary>True when the yard's P1 refinery should start now unless the site is truly unsafe.</summary>
		public static bool Wants(in Want w) =>
			w.Armed && w.HandoffWanted && !w.RefineryQueued && !w.PrebuiltElsewhere && !w.RestartGuarded && w.Producible && w.EngineAdmits;

		/// <summary>The pre-step's step: Pass = the ordinary path runs unchanged; Hold = A2 truly unsafe (nothing is cancelled, re-checked next sweep);
		/// Start = the refinery is started and takes this sweep's start on the queue.</summary>
		public static Step Decide(in Want w, in Verdict v) => !Wants(w) ? Step.Pass : v.Hold ? Step.Hold : Step.Start;

		/// <summary>The shared-queue rule (Leader ruling 3): the P1 start consumes the sweep's start, so nothing else (the home-yard pick) starts on that queue this sweep.</summary>
		public static bool OtherStartAllowed(Step s) => s != Step.Start;

		/// <summary>
		/// The refinery's completion ETA in ticks: the queue's build time, or, at low cash (the engine pays as it goes), the time the measured income needs to
		/// cover the part of the cost the bank does not hold, whichever is longer. No income measured = the build time (an unknown never lengthens the ETA).
		/// </summary>
		public static int RefineryEtaTicks(int buildTicks, int cost, int bank, int incomePerTick)
		{
			var build = Math.Max(0, buildTicks);
			var shortfall = (long)Math.Max(0, cost) - Math.Max(0, bank);
			if (shortfall <= 0 || incomePerTick <= 0)
				return build;

			var cover = (shortfall + incomePerTick - 1) / incomePerTick;
			return (int)Math.Min(int.MaxValue, Math.Max(build, cover));
		}

		/// <summary>The ticks left of a prediction made at <paramref name="predictedAtTick"/> with <paramref name="etaTicks"/> then.</summary>
		public static int RemainingEta(int etaTicks, int predictedAtTick, int now) =>
			(int)Math.Max(0L, (long)etaTicks - Math.Max(0L, (long)now - predictedAtTick));

		/// <summary>
		/// The predicted enemy groups heading for the site (target within <paramref name="radiusSq"/>): the value of those arriving no later than
		/// <paramref name="buildEta"/>, and the earliest arrival of any of them (-1 = no prediction near the site).
		/// </summary>
		public static (int Value, int Eta) FoldPredictions(IEnumerable<(long DistSq, int RemainingEta, int Value)> predictions, long radiusSq, int buildEta)
		{
			var value = 0L;
			var eta = -1;
			if (predictions == null)
				return (0, -1);

			foreach (var p in predictions)
			{
				if (p.DistSq > radiusSq)
					continue;

				var remaining = Math.Max(0, p.RemainingEta);
				if (eta < 0 || remaining < eta)
					eta = remaining;

				if (remaining <= buildEta)
					value += Math.Max(0, p.Value);
			}

			return ((int)Math.Min(int.MaxValue, value), eta);
		}

		/// <summary>
		/// The fog-honest threat inputs of one site. ProvidersPresent = both the region-threat memory and the threat prediction are provided (a missing
		/// provider = not proven). MemoryThreat = BotRegionThreatMerge.MergedThreatAt at the site: LOGGED ONLY (c3, review X2: a remembered army has no
		/// arrival time, so it never decides a hold). VisibleEnemy = the value of the armed enemy actors the player sees within the site radius
		/// (VisibleInRadius = at least one). PredictedValue/PredictedEta = FoldPredictions.
		/// </summary>
		public readonly record struct Threat(bool ProvidersPresent, int MemoryThreat, int VisibleEnemy, bool VisibleInRadius, int PredictedValue, int PredictedEta);

		/// <summary>The A2 verdict with its row values (exp_ref_unsafe{enemy, friendly, eta, build_eta}, plus the logged-only remembered threat). Enemy = the
		/// ARRIVING strength the hold is decided on. Eta -1 = unknown.</summary>
		public readonly record struct Verdict(bool Hold, string Reason, int Enemy, int Friendly, int Eta, int BuildEta, int Memory = 0);

		/// <summary>Which side an armed actor in the site radius counts for (c3, review X3: allied defenders defend the site too).</summary>
		public enum Side { None, Friendly, Enemy }

		/// <summary>Own or allied armed actors defend the site; an enemy counts only while this player can see it (fog-honest); anything else is ignored.</summary>
		public static Side SideOf(bool own, bool allied, bool enemy, bool viewable) =>
			own || allied ? Side.Friendly : enemy && viewable ? Side.Enemy : Side.None;

		/// <summary>
		/// Defending strength of the site: own and allied armed actors in range (standing defences covering it and units; from the circle scan), plus the
		/// queued P2 defences for the site that finish before the refinery would.
		/// </summary>
		public static int Friendly(int ownInRange, int alliedInRange, int queuedDefencesFinishingFirst) =>
			(int)Math.Min(int.MaxValue, (long)Math.Max(0, ownInRange) + Math.Max(0, alliedInRange) + Math.Max(0, queuedDefencesFinishingFirst));

		/// <summary>S19-R2: how a production queue progresses its items (see the queue walk in BaseBuilderQueueManagerCA.ExpYardP1.cs).</summary>
		public enum QueueShape { Serial, Parallel, ClassicParallel }

		/// <summary>
		/// S19-R2 (Fable ef067251 N3 / F2): the predicted finish of each queued item, in queue order. Serial: the remaining times of every item ahead plus its own.
		/// Parallel (slot queues, IHasParallelQueueSlots): its own remaining time. ClassicParallel (ClassicParallelProductionQueue and, per Fable 962dfefc F2, the
		/// engine ParallelProductionQueue): its own remaining time plus that of the EARLIER items with the
		/// same name (distinct names take turns and the engine's RemainingTimeActual already scales by that sharing; copies of one name run one after another).
		/// </summary>
		public sealed class FinishWalk
		{
			/// <summary>S20-R1: a finish that cannot be predicted (never timely).</summary>
			public const long Unknown = long.MaxValue;

			readonly QueueShape shape;
			readonly Dictionary<string, long> sameAhead;
			long ahead;

			public FinishWalk(QueueShape shape)
			{
				this.shape = shape;
				sameAhead = shape == QueueShape.ClassicParallel ? new Dictionary<string, long>(StringComparer.Ordinal) : null;
			}

			public long Next(string item, int remaining) => Next(item, remaining, false);

			/// <summary>
			/// S20-R1: <paramref name="unknown"/> = this item's finish cannot be predicted (paused, waiting for placement, cash-short). It is Unknown, and so is
			/// every item that waits behind it: all later items of a serial queue, the later same-name items of a classic parallel queue; a parallel queue's other
			/// items are not affected.
			/// </summary>
			public long Next(string item, int remaining, bool unknown)
			{
				var own = (long)Math.Max(0, remaining);
				long finish;
				switch (shape)
				{
					case QueueShape.Parallel:
						finish = unknown ? Unknown : own;
						break;
					case QueueShape.ClassicParallel:
						sameAhead.TryGetValue(item, out var before);
						finish = unknown || before == Unknown ? Unknown : before + own;
						sameAhead[item] = finish;
						break;
					default:
						finish = unknown || ahead == Unknown ? Unknown : ahead + own;
						break;
				}

				// Serial: the next item waits for this one (Unknown stays Unknown).
				if (shape == QueueShape.Serial)
					ahead = finish;

				return finish;
			}
		}

		/// <summary>The enemy's arrival used by A2 and (S19-R2) by the queued-defence timing: 0 when an enemy is already inside the radius, else the predicted ETA, -1 = none.</summary>
		public static int EnemyEta(in Threat t) => t.VisibleInRadius ? 0 : t.PredictedEta >= 0 ? t.PredictedEta : -1;

		/// <summary>
		/// A2: hold only when all three hold, all on the ARRIVING strength (c3, review X2): (1) enemy = what is seen inside the site radius plus what is
		/// predicted to arrive no later than the refinery completes, at least MinThreatValue; (2) enemy x 100 &gt; friendly x engage margin; (3) it arrives
		/// no later than the refinery completes (seen in the radius = now; else the earliest prediction; neither = unknown = not proven). The remembered
		/// region threat is carried in the verdict for the row only.
		/// </summary>
		public static Verdict TrulyUnsafe(in Threat t, int friendly, int engageMarginPct, int buildEta)
		{
			friendly = Math.Max(0, friendly);
			buildEta = Math.Max(0, buildEta);
			var arriving = (long)Math.Max(0, t.VisibleEnemy) + Math.Max(0, t.PredictedValue);
			var enemy = (int)Math.Min(int.MaxValue, arriving);
			var memory = Math.Max(0, t.MemoryThreat);
			var eta = EnemyEta(t);

			if (!t.ProvidersPresent)
				return new Verdict(false, "no_provider", enemy, friendly, eta, buildEta, memory);

			if (enemy < MinThreatValue)
				return new Verdict(false, "weak", enemy, friendly, eta, buildEta, memory);

			if ((long)enemy * 100 <= (long)friendly * Math.Max(0, engageMarginPct))
				return new Verdict(false, "defended", enemy, friendly, eta, buildEta, memory);

			if (eta < 0)
				return new Verdict(false, "no_eta", enemy, friendly, eta, buildEta, memory);

			if (eta > buildEta)
				return new Verdict(false, "arrives_late", enemy, friendly, eta, buildEta, memory);

			return new Verdict(true, "truly_unsafe", enemy, friendly, eta, buildEta, memory);
		}

		/// <summary>
		/// EXP-FOLLOWUP-01 (c2): the fraction roll (staged S10 cap and the classic roll) goes through the same hold as S2/S7. A rolled refinery on a queue whose
		/// served yard is under the A2 hold this sweep, or whose P1 start is still in flight (not in the queue yet), is skipped. Off, or not a refinery = no change.
		/// </summary>
		public static bool RollHolds(bool armed, bool isRefinery, bool yardWanted, bool heldNow, bool startInFlight) =>
			armed && isRefinery && yardWanted && (heldNow || startInFlight);

		/// <summary>A verdict that never holds, for the paths that do not run the test.</summary>
		public static Verdict NoHold => new(false, "not_tested", 0, 0, -1, 0);
	}
}
