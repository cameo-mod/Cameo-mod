#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Diagnostics;
#if CAMEO_DEV_LOGGING
using System.Linq;
#endif
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>RAID-GATE-COUNT-01: the places where a harvester raid stops or passes. The order is the order of the keys in the DEV row.</summary>
	internal enum HarvRaidGate
	{
		SmallHeld, HarassPick, HvRollPass, HvRollMiss,
		Enter, Throttled, WrongTypeOrState, PressureOrHunting, Recall, AllIn,
		NoProvider, NoneKnown, KnownNoCandidate, Candidate,
		Deferred, NoMovers, RouteHold, RouteReady, Hold, Propose, Solo, Join
	}

	// RAID-GATE-COUNT-01: why the harvester raid stops before a pick (RAID_NEVER_STARTS_01). DEV only and log only: the counting methods are compiled away in
	// the release build (Conditional), nothing the bot reads is written, and with the row off nothing is counted.
	public partial class SquadManagerBotModuleCA
	{
#if CAMEO_DEV_LOGGING
		static readonly string[] HarvRaidGateKeys =
		{
			"small_held", "harass_pick", "hv_roll_pass", "hv_roll_miss",
			"enter", "throttled", "wrong_type_or_state", "pressure_or_hunting", "recall", "all_in",
			"no_provider", "none_known", "known_no_candidate", "candidate",
			"deferred", "no_movers", "route_hold", "route_ready", "hold", "propose", "solo", "join"
		};

		/// <summary>Ticks between two rows of one seat. The values are totals since the game started; a row is written only after a change.</summary>
		const int HarvRaidGateRowTicks = 1500;

		readonly int[] harvRaidGateCounts = new int[HarvRaidGateKeys.Length];
		int harvRaidGateRowTick;
		bool harvRaidGateChanged;

		/// <summary>Set by the candidate pass of the current pick: it saw at least one enemy harvester or refinery record.</summary>
		bool harvRaidGateKnown;
#endif

		[Conditional("CAMEO_DEV_LOGGING")]
		internal void HarvRaidGateCount(HarvRaidGate gate, bool when = true)
		{
#if CAMEO_DEV_LOGGING
			if (!when || !DecisionLogOn || !RaidHarvOn)
				return;

			harvRaidGateCounts[(int)gate]++;
			harvRaidGateChanged = true;
#endif
		}

		/// <summary>One call per pick attempt, before the gate: names the first part of the gate that will turn it away (none = it passes).</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void HarvRaidGateEntry(SquadCA squad, int now)
		{
#if CAMEO_DEV_LOGGING
			harvRaidGateKnown = false;
			if (!DecisionLogOn || !RaidHarvOn)
				return;

			HarvRaidGateCount(HarvRaidGate.Enter);
			if (now < raidNextEvalTick)
				HarvRaidGateCount(HarvRaidGate.Throttled);
			else if (!squad.IsValid || squad.Type is not (SquadCAType.Guerrilla or SquadCAType.Harass) || squad.M13Response
				|| squad.FuzzyStateMachine?.CurrentState is not (HarasserUnitsIdleStateCA or GroundUnitsIdleStateCA))
				HarvRaidGateCount(HarvRaidGate.WrongTypeOrState);
			else if (squad.PressureHeld || squad.IsHunting)
				HarvRaidGateCount(HarvRaidGate.PressureOrHunting);
			else if (TeamLeadRaiderRecallOn)
				HarvRaidGateCount(HarvRaidGate.Recall);
			else if (TeamLeadAllInOrderOpen)
				HarvRaidGateCount(HarvRaidGate.AllIn);
			else
				BluffReady(now);
#endif
		}

		/// <summary>Called by the candidate pass for each harvester or refinery record it reads, so no second walk of the records is needed.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void HarvRaidGateRecord()
		{
#if CAMEO_DEV_LOGGING
			harvRaidGateKnown = true;
#endif
		}

		/// <summary>
		/// After the candidate search. Without one, on the visible-pick path: no provider can answer (unknown), or no record, or records but none was taken
		/// (not visible, gone, other owner or other type: not told apart).
		/// </summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void HarvRaidGateSeen(bool found, bool sharedTier)
		{
#if CAMEO_DEV_LOGGING
			if (!DecisionLogOn || !RaidHarvOn)
				return;

			if (found)
				HarvRaidGateCount(HarvRaidGate.Candidate);
			else if (!sharedTier)
			{
				if (!raidObservedProviders.Any(p => p != null && p.IsTraitEnabled()))
					HarvRaidGateCount(HarvRaidGate.NoProvider);
				else
					HarvRaidGateCount(harvRaidGateKnown ? HarvRaidGate.KnownNoCandidate : HarvRaidGate.NoneKnown);
			}
#endif
		}

		[Conditional("CAMEO_DEV_LOGGING")]
		void HarvRaidGateDecision(RaidLaunch decision)
		{
#if CAMEO_DEV_LOGGING
			HarvRaidGateCount(decision switch
			{
				RaidLaunch.Solo => HarvRaidGate.Solo,
				RaidLaunch.Join => HarvRaidGate.Join,
				RaidLaunch.Propose => HarvRaidGate.Propose,
				_ => HarvRaidGate.Hold
			});
#endif
		}

		/// <summary>Called with the state record (every 300 ticks); writes the totals at most every <c>HarvRaidGateRowTicks</c>, and only after a change.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void DescribeHarvRaidGate(IBotDecisionSink sink, int tick)
		{
#if CAMEO_DEV_LOGGING
			if (!harvRaidGateChanged || tick < harvRaidGateRowTick)
				return;

			harvRaidGateRowTick = tick + HarvRaidGateRowTicks;
			harvRaidGateChanged = false;
			var line = BotDecisionLine.Begin("decision", tick, ModuleId).Int("seat", DecisionSeat).Str("topic", "raid_harv_gate");
			for (var i = 0; i < HarvRaidGateKeys.Length; i++)
				line.Int(HarvRaidGateKeys[i], harvRaidGateCounts[i]);

			HarvRaidWhyFields(line); // RAID-HARV-WHY-01: the reasons behind route_hold and known_no_candidate

			sink.Commit(line);
#endif
		}
	}
}
