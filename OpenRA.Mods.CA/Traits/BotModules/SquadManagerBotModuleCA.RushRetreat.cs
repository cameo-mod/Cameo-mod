// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// RUSH_RETREAT_01 (USER 12-23: a clearly losing attack retreats early and regroups, infantry rushes too; rank 602). Owner: Fable.
	// Cause (RUSH_RETREAT_CAUSE_01_SOL_01): GuerrillaUnitsHitState never asked the losing test, so an infantry rush in contact fought to the last unit.
	// The rule is the attack state's own line (ShouldFlee, then the aggression hold, then the breaker deferral, then the Flee state): no second
	// predictor, no new threshold. Only the infantry rush squad asks; every other Guerrilla, Harass and stealth squad keeps its own withdrawal rules.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("RUSH_RETREAT_01 (release switch; the DEV row is rush_retreat_01). On: the infantry rush squad asks the attack state's losing test " +
			"in contact, before a new attack order, and enters the existing Flee state (retreat or rally) when it loses. Off: it fights on as before.")]
		public readonly bool RushRetreat = false;
	}

	public static partial class AblationIds
	{
		public const string RushRetreat01 = "rush_retreat_01";
	}

	/// <summary>The pure part of RUSH_RETREAT_01: the leave decision from the three existing answers, and the DEV row's branch name and cap.</summary>
	public static class RushRetreatCA
	{
		/// <summary>The site name the breaker deferral and the retreat telemetry get (the attack state's is attack_should_flee).</summary>
		public const string Site = "rush_hit_should_flee";

		/// <summary>The most flee_gate rows one seat writes in a game.</summary>
		public const int RowCap = 64;

		/// <summary>The attack state's condition: the losing test said flee, and neither the aggression hold nor the breaker deferral cancels it.</summary>
		public static bool Leaves(bool losing, bool held, bool deferred) => losing && !held && !deferred;

		/// <summary>
		/// The branch that decided. asked = the strength estimate ran in this visit; predictedLoss = its answer. A losing estimate without a flee
		/// is a combat veto; no estimate and no flee means the test ended early (no enemy near the sampled unit, or an own building near it).
		/// </summary>
		public static string Branch(bool asked, bool predictedLoss, bool losing, bool held, bool deferred)
		{
			if (losing)
				return held ? "aggression_hold" : deferred ? "stalemate_defer" : "flee_entered";

			if (!asked)
				return "no_strength_check";

			return predictedLoss ? "veto_flee" : "predictor_stay";
		}

		/// <summary>A row is written on a branch change only, and never past the cap.</summary>
		public static bool RowDue(string last, string branch, int written, int cap) => written < cap && branch != last;
	}

	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateRushRetreat;

		internal bool RushRetreatOn => Info.RushRetreat && !ablateRushRetreat.Off(Player, AblationIds.RushRetreat01);

		/// <summary>True only for the live infantry rush squad while the switch is on.</summary>
		internal bool RushRetreatApplies(SquadCA squad) => RushRetreatOn && IsInfantryRushSquad(squad);

#if CAMEO_DEV_LOGGING
		// LOG ONLY: the last strength estimate of the gate's visit, taken from PredictsLoss as it runs (nothing is computed a second time).
		int rushGateTick = -1;
		double rushGateRatio;
		int rushGateThreshold;
		string rushGateLast;
		int rushGateRows;

		void RushFleeGateNote(SquadCA squad, double ratio, int threshold)
		{
			if (!RushRetreatApplies(squad))
				return;

			rushGateTick = World.WorldTick;
			rushGateRatio = ratio;
			rushGateThreshold = threshold;
		}
#endif

		/// <summary>LOG ONLY: forgets an estimate another caller made for the squad earlier in this tick, so the row reports the gate's own visit.</summary>
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		internal void RushFleeGateArm()
		{
#if CAMEO_DEV_LOGGING
			rushGateTick = -1;
#endif
		}

		/// <summary>
		/// LOG ONLY, row flee_gate: the branch that decided, the squad, its size, and the ratio and threshold the estimate already produced (-1 = it did
		/// not run). Tick and seat come with the decision line. Written on a branch change only, at most RowCap rows per seat.
		/// </summary>
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		internal void RushFleeGateRow(SquadCA squad, bool losing, bool held, bool deferred)
		{
#if CAMEO_DEV_LOGGING
			var asked = rushGateTick == World.WorldTick;
			var branch = RushRetreatCA.Branch(asked, asked && rushGateRatio * 100 < rushGateThreshold, losing, held, deferred);
			if (!RushRetreatCA.RowDue(rushGateLast, branch, rushGateRows, RushRetreatCA.RowCap))
				return;

			var line = PressureLine("flee_gate", branch, null, true);
			if (line == null)
				return;

			rushGateLast = branch;
			rushGateRows++;
			CommitPressure(line.Int("squad", Squads.IndexOf(squad)).Int("units", squad.Units.Count)
				.Int("ratio_milli", asked ? (int)Math.Min(1000000, rushGateRatio * 1000) : -1)
				.Int("threshold_pct", asked ? rushGateThreshold : -1));
#endif
		}
	}
}
