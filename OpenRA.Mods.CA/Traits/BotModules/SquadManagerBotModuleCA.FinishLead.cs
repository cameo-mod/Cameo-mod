#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("FINISH-LEAD-01: while the team's army is far above the enemy army and defence it has seen, the leader drops four waits between waves:",
			"the pincer turn at the push, the gather minimum of a full wave, the barrier wait of a lone bot seat, the pause after an order that got no squad.",
			"WAVE-MIN, the push bar and the engage line stay. Default off; ablation row finish_lead_01.")]
		public readonly bool FinishLead = false;

		[Desc("FINISH-LEAD-01: own team army as a percentage of the seen enemy army plus defence from which the lead holds. Prior of the learned value finish.lead_ratio_pct (150-800).")]
		public readonly int FinishLeadRatioPercent = 300;
	}

	// FINISH-LEAD-01 (Orchestrator 12-22, FINISH_LEAD_01_FINDINGS ae70b146 steps 1-3). Fog-honest: the lead is read from the ahead scan that exists
	// (the master module's army snapshot and its observed enemy facts); nothing of an enemy is read here. Leader paths only.
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateFinishLead;
		IBotLearnedKnobs finishLeadKnobs;
		bool finishLeadKnobsLooked;
		int finishLeadRowSeq = -1;
		int finishLeadRowMask;

		bool FinishLeadOn => Info.FinishLead && !ablateFinishLead.Off(Player, AblationIds.FinishLead01);

		int FinishLeadRatio()
		{
			if (!finishLeadKnobsLooked)
			{
				finishLeadKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				finishLeadKnobsLooked = true;
			}

			return RefineryLearn.Resolve(finishLeadKnobs, FinishLeadCA.RatioKnob, Info.FinishLeadRatioPercent, FinishLeadCA.MinRatio, FinishLeadCA.MaxRatio);
		}

		// The scan is the throttled one of the ahead triggers (ArmyAheadScanTicks), so this costs a few compares between scans.
		bool FinishLeadHolds(int now)
		{
			if (!FinishLeadOn || now < Info.ArmyAheadStartTick)
				return false;

			AheadScan(now);
			var v = aheadView;
			return FinishLeadCA.Holds(v.Scanned, v.ArmyKnown, v.FactsKnown, v.OwnArmy, v.EnemyArmy, v.EnemyDefence, FinishLeadRatio()) && !AheadBehind(v, Info.ArmyAheadResumePercent);
		}

		/// <summary>
		/// True = the lead holds for this order and the wait named by <paramref name="what"/> (a FinishLeadCA bit) is dropped. No lead while the team is behind or loses the exchange (AheadBehind).
		/// One row finish_lead per order and wait.
		/// </summary>
		bool FinishLeadDrops(TeamLeadOrder order, int now, int what, string name)
		{
			if (!FinishLeadHolds(now))
				return false;

			if (finishLeadRowSeq != order.Seq)
			{
				finishLeadRowSeq = order.Seq;
				finishLeadRowMask = 0;
			}

			if ((finishLeadRowMask & what) == 0)
			{
				finishLeadRowMask |= what;
				var v = aheadView;
				DiagnosticTeamEvent("finish_lead", "seq=" + order.Seq + " what=" + name + " own=" + v.OwnArmy + " enemy=" + v.EnemyArmy + " defence=" + v.EnemyDefence
					+ " pct=" + FinishLeadRatio() + " age=" + (now - order.IssueTick));
			}

			return true;
		}

		/// <summary>The gather minimum of the push test. The lead is only asked while the minimum still holds the order back and the arrived blob is a full wave.</summary>
		int FinishLeadGatherMin(TeamLeadOrder order, int now)
		{
			var min = Info.TeamLeadGatherMinTicks;
			if (now - order.IssueTick >= min)
				return min;

			var (units, value) = order.ArrivedTotals();
			return FinishLeadCA.GatherMinTicks(ArmyWaveMinGroup(units, value) && FinishLeadDrops(order, now, FinishLeadCA.GatherMin, "gather_min"), min);
		}
	}
}
