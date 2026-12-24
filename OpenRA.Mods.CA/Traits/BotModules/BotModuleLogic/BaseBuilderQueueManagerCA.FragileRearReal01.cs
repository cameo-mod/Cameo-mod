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
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static class FragileRearCA
	{
		public const int FightMinValue = 500;
		public const int MaxFightWaitTicks = 75;
		public const int CancelPauseTicks = 1000;

		public static bool Better(int threat, long enemyDistance, int bestThreat, long bestEnemyDistance) =>
			threat < bestThreat || threat == bestThreat && enemyDistance > bestEnemyDistance;
	}

	partial class BaseBuilderQueueManagerCA
	{
		sealed class FragileRearState(int readyTick)
		{
			public readonly int ReadyTick = readyTick;
			public CPos? Enemy;
			public CPos? Hot;
			public string Path;
			public int LastCancelTick = -1;
		}

		AblationLatch ablateFragileRearReal;
		ProductionItem fragileRearItem;
		readonly ConditionalWeakTable<ProductionItem, FragileRearState> fragileRearStates = new();
		readonly List<(WPos Centre, int Range)> fragileRearCover = [];

		void BeginFragileRear(ProductionItem item, ActorInfo actor)
		{
			fragileRearItem = null;
			if (!baseBuilder.Info.FragileRearReal01 || ablateFragileRearReal.Off(player, AblationIds.FragileRearReal01)
				|| !baseBuilder.IsFragileType(actor.Name) || baseBuilder.Info.RefineryTypes.Contains(actor.Name))
				return;

			fragileRearItem = item;
			p1ThreatProviders ??= player.PlayerActor.TraitsImplementing<IBotRegionThreatProvider>().ToArray();
			var state = fragileRearStates.GetValue(item, _ => new FragileRearState(world.WorldTick));
			state.Enemy = ObservedCrawlLane(world.Map.CenterOfCell(player.HomeLocation));
			state.Path = null;
		}

		bool FragileRearHandles(ProductionItem item) => item != null && fragileRearStates.TryGetValue(item, out _);

		bool FragileRearHolding(ProductionItem item) => fragileRearStates.TryGetValue(item, out var state)
			&& state.Hot.HasValue && world.WorldTick - state.ReadyTick < FragileRearCA.MaxFightWaitTicks;

		bool FragileRearCancelInFlight(ProductionItem item) =>
			fragileRearStates.TryGetValue(item, out var state)
			&& state.LastCancelTick >= 0 && world.WorldTick - state.LastCancelTick < 30;

		void CancelFragileRear(IBot bot, ProductionQueue queue, ProductionItem item)
		{
			var state = fragileRearStates.GetValue(item, _ => new FragileRearState(world.WorldTick));
			if (state.LastCancelTick < 0)
			{
				baseBuilder.HoldFragileRearStart(item.Item);
				state.Path = "cancel_no_unprotected_cell";
				FragileRearRow(item, null);
			}

			state.LastCancelTick = world.WorldTick;
			var cancelTarget = BaseBuilderQueueEvalCA.CancelBindTarget(queue.AllQueued(), i => i.Item, item.Item, item);
			NotePendingTerminal(queue, cancelTarget, item.Item, BotQueueTransitionKind.Cancelled,
				BotQueueTransitionReason.FragileNoUnprotectedCell, BotQueueCancellationClass.Production);
			bot.QueueOrder(Order.CancelProduction(queue.Actor, item.Item, 1));
		}

		int FragileRearThreat(CPos cell) => Math.Max(0, p1ThreatProviders.MergedThreatAt(cell));

		static long FragileRearEnemyDistance(FragileRearState state, CPos cell) =>
			state.Enemy is { } enemy ? (cell - enemy).LengthSquared : 0;

		void FragileRearSeenHot(FragileRearState state, CPos cell, int threat)
		{
			if (state.Hot is not { } prev || FragileRearCA.Better(threat, FragileRearEnemyDistance(state, cell),
				FragileRearThreat(prev), FragileRearEnemyDistance(state, prev)))
				state.Hot = cell;
		}

		bool FragileRearWideAllows(ProductionItem item, ActorInfo actor, CPos cell)
		{
			if (!fragileRearStates.TryGetValue(item, out var state))
				return true;

			if (baseBuilder.FragileRearRefinerySpace(actor, cell))
				return false;

			var threat = FragileRearThreat(cell);
			if (threat < FragileRearCA.FightMinValue)
			{
				state.Path = "wide_safe";
				return true;
			}

			FragileRearSeenHot(state, cell, threat);
			return false;
		}

		CPos? FragileRearHotFallback(ProductionItem item, ActorInfo actor, Actor producer)
		{
			if (!fragileRearStates.TryGetValue(item, out var state) || world.WorldTick - state.ReadyTick < FragileRearCA.MaxFightWaitTicks
				|| state.Hot is not { } cell)
				return null;

			var footprint = actor.TraitInfoOrDefault<BuildingInfo>();
			if (footprint == null || !EngineLegal(cell, actor, footprint, producer) || baseBuilder.PlacementMasked(item.Item, cell)
				|| baseBuilder.FragileRearRefinerySpace(actor, cell))
			{
				state.Hot = null;
				return null;
			}

			state.Path = FragileRearThreat(cell) >= FragileRearCA.FightMinValue ? "hot_last_resort" : "wide_safe";
			return cell;
		}

		CPos? ChooseFragileRear(ActorInfo actor, Actor producer)
		{
#if CAMEO_DEV_LOGGING
			using var bbPlace = BbPlaceScope.Open(baseBuilder.BbSpikeActive, BbPlacePart.FragileRear);
#endif
			var state = fragileRearStates.GetValue(fragileRearItem, _ => new FragileRearState(world.WorldTick));
			var home = player.HomeLocation;
			var legal = AdvisorLegalCells(actor, true, producer, home);
			fragileRearCover.Clear();
			foreach (var building in playerBuildings ?? Array.Empty<Actor>())
			{
				if (!building.IsInWorld || building.IsDead || !IsGroundDefence(building.Info))
					continue;

				var range = 0;
				foreach (var attack in building.TraitsImplementing<AttackBase>())
					if (!attack.IsTraitDisabled)
						foreach (var armament in attack.Armaments)
							if (!armament.IsTraitDisabled)
								range = Math.Max(range, armament.Weapon.Range.Length);

				if (range > 0)
					fragileRearCover.Add((building.CenterPosition, range));
			}

			CPos? best = null;
			var bestCovered = false;
			var bestThreat = int.MaxValue;
			var bestDistance = long.MinValue;
			foreach (var cell in legal)
			{
				if (baseBuilder.PlacementMasked(actor.Name, cell) || baseBuilder.FragileRearRefinerySpace(actor, cell))
					continue;

				var threat = FragileRearThreat(cell);
				if (threat >= FragileRearCA.FightMinValue)
				{
					FragileRearSeenHot(state, cell, threat);
					continue;
				}

				var position = world.Map.CenterOfCell(cell);
				var covered = false;
				foreach (var cover in fragileRearCover)
				{
					var delta = position - cover.Centre;
					if ((long)delta.X * delta.X + (long)delta.Y * delta.Y > (long)cover.Range * cover.Range)
						continue;

					covered = true;
					break;
				}

				var distance = FragileRearEnemyDistance(state, cell);
				if (best.HasValue && (covered == bestCovered
					? !FragileRearCA.Better(threat, distance, bestThreat, bestDistance)
					: !covered))
					continue;

				best = cell;
				bestCovered = covered;
				bestThreat = threat;
				bestDistance = distance;
			}

			if (best.HasValue)
				state.Path = bestCovered ? "rear_defended" : "safe_fallback";
			else if (!PlaceAnywhereOn)
				return FragileRearHotFallback(fragileRearItem, actor, producer);

			return best;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void FragileRearRow(ProductionItem item, CPos? cell)
		{
#if CAMEO_DEV_LOGGING
			if (!fragileRearStates.TryGetValue(item, out var state))
				return;

			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled != true)
				return;

			sink.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "fragile_rear")
				.Str("item", item.Item).Str("path", state.Path ?? "ready_resume")
				.Int("cx", cell?.X ?? -1).Int("cy", cell?.Y ?? -1).Int("threat", cell is { } pos ? FragileRearThreat(pos) : 0)
				.Long("enemy_distance_sq", cell is { } scored ? FragileRearEnemyDistance(state, scored) : 0)
				.Int("ready_ticks", world.WorldTick - state.ReadyTick));
#endif
		}
	}

	public static partial class AblationIds
	{
		public const string FragileRearReal01 = "fragile_rear_real_01";
	}
}
