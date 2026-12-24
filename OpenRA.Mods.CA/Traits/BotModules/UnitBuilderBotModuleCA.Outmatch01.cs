#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// OUTMATCH-01 stage 1 (row outmatch_01, FIX_PLAN_20261209B F2 part 2). Owner: Fable. The pure rules are OutmatchCA.
	// OUTMATCH uses the published fog estimate when armed, otherwise the observed counter memory.
	// Nothing is read from an enemy actor. One own-army scan per OutmatchScanTicks.
	public partial class UnitBuilderBotModuleCA
	{
		const int OutmatchScanTicks = 50;

		AblationLatch ablateOutmatch;
		IBotLearnedKnobs outmatchKnobs;
		bool outmatchKnobsResolved;
		int outmatchScanTick = int.MinValue;
		long outmatchDeficit;
		int outmatchBoost;
		long outmatchOwn; // the own fighting value and the living team seats of the last scan (MCV-ONLY-FACTORY-01 reads them)
		int outmatchSeats = 1;
		AblationLatch ablateEstimateOutmatch;
		IBotEnemyStrengthEstimate[] outmatchEstimates;
#if CAMEO_DEV_LOGGING
		bool outmatchLogged;
		bool compareHeld, decisionHeld;
		int lastNewBoost, maxNewBoostStep;
		bool compared, lastOld, lastNew, lastLive;
		int compareStart, lastCompare, oldChanges, newChanges;
#endif

		bool OutmatchOn => switchesActive && Info.Outmatch && UnitRollOn && !ablateOutmatch.Off(player, AblationIds.Outmatch01);

		/// <summary>The counter profile's strength of the unit roll, raised while this seat is behind its outmatch target. Row off = the strength as is.</summary>
		int OutmatchCounterStrength(int strength)
		{
			if (strength <= 0 || !OutmatchOn)
				return strength;

			OutmatchRefresh();
			return OutmatchCA.CounterStrength(strength, outmatchBoost,
				RefineryLearn.Resolve(outmatchKnobs, OutmatchCA.CounterGainKnob, Math.Clamp(Info.OutmatchCounterGainPct, OutmatchCA.MinCounterGain, OutmatchCA.MaxCounterGain),
					OutmatchCA.MinCounterGain, OutmatchCA.MaxCounterGain));
		}

		/// <summary>Cash the base builder keeps for units before an S9/S10 building while this seat is behind its outmatch target. 0 with the row off.</summary>
		internal int OutmatchExtraReserve()
		{
			if (!OutmatchOn)
				return 0;

			OutmatchRefresh();
			return OutmatchCA.ExtraReserve(outmatchDeficit, outmatchBoost);
		}

		internal static (long Value, bool Live) SelectOutmatch(bool enabled, long smoothed, long? estimate)
		{
			// Limit only the estimate path. Target multiplies by at most 1.5 x 1600,
			// and Boost multiplies that target by at most 1000 after its division.
			return enabled && estimate.HasValue
				? (Math.Clamp(estimate.Value, 0L, long.MaxValue / 2400), true)
				: (smoothed, false);
		}

		void OutmatchRefresh()
		{
			var now = world.WorldTick;
			if (now - (long)outmatchScanTick < OutmatchScanTicks)
				return;

			outmatchScanTick = now;
			if (!outmatchKnobsResolved)
			{
				outmatchKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				outmatchEstimates = player.PlayerActor.TraitsImplementing<IBotEnemyStrengthEstimate>().ToArray();
				outmatchKnobsResolved = true;
			}

			long seen = 0;
			foreach (var kv in counters.ObservedEnemyValue)
				seen += Math.Max(0, kv.Value);

			long own = 0;
			foreach (var a in world.ActorsHavingTrait<AttackBase>())
				if (a.Owner == player && !a.IsDead && a.IsInWorld && !a.Info.HasTraitInfo<BuildingInfo>() && !a.Info.HasTraitInfo<HarvesterInfo>())
					own += a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

			var seats = 0;
			foreach (var p in world.Players)
				if (!p.NonCombatant && p.WinState != WinState.Lost && (p == player || player.IsAlliedWith(p)))
					seats++;

			outmatchOwn = own;
			outmatchSeats = seats;
			var expect = RefineryLearn.Resolve(outmatchKnobs, OutmatchCA.ExpectKnob, Math.Clamp(Info.OutmatchExpectPermille, OutmatchCA.MinExpect, OutmatchCA.MaxExpect),
				OutmatchCA.MinExpect, OutmatchCA.MaxExpect);
			var boostK = RefineryLearn.Resolve(outmatchKnobs, OutmatchCA.BoostKKnob, Math.Clamp(Info.OutmatchBoostKPermille, OutmatchCA.MinBoostK, OutmatchCA.MaxBoostK),
				OutmatchCA.MinBoostK, OutmatchCA.MaxBoostK);
			var outmatch = OutmatchCA.Permille(botLimits != null ? botLimits.Info.ArmyShareTargetPermille : -1);
			var smoothed = seen;
			IBotEnemyStrengthEstimate provider = null;
			foreach (var candidate in outmatchEstimates)
				if (candidate.Armed && candidate.Current != null)
				{
					provider = candidate;
					break;
				}

			var estimate = provider?.EnemyArmyTotal;
			var input = SelectOutmatch(Info.EnemyEstimateOutmatch && !ablateEstimateOutmatch.Off(player, AblationIds.EnemyEstimateOutmatch), smoothed, estimate);
			seen = input.Value;
			var target = OutmatchCA.Target(seen, expect, outmatch, seats);
			outmatchDeficit = OutmatchCA.Deficit(target, own);
			outmatchBoost = OutmatchCA.Boost(outmatchDeficit, own, boostK);
#if CAMEO_DEV_LOGGING
			if (estimate.HasValue)
				CompareOutmatch(now, provider, smoothed, estimate.Value, own, expect, outmatch, seats, boostK, input.Live);

			OutmatchLog(seen, own, target, outmatch, seats, smoothed, estimate, input.Live, provider);
#endif
		}

#if CAMEO_DEV_LOGGING
		void CompareOutmatch(int now, IBotEnemyStrengthEstimate provider, long oldValue, long newValue, long own, int expect, int ratio, int seats, int boostK, bool live)
		{
			var oldDeficit = OutmatchCA.Deficit(OutmatchCA.Target(oldValue, expect, ratio, seats), own);
			var newDeficit = OutmatchCA.Deficit(OutmatchCA.Target(SelectOutmatch(true, oldValue, newValue).Value, expect, ratio, seats), own);
			var oldBoost = OutmatchCA.Boost(oldDeficit, own, boostK);
			var newBoost = OutmatchCA.Boost(newDeficit, own, boostK);
			if (compared)
				maxNewBoostStep = Math.Max(maxNewBoostStep, Math.Abs(newBoost - lastNewBoost));
			lastNewBoost = newBoost;

			var before = oldDeficit > 0;
			var after = newDeficit > 0;
			var regular = !compared || now - lastCompare >= 750;
			var changed = !compared || before != lastOld || after != lastNew || live != lastLive;
			if (!compared)
				compareStart = lastCompare = now;
			else
			{
				if (before != lastOld)
					oldChanges++;
				if (after != lastNew)
					newChanges++;
			}

			compared = true;
			lastOld = before;
			lastNew = after;
			lastLive = live;
			if (!regular && !changed && !compareHeld)
				return;

			if (regular)
				lastCompare = now;

			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			if (!provider.TryEstimateRow(now, regular, ref compareHeld, out var capped))
				return;

			var ticks = Math.Max(1, now - compareStart);
			sink.Commit(BotDecisionLine.Begin("decision", now, "unit_builder")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("topic", "estimate_compare")
				.Str("reader", "outmatch")
				.Str("reason", regular ? "sample" : "change")
				.Int("frame_tick", provider.Tick)
				.Int("rows_capped", capped)
				.Int("outmatch.old_boost", oldBoost)
				.Int("outmatch.new_boost", newBoost)
				.Int("outmatch.new_boost_step_max", maxNewBoostStep)
				.Long("outmatch.old", oldValue)
				.Long("outmatch.new", newValue)
				.Int("outmatch.old_behind", before ? 1 : 0)
				.Int("outmatch.new_behind", after ? 1 : 0)
				.Int("outmatch.flip", before != after ? 1 : 0)
				.Int("outmatch.live", live ? 1 : 0)
				.Long("outmatch.old_flips_per_10k", oldChanges * 10000L / ticks)
				.Long("outmatch.new_flips_per_10k", newChanges * 10000L / ticks));
		}

		// Decision log, change-only (behind / not behind): the USER can see when and why the bot leans to units and counters. Observation only.
		void OutmatchLog(long seen, long own, long target, int outmatch, int seats, long smoothed, long? estimate, bool live, IBotEnemyStrengthEstimate provider)
		{
			var behind = outmatchDeficit > 0;
			if (behind == outmatchLogged)
				return;

			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			var capped = 0;
			if (provider != null && !provider.TryEstimateRow(world.WorldTick, false, ref decisionHeld, out capped))
				return;

			outmatchLogged = behind;
			sink.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "unit_builder")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("topic", "outmatch")
				.Int("rows_capped", capped)
				.Str("reason", behind ? "behind_target" : "target_met")
				.Long("enemy_estimate", estimate ?? -1)
				.Long("enemy_smoothed", smoothed)
				.Str("source", live ? "estimate" : "smoothed")
				.Int("enemy_seen", (int)Math.Min(int.MaxValue, seen))
				.Int("own_army", (int)Math.Min(int.MaxValue, own))
				.Int("target", (int)Math.Min(int.MaxValue, target))
				.Int("deficit", (int)Math.Min(int.MaxValue, outmatchDeficit))
				.Int("boost_permille", outmatchBoost)
				.Int("outmatch_permille", outmatch)
				.Int("team_seats", seats));
		}
#endif
	}
}
