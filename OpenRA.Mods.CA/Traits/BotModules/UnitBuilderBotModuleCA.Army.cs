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
using System.Collections.Generic;
using System.Linq;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string ArmyBrainFormula = "ab_formula";
	}

	public partial class UnitBuilderBotModuleCA
	{
		const int ArmyRefreshTicks = 250;
		const int ArmyMaxAge = 8;
		AblationLatch ablateArmy;
		ArmyGainCache armyCache;
		BotFightQuote.ArmyExchange armyExchange;
		int armyRefresh = -1;
		int armyFrame = -1;
		IArmyQuoteSource armySource;
		IReadOnlyList<ActorInfo> armyPool;
		BotUnitProfile[] armyProfiles;
		int[] armyPercent;
		double[] armyGains;
		Func<int, string> armyName;
		Func<int, double> armyCompute;

		void BindArmy(Actor self)
		{
			armySource = self.TraitsImplementing<IArmyQuoteSource>().FirstOrDefault();
#if CAMEO_DEV_LOGGING
			armyLastReason = new Dictionary<string, int>(8, StringComparer.Ordinal);
#endif
			if (armySource == null)
				return;

			armyCache = new ArmyGainCache();
			armyCache.Reserve(world.Map.Rules.Actors.Count);
			armyExchange = new BotFightQuote.ArmyExchange(Math.Clamp(Info.FreeFireCapTicks, 0, 1000),
				Math.Clamp(Info.UnansweredTicks, 0, 1000));
			armyPercent = new int[BotFightQuote.ArmyExchange.TypeCap];
			armyGains = new double[armyPercent.Length];
			armyProfiles = new BotUnitProfile[armyPercent.Length];
			armyName = i => armyPool[i].Name;
			armyCompute = i => armyExchange.Gain(armyProfiles[i],
				Math.Clamp(Info.StepCost, 500, 5000), Math.Clamp(Info.StepMaxCount, 1, 20));
		}

		internal static bool ArmyEligible(bool enabled, bool roll, bool ablated, bool generic) =>
			enabled && roll && !ablated && generic;


		// Null means unavailable, preserving the original counter including its score calls.
		int[] ArmyCounters(IReadOnlyList<ActorInfo> pool)
		{
			var source = armySource;
			if (!ArmyEligible(Info.ArmyBrainFormula, UnitRollOn, ablateArmy.Off(player, AblationIds.ArmyBrainFormula),
				source == null || source.Generic))
				return null;

			var frame = source?.Armed == true ? source.Current : null;
			if (frame == null || frame.Tick != source.Tick || !source.TryArmyProjection(frame, out var input) ||
				input == null || input.Tick != frame.Tick || input.Built == null)
				return ArmyUnavailable("missing_projection");

			var now = world.WorldTick;
			if (frame.Tick < 0 || frame.Tick > now || now - frame.Tick >= ArmyRefreshTicks)
				return ArmyUnavailable("stale_projection");

			// Sample one exchange per window. An E1 pass can arrive more often than the gain refresh.
			var refresh = armyRefresh < 0 || now < armyRefresh || now - armyRefresh >= ArmyRefreshTicks || frame.Tick < armyFrame;
			var budget = ArmyGainCache.Budget(6, pool.Count, ArmyMaxAge);
			if (pool.Count > armyPercent.Length || !source.TryReserveArmyWork(now, refresh, pool.Count, budget))
			{
				ArmyCoverage("deferred", false);
				return null;
			}

			if (refresh)
			{
				if (!armyExchange.Refresh(input, frame.Tick))
					return ArmyUnavailable("typed_mismatch");

				if (armyRefresh < 0 || now < armyRefresh || frame.Tick < armyFrame ||
					now - armyRefresh > ArmyRefreshTicks * ArmyMaxAge || armyExchange.LocatedValue == 0)
					armyCache.Reset();

				var elapsed = armyRefresh < 0 ? 1 : Math.Clamp((now - armyRefresh) / ArmyRefreshTicks, 1, ArmyMaxAge);
				for (var interval = 0; interval < elapsed; interval++)
					armyCache.Advance(ArmyMaxAge);
				armyRefresh = now;

				armyFrame = frame.Tick;
			}

			var pct = armyPercent;
			Array.Fill(pct, 100, 0, pool.Count);
			if (armyExchange.LocatedValue == 0)
			{
				if (armyExchange.Unlocated > 0)
					return ArmyUnavailable("unlocated_only");

#if CAMEO_DEV_LOGGING
				if (DecisionLogOn)
					armyVerifiedEmpty++;
#endif
				ArmyCoverage("empty", false);
				return pct;
			}

			for (var i = 0; i < pool.Count; i++)
				if (!source.TryArmyProfile(pool[i], out armyProfiles[i]) || armyProfiles[i]?.Name != pool[i].Name)
				{
					ArmyCoverage("profile_not_ready", false);
					return null;
				}

			armyPool = pool;
			armyCache.Fill(pool.Count, armyName, budget, armyCompute);
			armyPool = null;

			var gains = armyGains;
			for (var i = 0; i < pool.Count; i++)
				if (!armyCache.TryGet(pool[i].Name, ArmyMaxAge, out gains[i]))
				{
					ArmyCoverage("incomplete_pool", false);
					return pct;
				}

			BotCombatPredictor.Multipliers(gains, Math.Clamp(Info.FormulaGainPercent, 0, 200), 50, 300,
				Math.Clamp(Info.FormulaBandPermille, 0, 1000), pct, pool.Count);
			ArmyCoverage("ranked", true);
			for (var i = 0; i < pool.Count; i++)
			{
				var name = pool[i].Name;
				var raw = pct[i];
				pct[i] = BotFightQuote.ProductionPercent(raw, input.Built.Contains(name));
#if CAMEO_DEV_LOGGING
				if (DecisionLogOn)
					decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, "unit_builder")
						.Str("topic", "army_gain").Int("seat", DecisionSeat).Str("unit", name)
						.Int("age", armyCache.Age(name)).Int("raw", raw).Int("applied", pct[i]));
#endif
			}

			return pct;
		}

		int[] ArmyUnavailable(string reason)
		{
			armyCache?.Reset();
			armyRefresh = armyFrame = -1;
			ArmyCoverage(reason, false);
			return null;
		}

