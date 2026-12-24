#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// SIG-RAID-01 (DEV only: this file does not exist in an official build). One seat's raid samples of one game, kept in memory, and the nine raid.* signals they give at game end.
	/// It takes the SAME samples the emitter writes as raid_harv_signal rows (one note next to each row), applies the counting rules of tools/ai/extract_raid_harv_signals.py
	/// (an ineligible refresh, a raid that did not kill, an exhausted recon that was not seen far and an incident with no outcome are not samples) and asks the nine functions of
	/// <see cref="RaidHarvSignals"/>. The signal is that error / <see cref="RaidHarvKeys.ErrorClipPermille"/>, in [-1, 1]; no sample = null. No step, no aggregate, no snapshot read:
	/// the shared fitter owns those, and it skips these keys while their registry state is frozen.
	/// The knobs are rule knobs of the L1 kit (<see cref="LearnSignalSet.DeclareRule"/>); every sample also notes one raise or one lower on its knob, so the exposure record's
	/// events are observation counts: raise + lower = the number of counted samples. A sample inside a neutral band (no direction) is noted on the raise side by convention;
	/// readers use the sum of the pair as the sample size, never its sides as a second signal.
	/// </summary>
	internal sealed class RaidHarvTally
	{
		/// <summary>The most samples one key keeps per game (a memory budget; later samples are dropped and counted).</summary>
		public const int MaxSamples = 4096;

		readonly LearnKnob[] knobs = new LearnKnob[RaidHarvKeys.All.Count];
		readonly List<int> reacquireTicks = new();
		readonly List<int> reacquireCells = new();
		readonly List<int> drifts = new();
		readonly List<RaidResult> results = new();
		readonly List<RetreatOutcome> retreats = new();
		readonly List<int> spans = new();
		readonly List<DecayOutcome> decays = new();
		readonly List<bool> legs = new();
		readonly List<bool> defenders = new();
		int lostExhausted, lostCurrent, radiusFar, radiusCurrent, windowCurrent;

		/// <summary>Samples refused by <see cref="MaxSamples"/>.</summary>
		public int Dropped { get; private set; }

		/// <summary>Declares the nine knobs, in <see cref="RaidKey"/> order. <paramref name="armed"/> is asked once, at collect.</summary>
		public RaidHarvTally(LearnSignalSet set, Func<bool> armed)
		{
			foreach (var spec in RaidHarvKeys.All)
			{
				var key = spec.Key;
				knobs[(int)key] = set.DeclareRule(spec.Id, armed, _ => Value(key));
			}
		}

		bool Room(int count)
		{
			if (count < MaxSamples)
				return true;

			Dropped++;
			return false;
		}

		// Exactly one note per counted sample. No direction (a neutral band, exactly on target) = the raise side, by convention: the pair's sum is the sample size.
		void Vote(RaidKey key, long direction)
		{
			if (direction < 0)
				knobs[(int)key].Lower();
			else
				knobs[(int)key].Raise();
		}

		// The value in force of a median key: the earliest counted sample's, as the extractor reads it.
		static void First(ref int kept, int current)
		{
			if (kept <= 0)
				kept = current;
		}

		public void LostReacquired(int ticks, int current)
		{
			if (!Room(reacquireTicks.Count))
				return;

			First(ref lostCurrent, current);
			reacquireTicks.Add(ticks);
			Vote(RaidKey.LostRecon, ticks * 5L / 4 - current);
		}

		public void LostExhausted(int current)
		{
			if (!Room(lostExhausted))
				return;

			First(ref lostCurrent, current);
			lostExhausted++;
			Vote(RaidKey.LostRecon, -1);
		}

		/// <summary>The caller has already tested the phase (Travel or Strike); the other three eligibility tests are here.</summary>
		public void MoveRefresh(int driftCells, bool visiblePrev, bool visibleNow, int sinceChange)
		{
			if (!visiblePrev || !visibleNow || sinceChange < RaidHarvSignals.RefreshSettleTicks || !Room(drifts.Count))
				return;

			drifts.Add(driftCells);
			Vote(RaidKey.MoveRefresh, driftCells >= RaidHarvSignals.LateDriftCells ? -1 : driftCells <= RaidHarvSignals.WastedDriftCells ? 1 : 0);
		}

		public void ReqMargin(bool killed, int lossPermille)
		{
			if (!killed || !Room(results.Count))
				return;

			results.Add(new RaidResult(true, lossPermille));
			Vote(RaidKey.ReqMargin, lossPermille > 600 ? 1 : lossPermille < 300 ? -1 : 0);
		}

		public void RadiusReacquired(int distanceCells, int current)
		{
			if (!Room(reacquireCells.Count))
				return;

			First(ref radiusCurrent, current);
			reacquireCells.Add(distanceCells);
			Vote(RaidKey.ReconRadius, distanceCells * 5L / 4 - current);
		}

		public void RadiusExhausted(bool farSeen, int current)
		{
			if (!farSeen || !Room(radiusFar))
				return;

			First(ref radiusCurrent, current);
			radiusFar++;
			Vote(RaidKey.ReconRadius, 1);
		}

		public void IncidentLoss(RetreatOutcome outcome)
		{
			if ((!outcome.LostHalfWithin600 && !outcome.RestrikeClean) || !Room(retreats.Count))
				return;

			retreats.Add(outcome);
			Vote(RaidKey.IncidentLoss, outcome.LostHalfWithin600 ? -1 : 1);
		}

		public void IncidentWindow(int spanTicks, int current)
		{
			if (!Room(spans.Count))
				return;

			First(ref windowCurrent, current);
			spans.Add(spanTicks);
			Vote(RaidKey.IncidentWindow, spanTicks * 3L / 2 - current);
		}

		public void IncidentDecay(DecayOutcome outcome)
		{
			if ((!outcome.ReincidentWithin1500 && !outcome.PassedCleanBeforeDecay) || !Room(decays.Count))
				return;

			decays.Add(outcome);
			Vote(RaidKey.IncidentDecay, outcome.ReincidentWithin1500 ? 1 : -1);
		}

		public void WaypointLeg(bool leftLane)
		{
			if (!Room(legs.Count))
				return;

			legs.Add(leftLane);
			Vote(RaidKey.WaypointSpacing, leftLane ? -1 : 1);
		}

		public void DefenceRadius(bool outsideDefenderTookPart)
		{
			if (!Room(defenders.Count))
				return;

			defenders.Add(outsideDefenderTookPart);
			Vote(RaidKey.DefenceRadius, outsideDefenderTookPart ? 1 : -1);
		}

		/// <summary>The game's reading of one key so far, by the shared signal functions.</summary>
		public RaidSignal Signal(RaidKey key) => key switch
		{
			RaidKey.LostRecon => RaidHarvSignals.LostRecon(lostCurrent, reacquireTicks, lostExhausted),
			RaidKey.MoveRefresh => RaidHarvSignals.MoveRefresh(drifts),
			RaidKey.ReqMargin => RaidHarvSignals.ReqMargin(results),
			RaidKey.ReconRadius => RaidHarvSignals.ReconRadius(radiusCurrent, reacquireCells, radiusFar),
			RaidKey.IncidentLoss => RaidHarvSignals.IncidentLoss(retreats),
			RaidKey.IncidentWindow => RaidHarvSignals.IncidentWindow(windowCurrent, spans),
			RaidKey.IncidentDecay => RaidHarvSignals.IncidentDecay(decays),
			RaidKey.WaypointSpacing => RaidHarvSignals.WaypointSpacing(legs),
			RaidKey.DefenceRadius => RaidHarvSignals.DefenceRadius(defenders),
			_ => RaidSignal.None,
		};

		/// <summary>The fitter signal of one key: the error over the clip, in [-1, 1]; null = no sample (the estimate is kept).</summary>
		public double? Value(RaidKey key)
		{
			var signal = Signal(key);
			if (!signal.HasSample)
				return null;

			return signal.ErrorPermille / (double)RaidHarvKeys.ErrorClipPermille;
		}
	}
}
#endif
