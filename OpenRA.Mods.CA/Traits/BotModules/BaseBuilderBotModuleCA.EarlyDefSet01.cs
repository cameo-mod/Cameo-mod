#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// EARLY-DEF-SET-01 (row early_def_set_01, USER 12-25): every bot builds a small early ground defence set without waiting for a sighting; the shorter the way to
	// the nearest possible enemy start and the smaller the map, the more and the earlier. The numbers are a frozen prior until the map part is learned.
	public partial class BaseBuilderBotModuleCA
	{
		AblationLatch ablateEarlyDefenceSet;
		IBotPossibleStartDistance startDistance;
		int earlySetDistance = -1;
#if CAMEO_DEV_LOGGING
		bool earlySetResultWritten;
#endif

		internal bool EarlyDefenceSetArmed => Info.EarlyDefenceSet && AntiRushSetArmed && !ablateEarlyDefenceSet.Off(player, AblationIds.EarlyDefenceSet01);

		/// <summary>The map distance in cells; -1 while it is not known, then the size is AntiRushBaseMin..Max and the start is not delayed.</summary>
		internal int EarlyDefenceMapDistance()
		{
			if (earlySetDistance >= 0)
				return earlySetDistance;

			startDistance ??= player.PlayerActor.TraitsImplementing<IBotPossibleStartDistance>().FirstOrDefault();
			if (startDistance != null && startDistance.TryPossibleStartDistance(out var path, out var side))
				earlySetDistance = EarlyDefencePlan.MapDistance(path, side, Info.EarlyDefenceSetFarCells);

			return earlySetDistance;
		}

		/// <summary>The cell on the ground way to the nearest possible enemy start that the early defences face; null with the row off or without a way.</summary>
		public CPos? EarlyDefenceWayCell()
		{
			if (!EarlyDefenceSetArmed)
				return null;

			startDistance ??= player.PlayerActor.TraitsImplementing<IBotPossibleStartDistance>().FirstOrDefault();
			return startDistance != null && startDistance.TryPossibleStartWayCell(out var cell) ? cell : null;
		}

		// DEV row only: one per bot, at the first look from the result tick on. No decision reads it.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		internal void EarlyDefenceSetResult(int wanted, int have, int defenceValue)
		{
#if CAMEO_DEV_LOGGING
			if (earlySetResultWritten || world.WorldTick < Info.EarlyDefenceSetResultTick)
				return;

			var hub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub?.Decisions.Enabled != true)
				return;

			earlySetResultWritten = true;
			var statistics = player.PlayerActor.TraitOrDefault<PlayerStatistics>();
			hub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
				.Str("decision", "early_def_set_result")
				.Int("seat", System.Array.IndexOf(world.Players, player))
				.Int("distance", EarlyDefenceMapDistance())
				.Int("wanted", wanted)
				.Int("have", have)
				.Int("defence_value", defenceValue)
				.Int("buildings_lost", statistics?.BuildingsDead ?? -1)
				.Int("units_lost", statistics?.UnitsDead ?? -1)
				.Int("lost_value", statistics?.DeathsCost ?? -1));
#endif
		}
	}

	public static partial class AblationIds
	{
		public const string EarlyDefenceSet01 = "early_def_set_01"; // off = the sighting holds apply to the early set and its size is AntiRushBaseMin..Max
	}
}
