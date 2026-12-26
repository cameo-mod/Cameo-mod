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
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// CRAWL-PATH5-01, slice P2 (USER 12-25: always five buildings ahead, their ground reserved, no other building and no defence on it; row crawl_path5_01): the module half.
	// The plan belongs to the bot, not to one queue: every placement search asks PlacementMasked, and the order is checked once more with the footprint really placed.
	// The first Building queue manager draws it (BaseBuilderQueueManagerCA.CrawlPath5), one bounded step per visit. The plan orders, chooses and ranks no building.
	public partial class BaseBuilderBotModuleCA
	{
		AblationLatch ablateCrawlPath5;
		public bool CrawlPath5On => Info.CrawlPath5 && CrawlSpreadDirArmed && PlaceAnywhereArmed && !ablateCrawlPath5.Off(player, AblationIds.CrawlPath501);

		internal readonly CrawlPlanCA CrawlPlan = new();
		readonly ConditionalWeakTable<ProductionItem, CrawlAskCA> crawlAsks = new();
		ProductionItem crawlAsking;
		int crawlAskTick = -1;

		/// <summary>The buildings not owned yet, as the last S5 pass saw them. A forecast only.</summary>
		internal IReadOnlyList<string> CrawlPath5Core { get; private set; } = [];

		BaseBuilderQueueManagerCA crawlPlanner;
		BaseBuilderQueueManagerCA CrawlPlanner => crawlPlanner ??= builders.FirstOrDefault(b => b != null && Info.BuildingQueues.Contains(b.Category));

		internal CrawlAskCA CrawlAskOf(ProductionItem item) => crawlAsks.GetValue(item, static _ => new CrawlAskCA());

		internal void NoteCrawlPath5Core(IEnumerable<CoreOnceInput> types)
		{
			if (CrawlPath5On)
				CrawlPath5Core = types.Where(t => t.Buildable && t.Count <= 0 && !t.OwnRuleStage && (t.Weight > 0 || t.FirstCopyKind))
					.OrderBy(t => t.Depth).ThenBy(t => t.Cost).ThenBy(t => t.Name, StringComparer.Ordinal).Select(t => t.Name).ToArray();
		}

		/// <summary>Called at the start of a finished building's visit: the checks of this tick are this item's.</summary>
		internal void CrawlPath5Ask(ProductionItem item)
		{
			if (!CrawlPath5On)
				return;

			// An unfinished building asks for nothing, and the checks after it are not those of the building asked before it.
			crawlAsking = null;
			if (!item.Done)
				return;

			crawlAsking = item;
			crawlAskTick = world.WorldTick;
			CrawlPlan.Asked(item);
			if (world.WorldTick - CrawlReadyAt(item) < CrawlPlanCA.LateTicks)
				return;

			// A late defence gets no planned ground while its own search still runs: only a search without a cell opens a spot to it.
			if (CrawlPlanner?.CrawlPieceOf(world.Map.Rules.Actors[item.Item]) is { Kind: CrawlKindCA.Real })
				CrawlAskOf(item).Late();
		}

		bool CrawlPath5Masked(ActorInfo building, CPos topLeft)
		{
			if (!CrawlPath5On || (CrawlPlan.Spots.Count == 0 && CrawlPlan.Orders == 0) || CrawlPlanner?.CrawlPieceOf(building) is not CrawlPieceCA piece)
				return false;

			var ask = crawlAsking != null && crawlAskTick == world.WorldTick ? CrawlAskOf(crawlAsking) : null;
			return CrawlPlan.Closed(piece, topLeft, ask, out _);
		}

		/// <summary>The search of a finished building ended without a cell. True = the plan had refused it one: a spot is open to it now and it is searched again.</summary>
		internal bool CrawlPath5Give(ProductionItem item)
		{
			if (!CrawlPath5On || !CrawlAskOf(item).Open())
				return false;

			CrawlPlanner?.CrawlPath5Row("opened", item.Item, null, CrawlAskOf(item).Opens);
			return true;
		}

		// A variant stands for its queue item: the plan knows the item's name.
		CrawlPieceCA? CrawlPieceOf(ProductionItem item, ActorInfo placed) =>
			CrawlPlanner?.CrawlPieceOf(placed) is CrawlPieceCA piece ? piece with { Name = item.Item } : null;

		/// <summary>The last check before the order, on the footprint really placed. True = the order is not sent now; the third refusal of one building opens the plan to it.</summary>
		internal bool CrawlPath5FinalVeto(ProductionItem item, ActorInfo placed, CPos topLeft)
		{
			if (!CrawlPath5On || CrawlPieceOf(item, placed) is not CrawlPieceCA piece || !CrawlPlan.Closed(piece, topLeft, CrawlAskOf(item), out var opening))
				return false;

			var refused = CrawlAskOf(item).Strike();
			CrawlPlanner.CrawlPath5Row(refused ? "refused" : "strikes_opened", item.Item, topLeft, opening.Spot);
			return refused;
		}

		internal void CrawlPath5NoteOrder(ProductionItem item, ActorInfo placed, CPos topLeft)
		{
			if (CrawlPath5On && CrawlPieceOf(item, placed) is CrawlPieceCA piece)
				CrawlPlan.NoteOrder(item, piece, topLeft, world.WorldTick);
		}

		// After the queue managers of this visit.
		void CrawlPath5Tick()
		{
			if (CrawlPath5On)
				CrawlPath5Turn();
			else
				CrawlPlan.Begin(null, world.WorldTick);
		}

		// One placement search per tick for the whole bot: the managers keep their own marks, so each of them is asked.
		void CrawlPath5Turn()
		{
			foreach (var b in builders)
				if (b != null && b.SearchedThisTick)
					return;

			CrawlPlanner?.CrawlPath5Step();
		}
	}

	// Row off = one building at a time, no reserved ground (CRAWL-SPREAD-DIR-01 and BUILD-FORWARD-01 alone).
	public static partial class AblationIds
	{
		public const string CrawlPath501 = "crawl_path5_01";
	}
}
