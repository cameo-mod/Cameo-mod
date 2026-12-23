#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;

namespace OpenRA.Mods.CA.Traits
{
	// FACTORY-GROWTH-01 (row factory_growth_01; USER game 3dc39282: unit queues 98-99% busy and 26-30k banked, yet one factory per Surplus and then a wait of
	// 250-594 ticks for the next one). The Surplus token is not spent while the bot can clearly pay for more: free money = bank - unpaid queued cost - this
	// start (its order is not in a queue yet) - the starts kept open in the last few ticks (their orders may not be in a queue yet either). While the free
	// money is at least the learned share (bb.econ_growth_keep_permille) of the price of the building just started, the state stays Surplus.
	// Nothing is reserved and nothing is ordered here. The state machine's own exits (queue_idle, bank_draining, income_low, headroom_lost) are untouched
	// and end the open growth at the next sample; the feasibility tests of every later pick are untouched too.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablateFactoryGrowth;
		long factoryGrowthKeptCost;
		int factoryGrowthKeptTick = int.MinValue / 2;
		readonly BotDecisionReasonTracker factoryGrowthLog = new("econ_growth_keep");

		bool FactoryGrowthOn => EconStateOn && baseBuilder.EconGrowthKeepOpenArmed && !ablateFactoryGrowth.Off(player, AblationIds.FactoryGrowth01);

		/// <summary>Whether the growth start just ordered leaves Surplus open (true = the token is not spent). False with the row off.</summary>
		bool FactoryGrowthKeeps(ActorInfo started)
		{
			if (!FactoryGrowthOn || playerResources == null || !EconStateCA.GrowthOpen(baseBuilder.EconMachine.Current.State))
				return false;

			var now = world.WorldTick;
			if (now - factoryGrowthKeptTick > EconStateCA.GrowthKeepOrderTicks)
				factoryGrowthKeptCost = 0;

			var cost = ValuedCost(started);
			var bank = CashLedger.Bank(playerResources);
			var unpaid = SpendCommitmentsCA.UnpaidQueued(world, player) + factoryGrowthKeptCost;
			var permille = RefineryLearn.Resolve(econKnobs, EconStateCA.GrowthKeepKnob, baseBuilder.Info.EconGrowthKeepPermille,
				EconStateCA.MinGrowthKeep, EconStateCA.MaxGrowthKeep);
			var keeps = EconStateCA.GrowthStaysOpen(bank, unpaid, cost, permille);
			if (keeps)
			{
				factoryGrowthKeptCost += Math.Max(0, cost);
				factoryGrowthKeptTick = now;
				baseBuilder.EconMachine.KeepGrowth(); // K2: BQ-ORDER-01 does not hold the crawl link again in this Surplus
			}

			// DEV only (the decision sink is off in a release build)
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink != null && sink.Enabled)
			{
				var line = factoryGrowthLog.Note(now, "base_builder", Array.IndexOf(world.Players, player), keeps ? "kept" : "spent", true);
				if (line != null)
					sink.Commit(line.Str("started", started.Name).Int("bank", bank).Long("unpaid", unpaid).Int("cost", cost).Int("permille", permille)
						.Long("free", EconStateCA.GrowthFree(bank, unpaid, cost)));
			}

			return keeps;
		}
	}
}
