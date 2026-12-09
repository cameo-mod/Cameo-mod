#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using CAAIUtils = OpenRA.Mods.CA.AIUtils;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL-FIX-E X5 (crawl_refinery_follow; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_01/_02, review K3), DEV only and only while the decision log is enabled: after crawl_stop refinery_reachable
	// the field is followed until its refinery stands or the field leaves the plan, one slot per field, and the row names what holds the refinery back (RCA open check H-R).
	// Observation only: it reads state the planner, the queues and the harvester module already hold; no order, cash or random draw changes. A release build compiles none of it.
	public partial class ExpansionPlannerBotModule
	{
		readonly Dictionary<int, CrawlRefineryFollow.Slot> crawlRefineryFollow = new();
		readonly List<CrawlRefineryFollow.Slot> crawlRefineryFollowPass = new();

		// The stop of RecordCrawlLinkStop: the field's slot starts (or restarts), at the centre this plan scored it with.
		void StartCrawlRefineryFollow(int field, int tick)
		{
			CPos? center = null;
			foreach (var f in LastScores)
			{
				if (f.Index == field)
				{
					center = f.Center;
					break;
				}
			}

			if (!center.HasValue && initialCenters.TryGetValue(field, out var first))
				center = first;

			if (center.HasValue)
				CrawlRefineryFollow.Start(crawlRefineryFollow, field, center.Value, tick);
		}

		// Every replan while a slot is set: one observation per followed field, a row when it is due (blocker change, end, or 1500 ticks).
		void UpdateCrawlRefineryFollow(List<FieldScore> scores, List<CPos> refineryCells, (ActorInfo Info, int Cost, int BuildTicks) refinery)
		{
			if (crawlRefineryFollow.Count == 0)
				return;

			if (!CrawlDecisionLogOn)
			{
				crawlRefineryFollow.Clear();
				return;
			}

			var tick = world.WorldTick;
			var reachSq = (long)Info.ReachCells * Info.ReachCells;

			// The building lanes, read once for all slots: a refinery in a queue (and whether it is the item being built), and the item holding the lanes when every lane is taken.
			var queued = false;
			var producing = false;
			string busyItem = null;
			var lanes = 0;
			var fullLanes = 0;
			foreach (var queue in BuildingQueueTypes().SelectMany(t => CAAIUtils.FindQueues(player, t)).Distinct())
			{
				lanes++;
				var first = true;
				foreach (var item in queue.AllQueued())
				{
					if (first)
					{
						fullLanes++;
						busyItem ??= item.Item;
					}

					if (world.Map.Rules.Actors.TryGetValue(item.Item, out var info) && info.HasTraitInfo<RefineryInfo>())
					{
						queued = true;
						producing |= first && item.Started;
					}

					first = false;
				}
			}

			var lanesFull = lanes > 0 && fullLanes == lanes;
			var bank = resources == null ? 0 : resources.Cash + resources.Resources;
			var noCash = refinery.Info != null && bank < refinery.Cost && CurrentIncomePerTick() <= 0;
			var valueCap = false;
			foreach (var h in player.PlayerActor.TraitsImplementing<HarvesterBotModuleCA>())
				valueCap |= !h.IsTraitDisabled && h.CapHoldLatest;

			crawlRefineryFollowPass.Clear();
			crawlRefineryFollowPass.AddRange(crawlRefineryFollow.Values);
			foreach (var slot in crawlRefineryFollowPass)
			{
				var present = false;
				foreach (var f in scores)
				{
					if (f.Index == slot.Field)
					{
						present = true;
						break;
					}
				}

				var near = false;
				foreach (var c in refineryCells)
				{
					if ((c - slot.Center).LengthSquared <= reachSq)
					{
						near = true;
						break;
					}
				}

				// The stage that won the last building start after the stop, when it is earlier than the refinery-per-field stage.
				string earlierStage = null;
				foreach (var b in baseBuilders)
				{
					if (!b.IsTraitDisabled && b.LastBuildingPickTick >= slot.Since && b.LastBuildingPickStage != BaseBuildStage.None && b.LastBuildingPickStage < BaseBuildStage.S7RefineryPerField)
					{
						earlierStage = b.LastBuildingPickStage.ToString();
						break;
					}
				}

				var parked = parkedUntil.TryGetValue(slot.Field, out var until) && tick < until;
				var observation = new CrawlRefineryFollow.Observation(present, parked, near, queued, producing, noCash, valueCap,
					lanesFull && !queued ? busyItem : null, earlierStage, wantsRefinery);
				if (!CrawlRefineryFollow.Advance(crawlRefineryFollow, slot, observation, tick, out var state, out var blocker))
					continue;

				decisionHub.Decisions.Commit(CrawlRefineryFollow.Line(Seat, tick, ModuleId, slot, refinery.Info?.Name, state, blocker,
					CrawlRefineryFollow.DetailOf(observation, blocker)));
			}
		}
	}
}
#endif
