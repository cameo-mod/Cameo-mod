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

namespace OpenRA.Mods.CA.Traits
{
	// MCV-ONLY-FACTORY-01 (row mcv_only_factory_01): the glue of McvOnlyFactoryCA. The hold sits in the one MCV admission (McvPaygoAdmitsNow), so every start path of an expansion MCV
	// obeys it. Fog honest: the enemy side is what the bot's own memory holds, never the enemy's real army.
	public partial class UnitBuilderBotModuleCA
	{
		const int McvOnlyFactoryScanTicks = 250;
		const int McvOnlyFactoryWindowTicks = 1500;

		// Between two consults a hold counts as running this long at most: the module's visits are some 30 ticks apart.
		const int McvOnlyFactoryServiceTicks = 75;

		AblationLatch ablateMcvOnlyFactory;
		bool McvOnlyFactoryOn => switchesActive && Info.McvOnlyFactory && !ablateMcvOnlyFactory.Off(player, AblationIds.McvOnlyFactory01);

		int mcvOnlyScanTick = int.MinValue;
		readonly McvSeenArmyCA mcvOnlySeen = new();
		int mcvOnlySince = -1;
		int mcvOnlyHeldTick = int.MinValue; // the last consult, when it held; int.MinValue when it opened the gate
#if CAMEO_DEV_LOGGING
		(bool Held, bool Behind, bool Empty, int Producers) mcvOnlyLast;
#endif

		/// <summary>An expansion MCV is being held right now for the only factory.</summary>
		bool McvOnlyFactoryHolding => McvOnlyFactoryOn && McvOnlyFactoryCA.StillHeld(mcvOnlyHeldTick, mcvOnlySince, mcvStartTick, world.WorldTick,
			Info.McvOnlyFactoryMaxHoldTicks, McvOnlyFactoryServiceTicks);

		/// <summary>One sample of the enemy army in the fog memory every 250 ticks; the highest of the last 1500 ticks counts at the consult.</summary>
		void McvOnlyFactoryObserve()
		{
			var now = world.WorldTick;
			if (!(McvOnlyFactoryOn || UpgradeArmyBehindOn) || now - (long)mcvOnlyScanTick < McvOnlyFactoryScanTicks)
				return;

			mcvOnlyScanTick = now;
			long seen = 0;
			if (compositionProvider != null && compositionProvider.TryGetEnemyComposition(out var valueByType))
				foreach (var pair in valueByType)
					seen += Math.Max(0, pair.Value);

			mcvOnlySeen.Add(seen, now);
		}

		/// <summary>The own army is weaker than this seat's share of the enemy army seen in the last 1500 ticks. The upgrade gate asks it too (UPG-ARMY-BEHIND-01).</summary>
		bool SeenArmyBehind(out long seenPeak)
		{
			OutmatchRefresh(); // the own fighting value and the team seats, scanned at most every 50 ticks
			seenPeak = mcvOnlySeen.Peak(world.WorldTick, McvOnlyFactoryWindowTicks);
			return McvOnlyFactoryCA.ArmyBehind(outmatchOwn, seenPeak, outmatchSeats);
		}

		/// <summary>The expansion MCV <paramref name="name"/> waits now. Asked only when every other leg of the admission passed and a construction yard stands.</summary>
		bool McvOnlyFactoryHolds(string name)
		{
			var now = world.WorldTick;
			var producers = McvOnlyFactoryProducers(name);
			var behind = SeenArmyBehind(out var seenPeak);
			var bank = CashLedger.Bank(playerResources);
			var empty = bank <= Info.McvOnlyFactoryEmptyBank && McvOnlyFactoryBaseAttacked();
			var wanted = McvOnlyFactoryCA.Wanted(producers, behind, empty);
			var held = McvOnlyFactoryCA.Holds(ref mcvOnlySince, mcvStartTick, now, wanted, Info.McvOnlyFactoryMaxHoldTicks);
			mcvOnlyHeldTick = held ? now : int.MinValue; // an open gate frees the harvesters at once

			McvOnlyFactoryRow(held, behind, empty, producers, bank, seenPeak);
			return held;
		}

		// The own enabled queues that can build this MCV now, the test of McvGateAdmits; the count stops at two.
		int McvOnlyFactoryProducers(string name)
		{
			var producers = 0;
			foreach (var pair in AIUtils.SharedQueues(world))
				if (pair.Actor.Owner == player && pair.Trait.Enabled && pair.Trait.BuildableItems().Any(b => b.Name == name) && ++producers >= 2)
					break;

			return producers;
		}

		// The squad manager's own alarm: a recent attack on the base core, or the home threat of the stalemate rules.
		bool McvOnlyFactoryBaseAttacked() =>
			player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().FirstEnabledTraitOrDefault()?.RejoinAlarm == true;

		// DEV only: one decision line per change of the verdict or its legs.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void McvOnlyFactoryRow(bool held, bool behind, bool empty, int producers, int bank, long seenPeak)
		{
#if CAMEO_DEV_LOGGING
			var now = (held, behind, empty, producers);
			if (now == mcvOnlyLast || decisionHub?.Decisions.Enabled != true)
				return;

			mcvOnlyLast = now;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "unit_builder")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("decision", "mcv_only_factory")
				.Str("verdict", held ? "held" : producers == 1 && (behind || empty) ? "exit" : "open")
				.Bool("army_behind", behind)
				.Bool("empty_under_attack", empty)
				.Int("producers", producers)
				.Long("own_army", outmatchOwn)
				.Long("enemy_seen_peak", seenPeak)
				.Int("team_seats", outmatchSeats)
				.Int("bank", bank)
				.Int("held_since", mcvOnlySince)
				.Int("max_hold", Info.McvOnlyFactoryMaxHoldTicks));
#endif
		}
	}
}
