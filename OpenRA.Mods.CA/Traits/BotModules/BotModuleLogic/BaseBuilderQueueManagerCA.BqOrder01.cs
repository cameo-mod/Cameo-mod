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

namespace OpenRA.Mods.CA.Traits
{
	// BQ-ORDER-01 (USER 12-18, PT1217_USER_VS_BOT_01; row bq_order_01). The glue between the Building queue's snapshot and the pure rule BqOrderCA. One machine per bot
	// (baseBuilder.BqOrderMachine), stepped once per Building-queue sweep. It orders nothing and reserves nothing: while a production building is wanted it only keeps the crawl
	// link out of S2b (PipelineExpansionStage) and, in Surplus, opens S8 behind the opening (the PROD-CAP order). Power (S1), the MCV prerequisite and the front defence are untouched.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablateBqOrder;
		bool bqOrderHold;
		IBotLearnedKnobs bqOrderKnobs;
#if CAMEO_DEV_LOGGING
		readonly BotDecisionReasonTracker bqOrderLog = new("bq_order");
#endif

		bool BqOrderOn => baseBuilder.BqOrderArmed && PipelineOn && !ablateBqOrder.Off(player, AblationIds.BqOrder01);

		/// <summary>Steps the hold for this sweep's snapshot; lifts S8 into the PROD-CAP order while the Surplus want is held.</summary>
		void BqOrderUpdate(BaseBuildSnapshot s, List<ActorInfo> buildable, IBotExpansionTargetProvider law)
		{
			bqOrderHold = false;
			if (!BqOrderOn || s.DefenceQueue)
				return;

			var b = baseBuilder.Info;
			var opening = s.OpeningActive;
			var barracks = opening ? OwnedOrQueuedCount(b.BarracksTypes) : 0;
			var barracksBuildable = opening && barracks == 0 && buildable.Any(a => b.BarracksTypes.Contains(a.Name));
			var surplus = false;
			var pending = 0;
			if (!barracksBuildable && EconStateOn)
			{
				pending = PendingProducers();
				// At the unit cap more production is no want (PROD-CAP's own guard, ProdCap01 capBlocks: the lift must not override it).
				surplus = pending == 0 && !(econUnitBuilder != null && econUnitBuilder.IdleAtLimit) && EconGrowthOpen() && buildable.Any(a => a.HasTraitInfo<ProductionInfo>())
					&& !baseBuilder.EconMachine.GrowthKept; // FACTORY-GROWTH-01 (K2): one link hold per Surplus; a Surplus kept open does not start the window again
			}

			var wanted = BqOrderCA.ProductionWanted(opening, barracks, barracksBuildable, surplus, pending);
			var window = RefineryLearn.Resolve(bqOrderKnobs ??= player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault(), BqOrderCA.WindowKnob,
				b.BqOrderWindowTicks, BqOrderCA.MinWindow, BqOrderCA.MaxWindow);
			var machine = baseBuilder.BqOrderMachine;
#if CAMEO_DEV_LOGGING
			var wasHolding = machine.Holding;
			var wasSpent = machine.Spent;
#endif
			bqOrderHold = machine.Step(s.WorldTick, wanted, window);

			// The window counts the time between held reads (a gap over MaxStepTicks counts MaxStepTicks), not game ticks. The lift below also applies with prod_cap_01 off.
			// Surplus only: S8 right behind the opening and open without the tier line (the PROD-CAP order). The opening case needs no lift, S3 builds the barracks once the link is out of S2.
			if (bqOrderHold && surplus)
			{
				s.ProdCapShort = true;
				prodCapShortSweep = true;
			}

#if CAMEO_DEV_LOGGING
			if (wasHolding != machine.Holding || wasSpent != machine.Spent)
				BqOrderLogRow(s.WorldTick, machine, barracksBuildable ? "first_barracks" : surplus ? "surplus_production" : "none", window, law?.WantedLinkBuilding);
#endif
		}

		/// <summary>The S2b wants of this sweep: the planner's order, the crawl link left out while the hold is on (or a tier doctrine is short of cash, DOCTRINE-FINISH-01).</summary>
		IReadOnlyList<string> BqOrderWants(IReadOnlyList<string> wants, IBotExpansionTargetProvider law) =>
			bqOrderHold || baseBuilder.TierFinishHolds() ? BqOrderCA.WithoutLink(wants, law.WantedLinkBuilding, law.WantedMcvPrerequisite, law.WantedFrontDefence) : wants;

#if CAMEO_DEV_LOGGING
		// DEV only: one row on every change of the hold (start, spent, end) with the want that caused it and the learned window.
		void BqOrderLogRow(int now, BqOrderMachine machine, string want, int window, string link)
		{
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			var verdict = machine.Holding ? "hold_link" : machine.Spent ? "window_spent" : "released";
			var line = bqOrderLog.Note(now, "base_builder", Array.IndexOf(world.Players, player), verdict);
			if (line == null)
				return;

			sink.Commit(line.Str("want", want).Int("held_ticks", machine.HeldTicks).Int("window_ticks", window).Int("pending_producers", PendingProducers())
				.Str("link", link ?? ""));
		}
#endif
	}
}