#if CAMEO_DEV_LOGGING
		Dictionary<string, int> armyLastReason;
		long armyEligibleRolls, armyRankedRolls;
		long armyRollVisits, armyVerifiedEmpty;
		bool armyFinalWritten;

		public bool HasArmyCapture => !armyFinalWritten && (armyRollVisits > 0 || armyEligibleRolls > 0 ||
			(Info.ArmyBrainFormula && DecisionLogOn && UnitRollOn && armySource?.Generic != false &&
				!ablateArmy.Off(player, AblationIds.ArmyBrainFormula)));

		// Called once by the DEV sink before its end record, even if the module is now disabled.
		public void FinishArmyCapture(IBotDecisionSink sink, int tick)
		{
			if (!HasArmyCapture)
				return;

			armyFinalWritten = true;
			sink.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Str("topic", "army_visits").Int("seat", DecisionSeat)
				.Long("visits", armyRollVisits).Long("verified_empty", armyVerifiedEmpty));
			sink.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Str("topic", "army_coverage").Int("seat", DecisionSeat).Str("reason", "final").Bool("final", true)
				.Long("eligible", armyEligibleRolls).Long("ranked", armyRankedRolls));
		}
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void ArmyCoverage(string reason, bool covered)
		{
#if CAMEO_DEV_LOGGING
			if (!DecisionLogOn)
				return;

			if (reason != "empty")
				armyEligibleRolls++;
			if (covered)
				armyRankedRolls++;
			// Throttle output only. The cumulative denominator includes every missed roll.
			if (!covered)
			{
				var now = world.WorldTick;
				if (armyLastReason.TryGetValue(reason, out var previous) && now >= previous && now - previous < ArmyRefreshTicks)
					return;
				armyLastReason[reason] = now;
			}

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "unit_builder")
					.Long("eligible", armyEligibleRolls).Long("ranked", armyRankedRolls)
					.Str("topic", "army_coverage").Int("seat", DecisionSeat).Str("reason", reason)
					.Bool("covered", covered).Int("frame", armyFrame).Long("typed", armyFrame < 0 ? -1 : armyExchange.LocatedValue)
					.Long("trimmed", armyFrame < 0 ? -1 : armyExchange.DiscardedValue).Long("unlocated", armyFrame < 0 ? -1 : armyExchange.Unlocated));
#endif
		}
	}
}
