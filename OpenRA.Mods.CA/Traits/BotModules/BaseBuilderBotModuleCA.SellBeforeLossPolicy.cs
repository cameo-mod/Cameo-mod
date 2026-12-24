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

namespace OpenRA.Mods.CA.Traits
{
	// Tracks observed own health across distinct hit ticks; an expired or healing window is not a forecast.
	internal sealed class SellLossWindow
	{
		internal const int MinSpan = 125;
		internal const int MaxSpan = 250;
		internal const int FreshTicks = 25;
		internal const int MinHitTicks = 3;
		int firstTick = -1;
		int lastTick = -1;
		int firstHealth;
		int lastHealth;
		int hitTicks;
		long countedDamage;

		internal void Observe(int tick, int health, int damage)
		{
			if (tick < 0 || health <= 0 || damage <= 0)
				return;
			if (firstTick < 0 || tick < lastTick || tick - firstTick > MaxSpan || health > lastHealth)
			{
				firstTick = lastTick = tick;
				firstHealth = lastHealth = health;
				hitTicks = 1;
				countedDamage = 0;
				return;
			}

			if (health == lastHealth)
				return;
			countedDamage = Math.Min(int.MaxValue, countedDamage + damage);
			if (tick != lastTick)
				hitTicks++;
			lastTick = tick;
			lastHealth = health;
		}

		internal bool TryEstimate(int now, int health, out long ticksToLoss)
		{
			ticksToLoss = 0;
			if (firstTick < 0 || now < lastTick || now - lastTick > FreshTicks || hitTicks < MinHitTicks || health <= 0)
				return false;
			var span = lastTick - firstTick;
			var loss = Math.Min((long)firstHealth - health, countedDamage);
			if (span < MinSpan || loss <= 0 || health > lastHealth)
				return false;
			ticksToLoss = ((long)health * span + loss - 1) / loss;
			return true;
		}
	}

	internal static class SellLossPolicy
	{
		internal const int SaleMinimumTicks = 150;
		internal const int SaleWaitTicks = 600;
		internal const int MaximumLossTicks = 600;
		internal const int HighValueMaximumLossTicks = 400;
		internal const int MinimumHealthPercent = 10;
		internal const int HighValueCost = 2000;
		internal const int ValueCap = 5000;
		internal const int RatioPrior = 200;
		internal const int RatioMaximum = 400;

		internal static bool DamageProtected(bool yard, bool refinery, bool producer, bool wall, bool defence) =>
			yard || refinery || producer || wall || defence;

		internal static bool TryFriendlyValue(bool armed, bool carrierSlave, int price, out int value)
		{
			value = 0;
			if (!armed || carrierSlave)
				return true;
			if (price <= 0)
				return false;
			value = price;
			return true;
		}

		internal static bool LossEligible(int health, int maxHealth, long eta, bool highValue)
		{
			if (health <= 0 || maxHealth <= 0 || (long)health * 100 < (long)maxHealth * MinimumHealthPercent)
				return false;
			return eta > SaleMinimumTicks && eta <= (highValue ? HighValueMaximumLossTicks : MaximumLossTicks);
		}

		internal static bool EnemyDominates(long seenEnemyValue, long ownArmedValue, int ratioPercent, bool highValue)
		{
			if (seenEnemyValue <= 0 || ownArmedValue < 0)
				return false;
			var ratio = Math.Clamp(ratioPercent, RatioPrior, RatioMaximum);
			if (highValue)
				ratio = Math.Min(RatioMaximum, ratio + 50);
			return (decimal)seenEnemyValue * 100 >= (decimal)ownArmedValue * ratio;
		}
	}

	internal sealed class SellLossBudget
	{
		// With the configured FIFO quotient 5, p queued orders ahead fall to floor(4*p/5) or less each active tick;
		// one million ahead drains in far fewer than 1500 ticks. New arrivals can only increase the drain rate.
		internal const int PendingTimeoutTicks = 1500;
		int reservedTick = -1;
		int loadTick = -1;
		int pendingActiveTicks;
		bool pending;

		internal void AfterLoad(int tick)
		{
			loadTick = tick;
			reservedTick = -1;
			pendingActiveTicks = 0;
			pending = false;
		}

		// Called once per enabled module BotTick. Disabled or paused time does not consume FIFO drain opportunities.
		internal bool AdvancePending() => pending && ++pendingActiveTicks >= PendingTimeoutTicks;
		internal void FinishPending() => pending = false;

		// The rolling value window equals the 600-tick wait, so it can contain at most one admitted price.
		internal bool TryReserve(int tick, int price)
		{
			if (tick < 0 || price <= 0 || price > SellLossPolicy.ValueCap || pending ||
				(loadTick >= 0 && (long)tick - loadTick < SellLossPolicy.SaleWaitTicks))
				return false;
			if (reservedTick >= 0 && (long)tick - reservedTick < SellLossPolicy.SaleWaitTicks)
				return false;
			pending = true;
			pendingActiveTicks = 0;
			reservedTick = tick;
			return true;
		}
	}
}
