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
using System.IO;
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// CONSOLIDATE-03 P4 (Opus FINISH-01, Sol RULE_CONFLICT_MAP_01 item 4): the ONE place that answers "is power short" and "does this building fit the power".
	// Before, the required margin (minimumExcessPower), the admission floor (ScaledBaseMinimumExcessPower) and six emergency comparisons were separate formulas.
	// Pure integer maths, no state: the same inputs give the same answer, so the order stream is unchanged when the P4 rows are off.
	public static class PowerArbiter
	{
		public readonly record struct Assessment(int ProjectedSupply, int ProjectedDemand, int TargetSupply, int ImmediateSupply, int ImmediateDemand)
		{
			public int ProjectedExcess => ProjectedSupply - ProjectedDemand;
			public int ImmediateExcess => ImmediateSupply - ImmediateDemand;
			public bool BelowTarget => ProjectedSupply < TargetSupply;
			public bool ImmediateShortage(int requiredExcess) => ImmediateExcess < requiredExcess;
			public bool ImmediateShortageAfter(int eligibleSupply) => (long)ImmediateSupply + Math.Max(0, eligibleSupply) < ImmediateDemand;
			// A plant is indivisible: if every available plant overshoots the remaining gap, one plant may close the shortage.
			// A progressing rescue queue may restore a real outage despite stalled projected plants. Eligible accepted plants
			// reduce the immediate deficit by their net output; they are not an all-or-nothing veto.
			public bool AdmitsPlant(int amount, bool immediateShortageRescue = false, int eligiblePlantCoverage = 0) => amount > 0
				&& (BelowTarget || (immediateShortageRescue && ImmediateShortageAfter(eligiblePlantCoverage)));
		}

		/// <summary>The sites that ask (the DEV stream row and its hash name them).</summary>
		public const int SiteS1 = 1, SiteOverride = 2, SiteEssential = 3, SiteModeBias = 4, SiteAdmit = 5, SiteRecovery = 6, SiteBlocked = 7;
		public const string FactorKnob = "power.target_factor";
		public const string MarginKnob = "power.target_margin";
		public const int MinFactorPermille = 1000;
		public readonly record struct ReadyQueueClockKey(uint ProducerId, int QueueIndex, int ItemIndex, string Item);

		public static MiniYamlNode SaveReadyQueueClocks(IEnumerable<KeyValuePair<ReadyQueueClockKey, int>> clocks)
		{
			var entries = clocks.OrderBy(entry => entry.Key.ProducerId)
				.ThenBy(entry => entry.Key.QueueIndex)
				.ThenBy(entry => entry.Key.ItemIndex)
				.ThenBy(entry => entry.Key.Item, StringComparer.Ordinal)
				.Select(entry => new MiniYamlNode("Queue", "", new List<MiniYamlNode>
				{
					new("ProducerId", FieldSaver.FormatValue(entry.Key.ProducerId)),
					new("QueueIndex", FieldSaver.FormatValue(entry.Key.QueueIndex)),
					new("ItemIndex", FieldSaver.FormatValue(entry.Key.ItemIndex)),
					new("Item", FieldSaver.FormatValue(entry.Key.Item)),
					new("ReadySinceTick", FieldSaver.FormatValue(entry.Value))
				})).ToList();

			return entries.Count > 0 ? new MiniYamlNode("PowerReadyQueueClocks", "", entries) : null;
		}

		public static void RestoreReadyQueueClocks(MiniYamlNode node, IDictionary<ReadyQueueClockKey, int> clocks)
		{
			clocks.Clear();
			if (node == null)
				return;

			foreach (var queueNode in node.Value.Nodes)
			{
				var fields = queueNode.Value.ToDictionary();
				var key = new ReadyQueueClockKey(
					FieldLoader.GetValue<uint>("ProducerId", fields["ProducerId"].Value),
					FieldLoader.GetValue<int>("QueueIndex", fields["QueueIndex"].Value),
					FieldLoader.GetValue<int>("ItemIndex", fields["ItemIndex"].Value),
					FieldLoader.GetValue<string>("Item", fields["Item"].Value));
				var readySinceTick = FieldLoader.GetValue<int>("ReadySinceTick", fields["ReadySinceTick"].Value);
				if (key.QueueIndex < 0 || key.ItemIndex < 0 || string.IsNullOrEmpty(key.Item) || !clocks.TryAdd(key, readySinceTick))
					throw new InvalidDataException("Invalid or duplicate ready power queue save state.");
			}
		}

		public static int TargetSupply(int demand, int factorPermille, int margin)
		{
			var safeDemand = Math.Max(0, demand);
			var factor = Math.Max(MinFactorPermille, factorPermille);
			var safeMargin = Math.Max(0, margin);
			var proportional = ((long)safeDemand * factor + 999) / 1000;
			var additive = (long)safeDemand + safeMargin;
			return (int)Math.Min(int.MaxValue, Math.Max(proportional, additive));
		}

		public const int HardFloorFactorPermille = 1200;
		public const int HardFloorMargin = 200;

		static Int128 HardFloorRequired(Int128 demand, int factorPermille, int margin, int minimumMargin)
		{
			var proportional = (demand * Math.Max(HardFloorFactorPermille, factorPermille) + 999) / 1000;
			var additive = demand + Math.Max(Math.Max(0, minimumMargin), margin);
			return Int128.Max(proportional, additive);
		}

		public static long HardFloorTarget(long demand, int factorPermille, int margin) =>
			HardFloorTarget(demand, factorPermille, margin, HardFloorMargin);

		public static long HardFloorTarget(long demand, int factorPermille, int margin, int minimumMargin) =>
			(long)Int128.Min(long.MaxValue, HardFloorRequired(Math.Max(0, demand), factorPermille, margin, minimumMargin));

		public static bool HardFloorAdmits(long supply, long demand, long candidateSupply, long candidateDemand, int factorPermille, int margin) =>
			HardFloorAdmits(supply, demand, candidateSupply, candidateDemand, factorPermille, margin, HardFloorMargin);

		public static bool HardFloorAdmits(long supply, long demand, long candidateSupply, long candidateDemand, int factorPermille, int margin, int minimumMargin) =>
			supply >= 0 && demand >= 0 && candidateSupply >= 0 && candidateDemand >= 0
			&& (Int128)supply + candidateSupply >= HardFloorRequired((Int128)demand + candidateDemand, factorPermille, margin, minimumMargin);

		public static bool HardFloorAtOrBelow(long supply, long demand, int factorPermille, int margin) =>
			HardFloorAtOrBelow(supply, demand, factorPermille, margin, HardFloorMargin);

		public static bool HardFloorAtOrBelow(long supply, long demand, int factorPermille, int margin, int minimumMargin) =>
			supply >= 0 && demand >= 0 && supply <= HardFloorRequired(demand, factorPermille, margin, minimumMargin);
		// A plant must improve the signed margin after its own draw. At equality the
		// start gate may use that improvement to open headroom for the next load.
		public static bool HardFloorImproves(long supply, long demand, long candidateSupply, long candidateDemand,
			int factorPermille, int margin, bool allowAtTarget = false) =>
			HardFloorImproves(supply, demand, candidateSupply, candidateDemand, factorPermille, margin, HardFloorMargin, allowAtTarget);

		public static bool HardFloorImproves(long supply, long demand, long candidateSupply, long candidateDemand,
			int factorPermille, int margin, int minimumMargin, bool allowAtTarget = false)
		{
			if (supply < 0 || demand < 0 || candidateSupply <= 0 || candidateDemand < 0)
				return false;

			var before = HardFloorRequired(demand, factorPermille, margin, minimumMargin);
			if (supply > before || (supply == before && !allowAtTarget))
				return false;

			var after = HardFloorRequired((Int128)demand + candidateDemand, factorPermille, margin, minimumMargin);
			return candidateSupply > after - before;
		}

		public static (long Supply, long Demand) PowerChange(ActorInfo item)
		{
			long supply = 0;
			long demand = 0;
			foreach (var power in item.TraitInfos<PowerInfo>())
			{
				if (!power.EnabledByDefault)
					continue;

				if (power.Amount > 0)
					supply += power.Amount;
				else
					demand -= (long)power.Amount;
			}

			return (supply, demand);
		}

		public static Assessment Assess(int projectedSupply, int projectedDemand, int factorPermille, int margin, int immediateSupply, int immediateDemand) =>
			new(projectedSupply, projectedDemand, TargetSupply(projectedDemand, factorPermille, margin), immediateSupply, immediateDemand);

		public static bool QueueHeadCanProgress(ProductionQueue queue, ProductionItem item, PlayerResources resources)
		{
			return item != null && item.Started && QueueHeadCanStart(queue, item, resources);
		}

		/// <summary>Whether an accepted current head can start or continue; READY items are handled as outstanding commitments by the caller.</summary>
		public static bool QueueHeadCanStart(ProductionQueue queue, ProductionItem item, PlayerResources resources)
		{
			if (queue == null || item == null || resources == null || !queue.Enabled || item.Paused || queue.CurrentItem() != item)
				return false;

			if (item.Done)
				return false;

			// R1: the cash the engine's NEXT Tick draws. RemainingTime == 1 is not "unstarted" (the old test made the first frame of an unstarted pay-as-you-go plant cost its WHOLE
			// price, a cash gate against the no-saving rule): an unstarted item first takes its real build time and draws nothing. One reading for every reader: QueueForecastCA.
			return QueueForecastCA.CanAdvance(queue, item, CashLedger.Bank(resources));
		}

		/// <summary>POWER-QUEUED-SVC-01 (row power_queued_svc_01): a queued plant adds to the projected supply only while its queue can progress: enabled, with a live producer, and its head not on hold. A stuck queued plant does not block a new plant. Off = every queued plant counts, as before.</summary>
		public static bool QueuedPlantCountsTowardProjection(bool queueEnabled, bool producerAlive, bool headOnHold) => queueEnabled && producerAlive && !headOnHold;

		/// <summary>How much an eligible accepted plant can cover an immediate deficit; an unplaceable READY item expires after a bounded grace period.</summary>
		public static int EligibleRescueCoverage(int amount, bool ready, int readyAgeTicks, bool startableHead, int readyGraceTicks) => amount > 0
			&& (startableHead || (ready && readyAgeTicks >= 0 && readyAgeTicks <= readyGraceTicks)) ? amount : 0;

		/// <summary>The required surplus margin: Min plus Increment per Threshold buildings, clamped to Max, the BASE-13 cap (pb_power_margin_cap), then the build-order power_margin knob.</summary>
		public static int Required(int min, int max, int increment, int threshold, int buildings, bool capOn, int cap, int knobMilli)
		{
			var bonus = increment * (buildings / threshold.Clamp(1, int.MaxValue));
			var margin = (min + bonus).Clamp(min, max);
			margin = BaseFix01CA.CapPowerMargin(capOn, margin, min, cap);
			return BotBuildOrderKnobs.Scale(margin, knobMilli);
		}

		/// <summary>The admission floor of a candidate building: the base margin scaled by the power_margin knob, plus the BP-2 radar reserve.</summary>
		public static int Floor(int min, int knobMilli, int radarReserve) => BotBuildOrderKnobs.Scale(min, knobMilli) + radarReserve;

		/// <summary>The surplus every test reads: the current excess, plus the power of the plants in production when the forecast is armed (an in-flight plant already answers the shortage).</summary>
		public static int Effective(int excess, int inFlight, bool forecastOn) => forecastOn ? excess + inFlight : excess;

		/// <summary>The one emergency predicate: a power manager and a surplus under the required margin.</summary>
		public static bool Short(bool hasManager, int excess, int required) => hasManager && excess < required;

		/// <summary>The candidate admission predicate: the building's own power plus the surplus reaches the floor (no manager: always).</summary>
		public static bool Admits(bool hasManager, int candidatePower, int excess, int floor) => !hasManager || candidatePower + excess >= floor;

		/// <summary>ARMYMEN-POWER-EXIT-01: the pick draws nothing and nothing live or queued draws, so the player cannot be short of power.</summary>
		public static bool NothingDraws(long candidateDrain, long totalDrain) => candidateDrain <= 0 && totalDrain <= 0;
	}

	public interface IBotPowerAssessment
	{
		bool PowerTargetArmed { get; }
		PowerArbiter.Assessment PowerAssessment { get; }
		int ProjectedPowerSupply { get; }
		int ProjectedPowerDemand { get; }
		int ProjectedPowerTarget { get; }
		int ProjectedExcessPower { get; }
		bool PowerPlantFitsTarget(ActorInfo plant, bool immediateShortageRescue = false);
	}
}
