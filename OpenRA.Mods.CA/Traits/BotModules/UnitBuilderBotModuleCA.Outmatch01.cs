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
	// Enemy input = the counter memory of this module (the OBSERVED enemy army, fed only by IBotEnemyCompositionProvider's fog memory while the unit roll is on).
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
		bool outmatchLogged;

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

		void OutmatchRefresh()
		{
			var now = world.WorldTick;
			if (now - (long)outmatchScanTick < OutmatchScanTicks)
				return;

			outmatchScanTick = now;
			if (!outmatchKnobsResolved)
			{
				outmatchKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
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

			var expect = RefineryLearn.Resolve(outmatchKnobs, OutmatchCA.ExpectKnob, Math.Clamp(Info.OutmatchExpectPermille, OutmatchCA.MinExpect, OutmatchCA.MaxExpect),
				OutmatchCA.MinExpect, OutmatchCA.MaxExpect);
			var boostK = RefineryLearn.Resolve(outmatchKnobs, OutmatchCA.BoostKKnob, Math.Clamp(Info.OutmatchBoostKPermille, OutmatchCA.MinBoostK, OutmatchCA.MaxBoostK),
				OutmatchCA.MinBoostK, OutmatchCA.MaxBoostK);
			var outmatch = OutmatchCA.Permille(botLimits != null ? botLimits.Info.ArmyShareTargetPermille : -1);
			var target = OutmatchCA.Target(seen, expect, outmatch, seats);
			outmatchDeficit = OutmatchCA.Deficit(target, own);
			outmatchBoost = OutmatchCA.Boost(outmatchDeficit, own, boostK);
			OutmatchLog(seen, own, target, outmatch, seats);
		}

		// Decision log, change-only (behind / not behind): the USER can see when and why the bot leans to units and counters. Observation only.
		void OutmatchLog(long seen, long own, long target, int outmatch, int seats)
		{
			var behind = outmatchDeficit > 0;
			if (behind == outmatchLogged)
				return;

			outmatchLogged = behind;
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			sink.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "unit_builder")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("topic", "outmatch")
				.Str("reason", behind ? "behind_target" : "target_met")
				.Int("enemy_seen", (int)Math.Min(int.MaxValue, seen))
				.Int("own_army", (int)Math.Min(int.MaxValue, own))
				.Int("target", (int)Math.Min(int.MaxValue, target))
				.Int("deficit", (int)Math.Min(int.MaxValue, outmatchDeficit))
				.Int("boost_permille", outmatchBoost)
				.Int("outmatch_permille", outmatch)
				.Int("team_seats", seats));
		}
	}
}
