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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string AaNeedSeen01 = "aa_need_seen_01";
	}

	public static class AaNeedSeenCA
	{
		public static long Fade(int value, int age, int memoryTicks) =>
			age >= memoryTicks || value <= 0 ? 0 : ((long)value * (memoryTicks - Math.Max(0, age)) + memoryTicks - 1) / memoryTicks;

		public static long CargoValue(int value, int boardedTick, int carrierTick, int tick, int memoryTicks) =>
			Fade(value, tick - Math.Min(boardedTick, carrierTick), memoryTicks);

		public static bool Allows(bool producer, bool startupPlaced, bool aircraftConfirmed, long air,
			int count, long invested, int askingPrice, int gain, int need, out long cap)
		{
			if (air <= 0)
			{
				cap = producer && !startupPlaced && !aircraftConfirmed ? askingPrice : 0;
				return cap > 0 && count == 0;
			}

			var wanted = air * gain / 100;
			var belowCeiling = count < AaSeenAirCA.MaxNeed;
			var learnedOpen = belowCeiling && count < need && air >= askingPrice;
			var learnedCap = learnedOpen ? invested + (long)(need - count) * askingPrice : 0;
			cap = Math.Max(askingPrice, Math.Max(wanted, learnedCap));
			return count == 0 || learnedOpen || (belowCeiling && invested + askingPrice <= wanted);
		}
	}

	public partial class BaseBuilderBotModuleCA : INotifyDamage
	{
		AblationLatch ablateAaNeedSeen;
		readonly Dictionary<ActorInfo, int> aaPrices = [];
		readonly Dictionary<string, int> aaStartPools = [];
		bool aaStartupPlaced;
		bool aaAircraftConfirmed;
		IBotSeenAirValueProvider aaValueProvider;
		IBotLearnedKnobs aaNeedKnobs;
		bool aaProvidersResolved;
		bool aaProducerSeen;
		int aaSampleTick = -1;
		int aaMemoryTicks = 30000;
		long aaObservedAir;
		int aaHitTick = -1;
		int aaHitValue;

		public bool AaNeedSeenArmed => Info.AaNeedSeen01 && !IsTraitDisabled && !ablateAaNeedSeen.Off(player, AblationIds.AaNeedSeen01);

		int AaNeedSeenPrice(ActorInfo actor)
		{
			if (aaPrices.TryGetValue(actor, out var cached))
				return cached;

			var price = actor.HasTraitInfo<BuildingInfo>() && actor.HasTraitInfo<AttackBaseInfo>() && BaseBuilderQueueEvalCA.IsDedicatedAntiAir(actor)
				? Math.Max(1, actor.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0)
				: 0;
			aaPrices.Add(actor, price);
			if (price > 0)
				aaStartPools.TryAdd(StartKey(actor), price);

			return price;
		}

		long AaNeedSeenGetAir(out bool producer)
		{
			if (!aaProvidersResolved)
			{
				aaValueProvider = player.PlayerActor.TraitsImplementing<IBotSeenAirValueProvider>().FirstEnabledTraitOrDefault();
				aaNeedKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				aaProvidersResolved = true;
			}

			var tick = world.WorldTick;
			if (aaSampleTick != tick && aaValueProvider != null)
			{
				aaSampleTick = tick;
				aaObservedAir = aaValueProvider.SeenAirValue(out var producerSeen, out aaMemoryTicks);
				aaProducerSeen |= producerSeen;
				aaAircraftConfirmed |= aaObservedAir > 0;
			}

			producer = aaProducerSeen;
			var hit = aaHitTick < 0 ? 0 : AaNeedSeenCA.Fade(aaHitValue, tick - aaHitTick, aaMemoryTicks);
			return Math.Max(hit, aaObservedAir);
		}

		public bool AaNeedSeenCanStart(ActorInfo actor)
		{
			if (!AaNeedSeenArmed)
				return true;

			var price = AaNeedSeenPrice(actor);
			if (price == 0)
				return true;

			RefreshStarts();
			var count = 0;
			long invested = 0;
			foreach (var (name, value) in aaStartPools)
			{
				var units = startLedger.Total(name);
				count += units;
				invested += (long)units * value;
			}

			var air = AaNeedSeenGetAir(out var producer);
			var gain = air > 0 ? RefineryLearn.Resolve(aaNeedKnobs, AaSeenAirCA.GainKnob, AaSeenAirCA.PriorGain, AaSeenAirCA.MinGain, AaSeenAirCA.MaxGain) : 0;
			var need = air > 0 ? RefineryLearn.Resolve(aaNeedKnobs, AaFirstCA.NeedKnob, AaFirstCA.PriorNeed, AaFirstCA.MinNeed, AaFirstCA.MaxNeed) : 0;
			var allowed = AaNeedSeenCA.Allows(producer, aaStartupPlaced, aaAircraftConfirmed, air, count, invested, price, gain, need, out var cap);
			LogAaNeedSeen(actor.Name, producer, air, count, invested, cap, allowed);
			return allowed;
		}

		internal void NoteAaStartupPlaced(Actor building)
		{
			if (AaNeedSeenArmed && AaNeedSeenPrice(building.Info) > 0)
				aaStartupPlaced = true;
		}

		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			if (!AaNeedSeenArmed || self.Owner != player || e.Damage == null || e.Damage.Value <= 0
				|| e.Attacker == null || player.RelationshipWith(e.Attacker.Owner) != PlayerRelationship.Enemy
				|| !e.Attacker.Info.HasTraitInfo<AircraftInfo>())
				return;

			aaAircraftConfirmed = true;
			var tick = world.WorldTick;
			var price = e.Attacker.CanBeViewedByPlayer(player)
				? Math.Max(1, e.Attacker.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0)
				: 1;
			// A weaker hit cannot overwrite the stronger evidence or refresh its old timestamp.
			if (aaHitTick < 0 || price >= AaNeedSeenCA.Fade(aaHitValue, tick - aaHitTick, aaMemoryTicks))
			{
				aaHitTick = tick;
				aaHitValue = price;
			}
		}

#if CAMEO_DEV_LOGGING
		int aaNeedLogTick = -1;
		string aaNeedLogReason;
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void LogAaNeedSeen(string name, bool producer, long air, int count, long invested, long cap, bool allowed)
		{
#if CAMEO_DEV_LOGGING
			var hub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub?.Decisions.Enabled != true)
				return;

			var reason = air > 0 ? (allowed ? "air_budget" : "air_cap")
				: !producer || aaAircraftConfirmed ? "no_air_value"
				: aaStartupPlaced ? "startup_spent" : count > 0 ? "startup_reserved" : "startup";
			var tick = world.WorldTick;
			if (aaNeedLogTick == tick || reason == aaNeedLogReason && tick - aaNeedLogTick < 250)
				return;

			aaNeedLogTick = tick;
			aaNeedLogReason = reason;
			hub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, "base_builder")
				.Str("decision", "bb_aa_need_seen").Str("owner", player.InternalName).Str("item", name)
				.Str("reason", reason).Str("receipt", aaStartupPlaced ? "placed" : count > 0 ? "reserved" : "unused")
				.Long("seen_air_value", air).Long("cap", cap).Int("dedicated_count", count).Long("committed_value", invested));
#endif
		}
	}
}
