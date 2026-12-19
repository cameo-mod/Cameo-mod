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

		// Null means unavailable, preserving the original counter including its score calls.
		int[] ArmyCounters(IReadOnlyList<ActorInfo> pool)
		{
			if (!UnitRollOn || ablateArmy.Off(player, AblationIds.ArmyBrainFormula))
				return null;

			var source = player.PlayerActor.TraitsImplementing<IArmyQuoteSource>().FirstOrDefault(s => s.Generic && s.Armed);
			var frame = source?.Current;
			if (frame == null || frame.Tick != source.Tick || !source.TryArmyProjection(frame, out var input) ||
				input == null || input.Tick != frame.Tick || input.Built == null)
				return ArmyUnavailable("missing_projection");

			var now = world.WorldTick;
			if (frame.Tick < 0 || frame.Tick > now || now - frame.Tick >= ArmyRefreshTicks)
				return ArmyUnavailable("stale_projection");

			// Sample one exchange per window. An E1 pass can arrive more often than the gain refresh.
			if (armyExchange == null || now < armyRefresh || now - armyRefresh >= ArmyRefreshTicks || frame.Tick < armyFrame)
			{
				if (!BotFightQuote.ArmyExchange.TryCreate(input, frame.Tick, Math.Clamp(Info.FreeFireCapTicks, 0, 1000),
					Math.Clamp(Info.UnansweredTicks, 0, 1000), out armyExchange))
					return ArmyUnavailable("typed_mismatch");

				if (armyCache == null || now < armyRefresh || frame.Tick < armyFrame ||
					now - armyRefresh > ArmyRefreshTicks * ArmyMaxAge || armyExchange.LocatedValue == 0)
					armyCache = new ArmyGainCache();

				var elapsed = armyRefresh < 0 ? 1 : Math.Clamp((now - armyRefresh) / ArmyRefreshTicks, 1, ArmyMaxAge);
				for (var interval = 0; interval < elapsed; interval++)
					armyCache.Advance(ArmyMaxAge);
				armyRefresh = now;

				armyFrame = frame.Tick;
			}

			var pct = new int[pool.Count];
			Array.Fill(pct, 100);
			if (armyExchange.LocatedValue == 0)
			{
				if (armyExchange.Unlocated > 0)
					return ArmyUnavailable("unlocated_only");

				ArmyCoverage("empty", false);
				return pct;
			}

			var budget = ArmyGainCache.Budget(6, pool.Count, ArmyMaxAge);
			armyCache.Fill(pool.Count, i => pool[i].Name, budget,
				i => armyExchange.Gain(BotUnitProfiles.Get(world.Map.Rules, pool[i]), Math.Clamp(Info.StepCost, 500, 5000),
					Math.Clamp(Info.StepMaxCount, 1, 20)));

			var gains = new double[pool.Count];
			for (var i = 0; i < pool.Count; i++)
				if (!armyCache.TryGet(pool[i].Name, ArmyMaxAge, out gains[i]))
				{
					ArmyCoverage("incomplete_pool", false);
					return pct;
				}

			BotCombatPredictor.Multipliers(gains, Math.Clamp(Info.FormulaGainPercent, 0, 200), 50, 300,
				Math.Clamp(Info.FormulaBandPermille, 0, 1000), pct);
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
			armyExchange = null;
			armyCache = null;
			armyRefresh = armyFrame = -1;
			ArmyCoverage(reason, false);
			return null;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void ArmyCoverage(string reason, bool covered)
		{
#if CAMEO_DEV_LOGGING
			if (DecisionLogOn)
				decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "unit_builder")
					.Str("topic", "army_coverage").Int("seat", DecisionSeat).Str("reason", reason)
					.Bool("covered", covered).Int("frame", armyFrame).Long("typed", armyExchange?.LocatedValue ?? -1)
					.Long("trimmed", armyExchange?.DiscardedValue ?? -1).Long("unlocated", armyExchange?.Unlocated ?? -1));
#endif
		}
	}
}
