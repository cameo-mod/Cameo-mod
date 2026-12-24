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
	// RICH-BANK-01 (row rich_bank_production_01): the wiring of RichBankCA into the staged planner. The bank test and the queue scan are PROD-CAP-01's own (one read per
	// ProdCapScanTicks). It names production buildings only: S8 offers them, and S2 offers them ahead of a further refinery of a served field. Nothing is held for them.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablateRichBank;
		readonly List<RichBankCA.Queue> richBankQueues = new();
		IReadOnlyList<string> richBankWants;
		bool richBankLift;
#if CAMEO_DEV_LOGGING
		readonly BotDecisionReasonTracker richBankLog = new("rich_bank");
#endif

		bool RichBankOn => baseBuilder.RichBankArmed && ProdCapOn && !ablateRichBank.Off(player, AblationIds.RichBank01);

		/// <summary>RICH-INCOME-01: income plus bank is above what the busy unit queues spend (the headroom rule of EconStateCA, read at the last economy sample). Not at the unit limit: a factory is useless there.
		/// Not before two refineries stand or are queued (USER order: the second refinery before the second production building of a type).
		/// </summary>
		bool RichBankIncomeShort => baseBuilder.EconMachine.ProducersShort && prodCapUnitBuilder?.IdleAtLimit != true
			&& RichBankCA.HasFirstTwoRefineries(baseBuilder.RefineryCountWithQueued());

		// Called once per queue of the PROD-CAP-01 scan. Only queues that make units count: an idle upgrade queue is no free factory.
		void RichBankNote(ProductionQueue queue, ProductionItem item)
		{
			if (!RichBankOn)
				return;

			if (item == null)
			{
				if (queue.BuildableItems().Any(a => a.HasTraitInfo<IMoveInfo>()))
					richBankQueues.Add(new RichBankCA.Queue(queue.Info.Type, false, 0));
			}
			else if (world.Map.Rules.Actors.TryGetValue(item.Item, out var info) && info.HasTraitInfo<IMoveInfo>())
				richBankQueues.Add(new RichBankCA.Queue(queue.Info.Type, true, ProdCapCA.RateMilli(item.TotalCost, QueueForecastCA.TotalTicks(queue, item))));
		}

		/// <summary>
		/// Names the production buildings of this sweep. When the ordinary production cycle is closed (its source or its stage), opens S8 for them alone, at its normal place in the walk.
		/// When the cycle is open anyway nothing is opened or closed: S8 offers them first and then every other type, as before.
		/// </summary>
		void RichBankUpdate(BaseBuildSnapshot s, ProductionQueue queue, List<ActorInfo> buildable, IBotExpansionTargetProvider law)
		{
			richBankWants = null;
			richBankLift = false;
			if (s.DefenceQueue || !RichBankOn)
				return;

			// RICH-INCOME-01: a bot that spends its income as it comes has no large bank, so the bank test alone never saw it as rich (packaged 3v4 of 12-23: no free slot in 143).
			if (RichBankCA.Open(prodCapFactoryShort || RichBankIncomeShort, s.OpeningActive, s.EconGrowthOpen, PendingProducers()))
				richBankWants = RichBankCA.Wants(RichBankProducers(buildable), richBankQueues);

			if (LostProducerOn)
				s.LostProducers = LostProducerWants(buildable);
			if (s.LostProducers != null)
				richBankWants = richBankWants == null ? s.LostProducers
					: s.LostProducers.Concat(richBankWants).Distinct(StringComparer.Ordinal).ToArray();

			s.RichProducers = richBankWants;

			// The SUSTAINED order walks S8 ahead of the refineries of S7, so there the lift asks the same two refinery facts as the S2 slot.
			if (richBankWants != null
				&& !RichBankCA.CycleOpen(CycleOn || SustainedActive || prodCapShortSweep, s.ProdCapShort, s.TierLine, s.Bank)
				&& (!SustainedActive || RichBankRefineryYields(queue, law)))
			{
				s.RichOpen = true;
				prodCapShortSweep = true; // the source of S8 asks this flag
				richBankLift = true;
			}

			RichBankObserved(s.Bank);
		}

		// The land types of S8 (same limits, same counts, same cycle order) with the queue types they produce.
		List<RichBankCA.Producer> RichBankProducers(List<ActorInfo> buildable)
		{
			var candidates = OverflowProductionCandidates(buildable, null, false);
			var counted = candidates.Select(c => (c.Name, playerBuildings.Count(a => a.Info.Name == c.Name)
				+ (baseBuilder.BuildingsBeingProduced.TryGetValue(c.Name, out var producing) ? producing : 0))).ToList();

			var producers = new List<RichBankCA.Producer>(candidates.Count);
			foreach (var name in CycleProductionCA.Order(counted, lastCycledProduction))
				producers.Add(new RichBankCA.Producer(name, world.Map.Rules.Actors[name].TraitInfos<ProductionInfo>().SelectMany(p => p.Produces).ToHashSet(StringComparer.Ordinal)));

			return producers;
		}

		/// <summary>Whether the next refinery yields to a wanted building. Both facts are read here, whatever other row is armed; without a planner the field is unknown and it does not.</summary>
		bool RichBankRefineryYields(ProductionQueue queue, IBotExpansionTargetProvider law) =>
			RichBankCA.RefineryYields(baseBuilder.RefineryCountWithQueued(), law == null || law.ReachedFieldUnserved(law.RefineryHandoffYard(queue.Actor.ActorID, out _)));

		/// <summary>Whether this S2 refinery lets the wanted buildings go first. A power plant in the refinery's place never yields.</summary>
		bool RichBankGoesFirst(ProductionQueue queue, ActorInfo refinery, BaseBuildSnapshot s, IBotExpansionTargetProvider law) =>
			s.RichProducers != null && baseBuilder.Info.RefineryTypes.Contains(refinery.Name) && RichBankRefineryYields(queue, law);

		// DEV only: one row when the first wanted building changes, none again when the want ends.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RichBankObserved(long bank)
		{
#if CAMEO_DEV_LOGGING
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			var line = richBankLog.Note(world.WorldTick, "base_builder", Array.IndexOf(world.Players, player), richBankWants?[0] ?? "none");
			if (line == null)
				return;

			sink.Commit(line.Str("queue", Category).Int("bank", (int)Math.Min(int.MaxValue, bank)).Bool("lift", richBankLift).Bool("bank_short", prodCapFactoryShort).Bool("income_short", RichBankIncomeShort)
				.Int("wants", richBankWants?.Count ?? 0).Int("unit_queues", richBankQueues.Count).Int("idle", richBankQueues.Count(q => !q.Busy)));
#endif
		}
	}
}
