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
	// PROD-FIX-01 (PT1213_PROD_AUDIT_01; USER 12-14 "pick intelligently what to spend money on depending on the situation", "like a state machine"; row econ_state_01).
	// The glue between the planner and the pure rule EconStateCA. One machine per bot (baseBuilder.EconMachine); whichever queue manager sweeps first after
	// EconStateCA.SampleTicks samples it, so the cost is one pass over the player's production queues per SampleTicks, never per tick and never per candidate.
	// The machine only CLOSES S8 and S10 and the rescue's non-power picks outside Surplus; it orders nothing and holds no cash (no reserve, no full-cost test).
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablateEconState;
		IBotLearnedKnobs econKnobs;
		UnitBuilderBotModuleCA econUnitBuilder;
		string[] econUnitQueues;
		bool econResolved;
		readonly List<EconStateCA.QueueRead> econQueueReads = new();
		readonly BotDecisionReasonTracker econStateLog = new("econ_state");

		bool EconStateOn => baseBuilder.EconStateArmed && PipelineOn && !ablateEconState.Off(player, AblationIds.EconState01);

		/// <summary>Whether a NEW production or tech building may start on this sweep: only in Surplus. Row off = true (today). Samples the machine when due.</summary>
		bool EconGrowthOpen()
		{
			if (!EconStateOn)
				return true;

			EconStateUpdate();
			return EconStateCA.GrowthOpen(baseBuilder.EconMachine.Current.State);
		}

		void EconStateUpdate()
		{
			var machine = baseBuilder.EconMachine;
			var now = world.WorldTick;
			if (!machine.SampleDue(now) || playerResources == null)
				return;

#if CAMEO_DEV_LOGGING
			var econWatch = System.Diagnostics.Stopwatch.StartNew();
#endif
			if (!econResolved)
			{
				econKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				econUnitBuilder = player.PlayerActor.TraitsImplementing<UnitBuilderBotModuleCA>().FirstEnabledTraitOrDefault();
				econUnitQueues = econUnitBuilder?.Info.UnitQueues;
				econResolved = true;
			}

			var b = baseBuilder.Info;
			var policy = new EconStateCA.Policy(
				RefineryLearn.Resolve(econKnobs, EconStateCA.WindowKnob, b.EconWindowTicks, EconStateCA.MinWindow, EconStateCA.MaxWindow),
				RefineryLearn.Resolve(econKnobs, EconStateCA.DwellKnob, b.EconDwellTicks, EconStateCA.MinDwell, EconStateCA.MaxDwell),
				RefineryLearn.Resolve(econKnobs, EconStateCA.GraceKnob, b.EconGraceTicks, EconStateCA.MinGrace, EconStateCA.MaxGrace),
				RefineryLearn.Resolve(econKnobs, EconStateCA.SurplusEnterKnob, b.EconSurplusEnterRise, 0, EconStateCA.MaxCredits),
				RefineryLearn.Resolve(econKnobs, EconStateCA.SurplusExitKnob, b.EconSurplusExitDrop, 0, EconStateCA.MaxCredits),
				RefineryLearn.Resolve(econKnobs, EconStateCA.StarveEnterKnob, b.EconStarveEnterIncome, 0, EconStateCA.MaxCredits),
				RefineryLearn.Resolve(econKnobs, EconStateCA.StarveExitKnob, b.EconStarveExitIncome, 0, EconStateCA.MaxCredits),
				RefineryLearn.Resolve(econKnobs, EconStateCA.GrowthMaxClosedKnob, b.EconGrowthMaxClosedTicks, EconStateCA.MinGrowthMaxClosed, EconStateCA.MaxGrowthMaxClosed),
				EconHeadroomOn ? RefineryLearn.Resolve(econKnobs, EconStateCA.HeadroomEnterKnob, b.EconHeadroomEnterPermille, EconStateCA.MinHeadroomEnter, EconStateCA.MaxHeadroomEnter) : 0,
				EconHeadroomOn ? RefineryLearn.Resolve(econKnobs, EconStateCA.HeadroomExitKnob, b.EconHeadroomExitPermille, EconStateCA.MinHeadroomExit, EconStateCA.MaxHeadroomEnter) : 0,
				RefineryLearn.Resolve(econKnobs, EconStateCA.HeadroomPendingWeightKnob, b.EconHeadroomPendingWeightPermille, 0, EconStateCA.MaxHeadroomPendingWeight),
				RefineryLearn.ResolveHeadroomGrace(econKnobs, b.EconHeadroomGraceTicks, b.EconWindowTicks)).Clamped();

			var busy = EconUnitQueuesBusy(machine, now, policy.WindowTicks);
			var reading = machine.Sample(now, CashLedger.Bank(playerResources), CashLedger.Earned(playerResources), busy, policy.WindowTicks, EconHeadroomRead(policy));
			var before = machine.Current;
			machine.ProducersShort = EconStateCA.HeadroomOpens(policy, reading, now); // RICH-INCOME-01
			var changed = machine.Step(policy, reading, now);
#if CAMEO_DEV_LOGGING
			EconHeadroomLogRow(policy, reading, now); // PROD-OPENER-01, DEV only
			EconSampleCostLog(econWatch.Elapsed.TotalMilliseconds);
#endif
			if (changed)
				EconStateLog(before, machine.Current, reading);
		}

		/// <summary>
		/// Every unit queue the unit builder actually serves is busy (EconStateMachine.ServedQueuesBusy): a queue type that held no item within the window, or has
		/// nothing buildable, is idle by design and does not count. At the unit builder's idle limit the queues count as busy (they cannot spend by design).
		/// Own enabled queues of the unit builder's UnitQueues only. BuildableItems is asked only for an empty queue.
		/// </summary>
		bool EconUnitQueuesBusy(EconStateMachine machine, int now, int windowTicks)
		{
			if (econUnitQueues == null || econUnitQueues.Length == 0)
				return false;

			if (econUnitBuilder != null && econUnitBuilder.IdleAtLimit)
				return true;

			econQueueReads.Clear();
			foreach (var q in AIUtils.SharedQueues(world))
			{
				if (q.Actor.Owner != player || !q.Trait.Enabled || Array.IndexOf(econUnitQueues, q.Trait.Info.Type) < 0)
					continue;

				var queued = q.Trait.AllQueued().Any();
				econQueueReads.Add(new EconStateCA.QueueRead(q.Trait.Info.Type, queued, !queued && q.Trait.BuildableItems().Any()));
			}

			return machine.ServedQueuesBusy(now, windowTicks, econQueueReads);
		}

		/// <summary>A start was ordered: when it is a growth start (S8 or S10, or a non-power rescue pick) the Surplus token is spent (no burst).</summary>
		void EconGrowthStarted(ActorInfo started, BaseBuildStage stage, bool rescued)
		{
			if (!EconStateOn || baseBuilder.Info.PowerTypes.Contains(started.Name))
				return;

			if (stage != BaseBuildStage.S8ProductionCycle && stage != BaseBuildStage.S10Fractions && !rescued)
				return;

			if (FactoryGrowthKeeps(started)) // FACTORY-GROWTH-01: free money still covers more growth, so Surplus stays open (its own exits apply)
				return;

			var machine = baseBuilder.EconMachine;
			var before = machine.Current;
			if (machine.Spend(world.WorldTick))
				EconStateLog(before, machine.Current, default, started.Name);
		}

		// DEV only (the decision sink is off in a release build): every state change with its reason and the reading it came from.
		void EconStateLog(EconStateCA.Result before, EconStateCA.Result after, EconStateCA.Reading reading, string started = null)
		{
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			var line = econStateLog.Note(world.WorldTick, "base_builder", Array.IndexOf(world.Players, player), before.State + ">" + after.State, true);
			if (line == null)
				return;

			sink.Commit(line.Str("reason", after.Reason ?? "").Str("started", started ?? "").Long("bank_rise", reading.BankRise).Long("income", reading.Income)
				.Bool("queues_busy", reading.AllQueuesBusy).Bool("full_window", reading.FullWindow).Int("span", reading.SpanTicks)
				.Int("closed_since", after.ClosedSinceTick).Int("bank", CashLedger.Bank(playerResources)));
		}

#if CAMEO_DEV_LOGGING
		int econSamples;
		long econSampleUsTotal;
		int econSampleUsMax;

		// DEV only (F4 of Sonnet a94933f4): the cost of one due sample (knob resolve, queue read, ring, step), in microseconds. Budget: under 5 ms per call after
		// tick 10 (PERF RULE 11-30). One row per new per-bot maximum and one summary row every EconSampleSummaryEvery samples, so the log stays small.
		const int EconSampleSummaryEvery = 120;

		void EconSampleCostLog(double milliseconds)
		{
			var us = (int)Math.Min(int.MaxValue, Math.Round(milliseconds * 1000));
			econSamples++;
			econSampleUsTotal += us;
			var newMax = us > econSampleUsMax;
			if (newMax)
				econSampleUsMax = us;

			if (!newMax && econSamples % EconSampleSummaryEvery != 0)
				return;

			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled != true)
				return;

			sink.Commit(BotDecisionLine.Begin("econ_state_perf", world.WorldTick, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player)).Int("us", us).Int("max_us", econSampleUsMax)
				.Int("samples", econSamples).Long("total_us", econSampleUsTotal).Bool("new_max", newMax));
		}
#endif
	}
}
