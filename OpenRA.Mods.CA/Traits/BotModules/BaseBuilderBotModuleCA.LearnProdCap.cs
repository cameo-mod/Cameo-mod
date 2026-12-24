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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// LEARN-SIGNAL-PRODUCERS-02: the producer of prod_cap.surplus_permille. One outstanding capacity decision per player module, read again
	// one horizon later. DEV only and observation only.
	internal sealed class ProdCapSettlement
	{
		internal readonly record struct Facts(int Due);

		// The planner does not sweep every tick; a later first sweep than this censors the episode.
		internal const int GraceTicks = 250;

		readonly LearnEpisodes<Facts> episodes = new();
		readonly LearnEpisodes<Facts>.Channel surplus;

		public ProdCapSettlement()
		{
			surplus = episodes.Register(ProdCapCA.SurplusKnob, ProdCapSignalCA.Floor);
		}

		public bool Due(int tick) => episodes.TryRead(0, out _, out var f) && tick >= f.Due;

		public void Start(int tick, int horizon)
		{
			if (episodes.TryRead(0, out _, out _) || tick > int.MaxValue - horizon - GraceTicks)
				return;

			surplus.Observe(true);
			episodes.Start(0, surplus, tick, (long)tick + horizon + GraceTicks, new Facts(tick + horizon));
		}

		public void Close(int tick, int sign) => episodes.Close(0, tick, sign);

		public void Collect(in LearnGameEnd end, ICollection<LearnSignal> into, string seat) => episodes.Collect(end, into, seat);
	}

	public partial class BaseBuilderBotModuleCA
	{
		ProdCapSettlement learnProdCap;

		// Called by the staged planner at its capacity decision. decides: the bank test alone decides this sweep (no unit cap, no queue to fill).
		internal void LearnProdCapLook(long bank, long reserve, long spendable, int surplusPermille, int horizon, bool decides,
			List<ProductionQueue> idleQueues)
		{
			var tick = world.WorldTick;
			if (learnProdCap != null && learnProdCap.Due(tick))
			{
				var free = bank - Math.Max(0, reserve);
				var canBuild = false;
				var canPay = false;
				foreach (var pq in idleQueues)
				{
					if (pq.CurrentItem() != null)
						continue;

					foreach (var b in pq.BuildableItems())
					{
						canBuild = true;
						if ((CashReserveRemovalOn ? ProductionCost(pq, b) : b.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0) <= free)
						{
							canPay = true;
							break;
						}
					}
				}

				learnProdCap.Close(tick, ProdCapSignalCA.Sign(free, ProdCapSignalCA.Threshold(spendable, surplusPermille), canBuild, canPay));
			}

			if (decides && ProdCapSignalCA.Marginal(bank, reserve, spendable, surplusPermille))
			{
				learnProdCap ??= new ProdCapSettlement();
				learnProdCap.Start(tick, horizon);
			}
		}
	}
}
#endif
