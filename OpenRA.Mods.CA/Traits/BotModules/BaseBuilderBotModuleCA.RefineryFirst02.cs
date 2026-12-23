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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// REFINERY-FIRST-01, second part (USER game cf165f74, MIDDLE_REFINERY_01 abe2b776). Two rows, each off = build 3:
	// ref_flush_empty_01: the crawl target's flush scan uses its law field, and a verdict None from an empty candidate list is no proof (planner + RefineryFlushSites.Verdict).
	// ref_one_order_01: a ready refinery has one placement order at a time; the order mark stays while that order can still land.
	public partial class BaseBuilderBotModuleCA
	{
		AblationLatch ablateRefFlushEmpty;
		AblationLatch ablateRefOneOrder;

		public bool RefFlushEmptyArmed => Info.RefFlushEmpty01 && RefineryFirstArmed && !ablateRefFlushEmpty.Off(player, AblationIds.RefFlushEmpty01);
		public bool RefOneOrderArmed => Info.RefOneOrder01 && RefineryFirstArmed && !ablateRefOneOrder.Off(player, AblationIds.RefOneOrder01);

		// One entry per order mark: written just before the mark, removed with it (NoteRefineryPlacementOrder). Never written while the row is off.
		readonly Dictionary<ProductionItem, (CPos Cell, Actor Producer)> refOrderCells = new();

		/// <summary>Called where a PlaceBuilding order for a refinery item is sent, before the order mark is written: remembers the ordered cell and the producer.</summary>
		public void NoteRefOrderCell(ProductionItem item, CPos cell, Actor producer)
		{
			if (item == null || !RefOneOrderArmed || !Info.RefineryTypes.Contains(item.Item))
				return;

			refOrderCells[item] = (cell, producer);
		}

		/// <summary>Pure: the row is on and the order is younger than the hard limit (CrawlHoldCA.OrderHoldTicks, the limit CRAWL-HOLD-01 uses for every other building).</summary>
		public static bool RefOrderMayHold(bool armed, int now, int orderedAt) => armed && now - orderedAt < CrawlHoldCA.OrderHoldTicks;

		/// <summary>Pure: the order still owns its item: inside the limit, its cell remembered and still legal for the engine. A refused cell = the order failed = the item is free at once.</summary>
		public static bool RefOrderHolds(bool armed, int now, int orderedAt, bool known, bool cellLegal) => RefOrderMayHold(armed, now, orderedAt) && known && cellLegal;

		/// <summary>
		/// Pure: the marks a write for `writing` retires (added to `into`): older than the pending window and not held by a live order. The mark being written is never
		/// retired here (it is overwritten), so its fresh cell stays. With `holds` always false this is the build 3 prune.
		/// </summary>
		public static void RefOrderStale<T>(Dictionary<T, int> marks, T writing, int now, Func<T, int, bool> holds, List<T> into)
		{
			foreach (var kv in marks)
				if (!EqualityComparer<T>.Default.Equals(kv.Key, writing) && now - kv.Value > BotQueuePendingTerminal.MaxInFlightTicks && !holds(kv.Key, kv.Value))
					into.Add(kv.Key);
		}

		// After the 24 ticks of the mark. The cheap exits come first: row off, past the hard limit, no remembered order. Only then the engine is asked about the cell.
		bool RefOneOrderHolds(ProductionItem item, int orderedAt)
		{
			if (!RefOrderMayHold(RefOneOrderArmed, world.WorldTick, orderedAt) || item == null || !refOrderCells.TryGetValue(item, out var order))
				return false;

			var legal = order.Producer != null && order.Producer.IsInWorld && world.Map.Contains(order.Cell)
				&& world.Map.Rules.Actors.TryGetValue(item.Item, out var info) && info.TraitInfoOrDefault<BuildingInfo>() is { } bi
				&& world.CanPlaceBuilding(order.Cell, info, bi, null) && bi.IsCloseEnoughToBase(world, player, info, order.Producer, order.Cell);
			return RefOrderHolds(true, world.WorldTick, orderedAt, true, legal);
		}
	}

	// Row off = build 3: the target's scan reads the list entry with the target's own index and an empty candidate list finishes as None; the refinery order mark lapses after 24 ticks.
	public static partial class AblationIds
	{
		public const string RefFlushEmpty01 = "ref_flush_empty_01";
		public const string RefOneOrder01 = "ref_one_order_01";
	}
}
