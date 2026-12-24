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
#if CAMEO_DEV_LOGGING
using System.Linq;
#endif
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static class CounterMixCA
	{
		public const int PriorStrength = 100;
		public const int MaxStrength = 200;
		public const int MinFactor = 15;
		public const int PriorMemoryTicks = 6000;
		public const int MinMemoryTicks = 1500;
		public const int MaxMemoryTicks = 15000;
		const int ReferenceProfileStrength = 200; // The armed generic counter profile.

		public static int ScaleStrength(int learned, int profile) =>
			(int)Math.Min(int.MaxValue, (long)Math.Clamp(learned, 0, MaxStrength) * Math.Max(0, profile) / ReferenceProfileStrength);

		public static int Fade(int freshFactor, int age, int memoryTicks) =>
			100 - (100 - freshFactor) * (memoryTicks - Math.Clamp(age, 0, memoryTicks)) / memoryTicks;

		public static long PerCredit(long score, int price)
		{
			var value = (Int128)Math.Max(0, score) * 1000 / Math.Max(1, price);
			return value > long.MaxValue ? long.MaxValue : (long)value;
		}

		public static int Factor(long grade, long best, int strength)
		{
			if (best <= 0)
				return 100;

			var gap = best - Math.Clamp(grade, 0, best);
			var penalty = (int)((Int128)Math.Max(0, strength) * gap / best);
			return Math.Max(MinFactor, 100 - penalty);
		}
	}

	public partial class UnitBuilderBotModuleCA
	{
		readonly record struct CounterMixRead(bool Fresh, int Strength, int BestIndex, long BestScore, int Profile, int Age, int MemoryTicks);
		readonly List<long> counterMixGrades = [];
		AblationLatch ablateCounterMix;
		AblationLatch ablateCounterMixAge;
		bool CounterMixAgeOn => Info.CounterMix01B && !ablateCounterMixAge.Off(player, AblationIds.CounterMix01B);

		bool CounterMixOn => switchesActive && Info.CounterMix01A
			&& !ablateCounterMix.Off(player, AblationIds.CounterMix01A);

		CounterMixRead ApplyCounterMix(ProductionQueue queue, List<ActorInfo> pool, IBotUnitRoles roles, int[] factors, int counterProfile)
		{
#if CAMEO_DEV_LOGGING
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("counter_mix");
#endif
			counterMixGrades.Clear();
			if (!counters.CounterMixFresh(world.WorldTick))
				return new CounterMixRead(false, 0, -1, 0, counterProfile, -1, 0);

			var aged = counters.AgedCounterMix;
			var age = world.WorldTick - counters.CounterMixNewestSeen;
			var memory = aged?.MemoryTicks ?? RefineryLearn.Resolve(rollKnobs, "ub.counter_mix_memory_ticks",
				CounterMixCA.PriorMemoryTicks, CounterMixCA.MinMemoryTicks, CounterMixCA.MaxMemoryTicks);
			if (age >= memory)
				return new CounterMixRead(false, 0, -1, 0, counterProfile, age, memory);

			var learned = RefineryLearn.Resolve(rollKnobs, "ub.counter_mix_strength_pct", CounterMixCA.PriorStrength, 0, CounterMixCA.MaxStrength);
			var strength = CounterMixCA.ScaleStrength(learned, counterProfile);
			var best = 0L;
			var bestIndex = -1;
			for (var i = 0; i < pool.Count; i++)
			{
				var candidate = pool[i];
				var grade = CounterMixCA.PerCredit(counters.CounterMixScore(candidate), Cost(queue, candidate));
				counterMixGrades.Add(grade);
				if (grade > best)
				{
					best = grade;
					bestIndex = i;
				}
			}

			var seenAir = counters.CounterMixSeenAir;
			for (var i = 0; i < pool.Count; i++)
				if (!CounterMixProtected(pool[i], roles, seenAir))
				{
					var factor = CounterMixCA.Factor(counterMixGrades[i], best, strength);
					factors[i] = aged == null ? CounterMixCA.Fade(factor, age, memory)
						: 100 - (100 - factor) * aged.Confidence / 1000;
				}

			return new CounterMixRead(true, strength, bestIndex, best, counterProfile, age, memory);
		}

		bool CounterMixProtected(ActorInfo candidate, IBotUnitRoles roles, bool seenAir)
		{
			if (!AdaptiveCounterProduction.IsMobileCombat(candidate) || IsCapturer(candidate))
				return true;

			var name = candidate.Name;
			var role = roles?.PrimaryRoleOf(name);
			return role is BotUnitRole.Support or BotUnitRole.Scout or BotUnitRole.Artillery or BotUnitRole.AntiAir
				|| Info.AirToAirUnits.Contains(name)
				|| roles?.ActorRoles.TryGetValue(name, out var tags) == true
					&& (tags.Contains(BotUnitRole.Artillery) || seenAir && tags.Contains(BotUnitRole.AntiAir));
		}

#if CAMEO_DEV_LOGGING
		readonly Dictionary<(uint Producer, string Queue), int> counterMixLogAt = [];
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CounterMixRow(ProductionQueue queue, List<ActorInfo> pool, int picked, int factor, CounterMixRead read)
		{
#if CAMEO_DEV_LOGGING
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("counter_log");
			if (decisionHub?.Decisions.Enabled != true)
				return;

			var now = world.WorldTick;
			var key = (Producer: queue.Actor.ActorID, Queue: queue.Info.Type);
			if (counterMixLogAt.TryGetValue(key, out var previous) && now - previous < 250)
				return;

			counterMixLogAt[key] = now;
			long infantry = 0, vehicles = 0, air = 0, other = 0;
			var values = read.Fresh ? counters.CounterMixEnemyValue : null;
			if (values != null)
				foreach (var (name, value) in values)
				{
					if (!world.Map.Rules.Actors.TryGetValue(name, out var enemy))
						other += value;
					else if (enemy.HasTraitInfo<AircraftInfo>())
						air += value;
					else if (enemy.GetAllTargetTypes().Contains("Infantry"))
						infantry += value;
					else if (enemy.GetAllTargetTypes().Contains("Vehicle"))
						vehicles += value;
					else
						other += value;
				}

			var top = values == null ? "" : string.Join("|", values.OrderByDescending(x => x.Value)
				.ThenBy(x => x.Key, StringComparer.Ordinal).Take(4).Select(x => $"{x.Key}:{x.Value}"));
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, "unit_builder")
				.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "counter_mix")
				.Long("producer", key.Producer).Str("queue", key.Queue)
				.Str("state", !read.Fresh ? "blind_or_expired" : read.BestIndex < 0 ? "no_effect" : "weighted")
				.Int("observation_tick", counters.CounterMixSampleTick)
				.Int("oldest_seen_tick", counters.CounterMixOldestSeen).Int("newest_seen_tick", counters.CounterMixNewestSeen)
				.Long("infantry_value", infantry).Long("vehicle_value", vehicles).Long("air_value", air).Long("other_value", other)
				.Str("top_seen_types", top).Int("strength", read.Strength)
				.Int("counter_profile", read.Profile).Int("age_ticks", read.Age).Int("memory_ticks", read.MemoryTicks)
				.Int("sighting_confidence", counters.AgedCounterMix?.Confidence ?? -1)
				.Str("picked", pool[picked].Name).Long("picked_per_credit", read.Fresh ? counterMixGrades[picked] : 0)
				.Str("best", read.BestIndex < 0 ? "" : pool[read.BestIndex].Name)
				.Long("best_per_credit", read.BestScore).Int("picked_factor", factor));
#endif
		}
	}

	public static partial class AblationIds
	{
		public const string CounterMix01A = "counter_mix_01a";
		public const string CounterMix01B = "counter_mix_01b";
	}
}
