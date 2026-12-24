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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// HARV-VALUE-TARGET-01 (row harv_value_target_01): the harvester module is the one owner of the demanded harvester value. Its own request path and the unit
	// builder's first start, request guard and cap all ask it.
	public partial class HarvesterBotModuleCA
	{
		/// <summary>Norm = what is built first; Demand = the norm or the income edge above it; Live = the value of the own bought harvesters. All in credits.</summary>
		public readonly record struct ValueDemand(long Norm, long Demand, long Live, bool Held);

		AblationLatch ablateValueTarget;

		/// <summary>The row is on. It needs the value cap (the learned value per refinery) and the count by trait (the spawner refineries).</summary>
		public bool ValueTargetOn => Info.HarvesterValueTarget && HarvRefineryCapOn && HarvCountByTraitOn && !ablateValueTarget.Off(player, AblationIds.HarvValueTarget01);

		/// <summary>The value of one harvester of this type: its build price.</summary>
		public int HarvesterValueOf(string name) =>
			HarvesterValueDemandCA.ValueOf(world.Map.Rules.Actors.TryGetValue(name, out var info) ? info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0 : 0);

		/// <summary>
		/// The demanded value now. False = the count rules serve: the row is off, or no plain refinery stands (no refinery at all, or a spawner economy, whose
		/// miners keep their own rule).
		/// </summary>
		public bool TryValueDemand(out ValueDemand demand)
		{
			demand = default;
			if (!ValueTargetOn)
				return false;

			var plain = -OwnSpawnerRefineries();
			foreach (var a in refineries.Actors)
				if (!a.IsDead && a.IsInWorld)
					plain++;

			if (plain <= 0)
				return false;

			long live = 0;
			foreach (var a in world.ActorsHavingTrait<Harvester>())
				if (a.Owner == player && !a.IsDead && a.IsInWorld && HarvesterProducersCA.CountsAsHarvester(a.Info))
					live += HarvesterValueDemandCA.ValueOf(a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0);

			var norm = HarvesterValueDemandCA.Norm(HarvesterValuePerRefineryNow(), plain);
			var wanted = IncomeEdgeOn ? HarvesterValueDemandCA.Demand(norm, EnemyHarvesterValue(), EdgeMargin()) : norm;
			var hold = RebuyHoldOn();
			demand = new ValueDemand(HarvesterValueDemandCA.Held(norm, live, hold), HarvesterValueDemandCA.Held(wanted, live, hold), live, hold);
			return true;
		}

		// LEARN-SIGNAL-PRODUCERS-02: the DEV build reads the docks at this decision (HarvesterBotModuleCA.LearnNorm.cs); release has no body.
		partial void LearnValueLook(ValueDemand demand, long queued);

		// ProduceHarvesters with the row on: one more harvester may be requested. The hold is recorded like the value cap's.
		bool ValueDemandAdmits(ValueDemand demand, int numHarvesters, int limit)
		{
			long queued = 0;
			foreach (var counts in harvesterCounts)
				if (counts.TryGetQueuedValue(out queued))
					break;

			LearnValueLook(demand, queued);
			harvCapEvaluated = true;
			harvCapLast = (int)Math.Min(int.MaxValue, demand.Demand);
			harvCapValueLast = (int)Math.Min(int.MaxValue, demand.Live + queued);
			harvCapPerRefineryLast = HarvesterValuePerRefineryNow();
			harvCapStandingLast = 0;
			foreach (var a in refineries.Actors)
				if (!a.IsDead && a.IsInWorld)
					harvCapStandingLast++;

			if (HarvesterValueDemandCA.Due(demand.Live, queued, demand.Demand))
				return true;

			RecordHarvesterChange("harvester_cap_hold", demand.Held ? "rebuy_hold" : "value_demand_met", numHarvesters, limit);
			return false;
		}
	}
}
