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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// HARV-01 (row hv_harvester_target): the harvester target per refinery in both directions (HarvesterTarget). Below the target with the bank at
	// HarvesterTargetMinCash, a harvester starts first, before the pause votes, the cash floor and the army mix (as MCV-REBUILD-01). At or above the cap,
	// ShouldBuild refuses a harvester type on every path (the roll, the shares and the external requests). The harvester and refinery types are the
	// enabled HarvesterBotModuleCA's own; without one the rule is inert.
	public partial class UnitBuilderBotModuleCA
	{
		AblationLatch ablateHarvesterTarget; // HARV-01
		bool HarvesterTargetOn => switchesActive && Info.HvHarvesterTarget && !ablateHarvesterTarget.Off(player, AblationIds.HvHarvesterTarget);

		// CONSOLIDATE-03 P9 (b), row hv_module_counts_queued: the module may count the queued harvesters. Needs the target rule's counts (HarvesterTargetOn).
		AblationLatch ablateModuleCountsQueued;
		bool ModuleCountsQueuedOn => Info.HvModuleCountsQueued && HarvesterTargetOn && !ablateModuleCountsQueued.Off(player, AblationIds.HvModuleCountsQueued);

		bool IBotHarvesterCounts.TryGetQueued(out int queued)
		{
			queued = 0;
			if (IsTraitDisabled || !ModuleCountsQueuedOn || !RefreshHarvesterCounts())
				return false;

			queued = harvestersQueued;
			return true;
		}

		HarvesterBotModuleCA harvesterModule;
		int harvesterCountTick = -1;
		int harvesterModuleLookTick = -1;
		int harvestersLive, harvestersQueued, harvesterTarget, harvesterCap;
		int harvesterPlainQuota; // HARV-FIRST-MONEY-01: 2 per plain refinery plus the full quota of each spawner refinery
		int harvesterRefineries;

		// Per harvester type: the queued count we believe in (queue count plus starts the queue has not shown yet) and the tick of its last start. A refresh keeps the cached count while a start
		// younger than HarvesterOrderLatencyTicks is not in the queue yet, so a late outgoing order cannot be forgotten and the cap holds (Sol FIX of HARV-01).
		readonly Dictionary<string, int> harvesterQueuedByType = new(StringComparer.Ordinal);
		readonly Dictionary<string, int> harvesterStartTick = new(StringComparer.Ordinal);

		// The counts, at most once per 25 ticks. Between refreshes every start (NotifyStarted -> HarvesterStarted, CM review) is added to
		// harvestersQueued at once; a completion moves a harvester from queued to live, so the sum stays right; a loss or a cancel only errs high
		// (the cap holds a little early, never late) until the next refresh.
		bool RefreshHarvesterCounts()
		{
			var now = world.WorldTick;
			if (harvesterModule == null && (harvesterModuleLookTick < 0 || now - harvesterModuleLookTick >= 25))
			{
				harvesterModuleLookTick = now; // a conditional module can arm late: looked up again at most every 25 ticks
				harvesterModule = player.PlayerActor.TraitsImplementing<HarvesterBotModuleCA>().FirstEnabledTraitOrDefault();
			}

			if (harvesterModule == null || harvesterModule.Info.HarvesterTypes.Count == 0 || harvesterModule.Info.RefineryTypes.Count == 0)
				return false;

			if (harvesterCountTick >= 0 && now - harvesterCountTick < 25)
				return true;

			harvesterCountTick = now;
			var h = harvesterModule.Info;

			// YURI-HARV-COUNT-01 (row yuri_harv_count_01, owned by the harvester module; USER 12-18): every own Harvester-trait actor counts except spawned slaves,
			// and a standing spawner refinery fills its own quota (a miner is a refinery and its harvesters in one unit). Off = the HarvesterTypes count, as before.
			if (harvesterModule.HarvCountByTraitOn)
				harvestersLive = harvesterModule.CountOwnHarvesters(Math.Max(2, Info.HarvesterTargetPerRefinery));
			else
				harvestersLive = world.ActorsHavingTrait<Harvester>().Count(a => a.Owner == player && !a.IsDead && a.IsInWorld && h.HarvesterTypes.Contains(a.Info.Name));
			var refineries = world.ActorsHavingTrait<Building>().Count(a => a.Owner == player && !a.IsDead && a.IsInWorld && h.RefineryTypes.Contains(a.Info.Name));

			var inQueue = new Dictionary<string, int>(StringComparer.Ordinal);
			foreach (var q in AIUtils.SharedQueues(world))
				if (q.Actor.Owner == player)
					foreach (var i in q.Trait.AllQueued())
						if (h.HarvesterTypes.Contains(i.Item))
							inQueue[i.Item] = inQueue.GetValueOrDefault(i.Item) + 1;

			harvestersQueued = 0;
			harvesterQueuedValue = 0;
			foreach (var type in new HashSet<string>(inQueue.Keys.Concat(harvesterQueuedByType.Keys), StringComparer.Ordinal))
			{
				var effective = HarvesterTarget.EffectiveQueued(inQueue.GetValueOrDefault(type), harvesterQueuedByType.GetValueOrDefault(type),
					now - harvesterStartTick.GetValueOrDefault(type, int.MinValue / 2), Info.HarvesterOrderLatencyTicks);
				harvesterQueuedByType[type] = effective;
				harvestersQueued += effective;
				if (effective > 0)
					harvesterQueuedValue += (long)effective * harvesterModule.HarvesterValueOf(type);
			}

			// the target is the yaml per-refinery number (code default 2; the generic bot sets 4 with cap 5, the USER's value rule of 12-06/12-07), not the harvester module's own HarvestersPerRefinery (3 on generic)
			harvesterRefineries = refineries;
			harvesterTarget = HarvesterTarget.Target(refineries, Info.HarvesterTargetPerRefinery);
			harvesterCap = HarvesterTarget.Cap(refineries, Info.HarvesterTargetPerRefinery, Info.HarvesterCapSlackPerRefinery);

			// HARV-FIRST-MONEY-01: a standing spawner refinery counts as its full quota in harvestersLive (YURI-HARV-COUNT-01), so it counts the same here
			var spawning = harvesterModule.HarvCountByTraitOn ? Math.Min(refineries, harvesterModule.OwnSpawnerRefineries()) : 0;
			harvesterPlainQuota = HarvesterPlan.FirstQuota(refineries - spawning, spawning, Info.HarvesterTargetPerRefinery);

			// HARV-VALUE-02 (row harv_income_edge_01, owned by the harvester module): the plain refineries' target gets the income edge (capped by their cap
			// share); a spawning refinery keeps its quota (its edge is the miner path in the refinery stage). Off = the target above, as before.
			if (harvesterModule.IncomeEdgeOn && !(harvesterModule.ValueTargetOn && refineries > spawning)) // HARV-VALUE-TARGET-01 has the edge in its demanded value
			{
				harvesterTarget = harvesterModule.IncomeEdgeTarget(refineries - spawning, spawning, Info.HarvesterTargetPerRefinery, Info.HarvesterCapSlackPerRefinery);
				harvesterCap = Math.Max(harvesterCap, harvesterTarget);
			}

			// HARV-LOSS-01 (row harv_rebuy_hold_01, owned by the harvester module): while a truck loss holds the rebuy (no safe field, live trucks), no
			// replacement is wanted beyond the live count. Off = the quota as before.
			harvesterModule.NoteLiveHarvesters(harvestersLive);
			if (harvesterModule.RebuyHoldOn())
			{
				harvesterTarget = HarvSafeCA.RebuyHoldCap(harvesterTarget, harvestersLive);
				harvesterCap = Math.Min(harvesterCap, harvesterTarget);
			}

			// HARV-VALUE-TARGET-01 (row harv_value_target_01, owned by the harvester module): with a plain refinery standing the demanded value decides at every site below,
			// not the counts above. Below the norm no plain quota makes a harvester wait. Off, or a spawner economy = the counts.
			harvesterByValue = harvesterModule.TryValueDemand(out harvesterValue);
			if (harvesterByValue)
				harvesterPlainQuota = int.MaxValue;

			return true;
		}

		void HarvesterStarted(string name)
		{
			if (harvesterModule != null && harvesterCountTick >= 0 && harvesterModule.Info.HarvesterTypes.Contains(name))
			{
				harvestersQueued++;
				harvesterQueuedValue += harvesterModule.HarvesterValueOf(name);
				harvesterQueuedByType[name] = harvesterQueuedByType.GetValueOrDefault(name) + 1;
				harvesterStartTick[name] = world.WorldTick;
			}
		}

		// ShouldBuildReject: a harvester type at or above the cap. Not a harvester type, or no harvester module = no opinion.
		bool HarvesterOverCap(string name)
		{
			if (!RefreshHarvesterCounts() || !harvesterModule.Info.HarvesterTypes.Contains(name))
				return false;

			// YARD-LOST-ONE-HARVESTER-01: before the MCV of a lost yard at most one harvester, on every start path that asks this guard. Asked first: it may count again.
			var yardLost = YardLostHarvesterWaits();

			var over = HarvesterPlan.OverCap(harvestersLive, harvestersQueued, harvesterCap);
			if (harvesterByValue)
				over = HarvesterValueMet();

			// MCV-ONLY-FACTORY-01: the slot a held expansion MCV leaves is for armed vehicles, so no harvester above the learned value norm meanwhile (below the norm nothing changes).
			if (harvesterByValue)
				over |= McvOnlyFactoryCA.HarvesterWaits(McvOnlyFactoryHolding, harvesterValue.Live, harvesterQueuedValue, harvesterValue.Norm);

			over |= yardLost;

			HarvesterObserved(HarvesterPlan.SiteCap, harvesterCap, HarvesterPlan.CapVerdict(over));
			return over;
		}

#if CAMEO_DEV_LOGGING
		readonly HarvesterStream harvesterStream = new();
#endif

		// CONSOLIDATE-03 P9 (a), DEV only: the equivalence hash of the unit builder's harvester decisions (HV-PLAN-STREAM, sites 2 and 3). need = the target (site 2) or the cap (site 3).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HarvesterObserved(int site, int need, HarvesterVerdict verdict)
		{
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				harvesterStream.Observe(world.WorldTick, player.ClientIndex, site, harvestersLive, harvestersQueued, harvesterRefineries, need, (int)verdict);
#endif
		}

		int harvesterServeTick = -1;

		// At most one look for a free slot per 25 ticks: with no factory or every slot busy the scan does not repeat every visit.
		void TryServeHarvesterTarget(IBot bot)
		{
			var now = world.WorldTick;
			if (harvesterServeTick == now)
				return;

			var supplyChanged = HarvRequestEventOn && CheckHarvSupply();
			if (!supplyChanged && harvesterServeTick >= 0 && now - harvesterServeTick < 25)
				return;

			if (supplyChanged && harvesterCountTick != now)
				harvesterCountTick = -1;

			harvesterServeTick = now;
			ServeHarvesterTarget(bot, false);
		}

		// early (HARV-EARLY-SLOT-01): the same decision for a top-up slot instead of a free one.
		void ServeHarvesterTarget(IBot bot, bool early)
		{
			if (!RefreshHarvesterCounts())
				return;

			// NW-REGRESS-01 fix 1 (row harv_paygo): a harvester below the target is always due, whatever the bank (the engine pays progressively); HarvesterTargetMinCash is the row-off bar.
			// Recover the last harvester even below the reserve. Further replacements still obey the configured cash floor.
			var due = HarvesterPlan.TargetDue(harvestersLive, harvestersQueued, harvesterTarget, CashLedger.Bank(playerResources),
				HarvPaygoOn ? 0 : Info.HarvesterTargetMinCash, recoverLastHarvester: true);
			due = HarvesterValueDemandCA.FirstStart(harvesterByValue, due, harvesterValue.Live, harvesterQueuedValue, harvesterValue.Norm);
			HarvesterObserved(HarvesterPlan.SiteTarget, harvesterTarget, HarvesterPlan.TargetVerdict(due));
			if (!due)
				HarvValueRow(harvesterValue.Held ? "rebuy_hold" : HarvesterValueMet() ? "met" : "above_norm_by_request", null);

			if (!due)
				return;

			// YARD-RECOVERY-01: with the yard gone the MCV is paid first; the last harvester is still replaced.
			if (harvestersLive > 0 && YardCashHold())
			{
				HarvValueRow("yard_cash_hold", null);
				return;
			}

			// YARD-LOST-ONE-HARVESTER-01: also when the bank covers the MCV, and when no harvester lives, no second one starts before it.
			if (YardLostHarvesterWaits())
			{
				HarvValueRow("yard_lost_one", null);
				return;
			}

			var types = harvesterModule.Info.HarvesterTypes;
			ProductionQueue best = null;
			ActorInfo bestItem = null;
			long queuedRest = 0; // HARV-FIRST-MONEY-01: what the items in the own queues still cost (the engine pays progressively)
			var parallel = HarvRequestEventOn;
			if (parallel)
			{
				harvSlotOffers.Clear();
				if (!early)
					harvSlotWatch.Clear();
			}
			foreach (var pair in AIUtils.SharedQueues(world))
			{
				var queue = pair.Trait;
				if (pair.Actor.Owner == player)
					foreach (var queued in queue.AllQueued())
						queuedRest += Math.Max(0, queued.RemainingCost);

				if (parallel)
				{
					if (pair.Actor.Owner == player && queue.Enabled)
						CollectHarvSupply(queue, types, early);
					continue;
				}

				if (pair.Actor.Owner != player || (early && !HarvTopUpFree(queue)))
					continue;

				if (!early && (!queue.Enabled || PaygoFreeSlots(queue) <= 0)) // CR-009: a slot an earlier start of this visit took is not free (= the live slots with both rows off)
					continue;

				var item = queue.BuildableItems().Where(b => types.Contains(b.Name))
					.OrderBy(b => Cost(queue, b)).ThenBy(b => b.Name, StringComparer.Ordinal).FirstOrDefault();
#if CAMEO_DEV_LOGGING
				if (item != null)
					SpendShadow.For(player)?.NoteHarvesterPrice(queue, Cost(queue, item));
#endif
				if (item != null && (best == null || Cost(queue, item) < Cost(best, bestItem)))
				{
					best = queue;
					bestItem = item;
				}
			}

			if (parallel)
			{
				StartHarvSupply(bot, early, queuedRest);
				return;
			}

			if (best == null && !early && !StartHarvFirstFree(bot))
				HarvValueRow("no_free_queue", null);

			if (best == null)
				return;

			// HARV-FIRST-MONEY-01: at or above the plain quota the harvester starts first only while money is short; otherwise this slot is left to the army mix
			// (the harvester stays buildable through the mix up to the cap). Asked only when a start is due and a slot is free.
			if (Info.HarvesterFirstOnlyWhileMoneyShort && HarvesterPlan.FirstWaits(harvestersLive, harvestersQueued, harvesterPlainQuota,
				CashLedger.Bank(playerResources), queuedRest, Cost(best, bestItem)))
				return;

			AIUtils.BotDebug("AI: {0} decided to build {1}: harvesters {2}+{3} below target {4} (hv_harvester_target).", player, bestItem.Name,
				harvestersLive, harvestersQueued, harvesterTarget);
			bot.QueueOrder(Order.StartProduction(best.Actor, bestItem.Name, 1));
#if CAMEO_DEV_LOGGING
			SpendShadow.For(player)?.Started(this, "unit_builder", "harvester_target", best, bestItem, Cost(best, bestItem), SpendLanes.Units, SpendLane.Income);
#endif
			NotifyStarted(bestItem.Name, best.Info.Type); // counts it in harvestersQueued (HarvesterStarted)
			HarvValueRow("started", bestItem.Name);
			if (HarvPaygoOn || McvPaygoOn)
				PaygoNoteStart(best); // the MCV of this visit takes another slot, and so does the pass's batch (SeedBatchWithPaygoStarts)

			if (early)
				HarvEarlyRow(best, bestItem.Name, "target");
		}
	}
}
