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
using System.Diagnostics;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static class ReadyPaceCA
	{
		public const int ListBudget = 12288;
		public const int LegalBudget = 64;
		public static bool Earlier(int tick, uint id, int best, uint other) => tick < best || (tick == best && id < other);
		public static bool Finish(int age, int gap, int limit) => age + 2L * gap > limit;
	}

	public partial class BaseBuilderBotModuleCA
	{
		Actor[] paceBuildings;
		int paceAt = -1;
		internal ProductionItem PaceHead;
		int pacePrevious = -1;
		internal int PaceGap = 1;
#if CAMEO_DEV_LOGGING
		internal int PaceAge(ProductionItem item) => crawlReady.TryGetValue(item, out var stamp) ? world.WorldTick - stamp.Tick : -1;
#endif
		internal int PaceListLeft;
		internal int PaceLegalLeft;

		internal Actor[] PaceBuildings()
		{
			if (paceAt != world.WorldTick)
			{
				paceAt = world.WorldTick;
				paceBuildings = world.ActorsHavingTrait<Building>().Where(a => a.Owner == player).ToArray();
			}

			return paceBuildings;
		}

		void ResumeOldest(IBot bot)
		{
			if (pacePrevious >= 0 && pacePrevious < world.WorldTick)
				PaceGap = world.WorldTick - pacePrevious;
			pacePrevious = world.WorldTick;
			PaceHead = null;
			PaceListLeft = ReadyPaceCA.ListBudget;
			PaceLegalLeft = ReadyPaceCA.LegalBudget;
			var oldest = int.MaxValue;
			ProductionQueue chosen = null;
			BaseBuilderQueueManagerCA owner = null;
			foreach (var manager in builders)
				manager?.FindPaceHead(ref oldest, ref chosen, ref owner);

			if (owner != null && (owner != builders[currentBuilderIndex] || owner.HasCompetingPaceEntries))
				owner.ResumeExtra(bot, chosen);
		}
	}

	partial class BaseBuilderQueueManagerCA
	{
		internal bool HasCompetingPaceEntries => pendingAnywhere?.Count > 1;
		bool paceExtra;
		bool Paced(ProductionItem item) => baseBuilder.PaceOn && ReferenceEquals(item, baseBuilder.PaceHead);

		internal void FindPaceHead(ref int oldest, ref ProductionQueue chosen, ref BaseBuilderQueueManagerCA owner)
		{
			if (pendingAnywhere == null)
				return;
			foreach (var pair in pendingAnywhere)
			{
				var entry = pair.Value;
				if (entry.RefineryReleased || entry.Type == BuildingType.Defense || IsRefineryItem(entry.ItemName) ||
					(crawlHolds.TryGetValue(entry.Item, out var held) && held.Exhausted) ||
					!CrawlHoldApplies(world.Map.Rules.Actors[entry.ItemName]) || ObjectiveWaitingForSpace(entry.Item) ||
					!AnywhereStillOwned(pair.Key, entry) || pair.Key.Actor.Owner != player || !pair.Key.Actor.IsInWorld)
					continue;

				var stamp = baseBuilder.CrawlReadyAt(entry.Item);
				if (!ReadyPaceCA.Earlier(stamp, pair.Key.Actor.ActorID, oldest, chosen?.Actor.ActorID ?? uint.MaxValue))
					continue;
				oldest = stamp;
				chosen = pair.Key;
				owner = this;
				baseBuilder.PaceHead = entry.Item;
			}
		}

		internal void ResumeExtra(IBot bot, ProductionQueue queue)
		{
			playerBuildings = baseBuilder.PaceBuildings();
			paceExtra = true;
			try
			{
				TryVisitPendingAnywhere(bot, queue, out _);
			}
			finally
			{
				paceExtra = false;
			}
		}

#if CAMEO_DEV_LOGGING
		void PaceSeen(ProductionItem item)
		{
			if (baseBuilder.PaceOn && !IsRefineryItem(item.Item) && CrawlHoldOf(item).PaceLegal < 0)
				CrawlHoldOf(item).PaceLegal = world.WorldTick;
		}

		void PaceNone(ProductionItem item)
		{
			if (!baseBuilder.PaceOn || IsRefineryItem(item.Item) || CrawlHoldOf(item).PaceNoneAt >= 0)
				return;
			CrawlHoldOf(item).PaceNoneAt = world.WorldTick;
			PaceLogDone(item, true);
		}

		void PaceLogDone(ProductionItem item, bool none = false)
		{
			if (!baseBuilder.PaceOn || IsRefineryItem(item.Item))
				return;
			var s = CrawlHoldOf(item);
			var now = world.WorldTick;
			Log.Write("debug", $"READY-PACE t={now} producer={Category} item={item.Item} age={baseBuilder.PaceAge(item)} visits={s.PaceVisits} steps={s.PaceSteps} longest={s.PacePhase ?? "order"} peak_us={s.PaceUs} legal_since={s.PaceLegal} none_since={s.PaceNoneAt} outcome={(none ? "none" : "placed")}");
		}
#endif
	}
}
