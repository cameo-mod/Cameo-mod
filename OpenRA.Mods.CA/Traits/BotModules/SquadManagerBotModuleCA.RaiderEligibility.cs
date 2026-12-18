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
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCA
	{
		// RAIDER-ELIG-01 (rank 389, switch row raider_ceiling): the fixed guerrilla list is retired. A unit is a guerrilla
		// raider when the derived roles (IBotUnitRoles, the Cameo classifier) give it Skirmisher and it is mobile ground:
		// not a building, not aircraft, not naval. ClassifyRoles never gives an aircraft Skirmisher (the aircraft branch
		// returns first), so no flyer is a raider. Expected role outcome for flyers, pinned in RaiderEligibilityTest:
		// Gunship, Fighter or Bomber, never Skirmisher, never Scout.
		internal bool IsGuerrillaRaider(ActorInfo ai)
		{
			if (ai == null || !ai.HasTraitInfo<MobileInfo>() || ai.HasTraitInfo<BuildingInfo>() || ai.HasTraitInfo<AircraftInfo>())
				return false;

			if (ai.TraitInfoOrDefault<MobileInfo>()?.Locomotor == "naval")
				return false;

			return ActorRoles is { } roles && roles.TryGetValue(ai.Name, out var set) && set.Contains(BotUnitRole.Skirmisher);
		}

		// The learned share (permille) of the median buildable ground unit cost. The Info prior serves with no provider or no learned value.
		const string RaiderCeilingKnob = "raid.guerrilla_cost_ceiling_permille";

		IBotLearnedKnobs raiderCeilingKnobs;
		bool raiderCeilingKnobsResolved;

		// The raider ceiling has its own ablation latch. Row off = no ceiling; the derived eligibility is never switched.
		AblationLatch ablateRaiderCeiling;

		readonly List<CensusCandidate> raiderPoolScratch = new();
		int raiderCeiling = int.MaxValue;
		int raiderCeilingTick = -RaiderPickIntervalTicks;

		internal bool RaiderCeilingOn => Info.RaiderCeilingOn && !ablateRaiderCeiling.Off(Player, AblationIds.RaiderCeiling);

		// The ceiling in force now (int.MaxValue = no exclusion). Refreshed at most once per RaiderPickIntervalTicks, so no census walk runs per unit.
		internal int RaiderCostCeiling()
		{
			if (!RaiderCeilingOn)
				return int.MaxValue;

			var now = World.WorldTick;
			if (now - raiderCeilingTick < RaiderPickIntervalTicks)
				return raiderCeiling;

			raiderCeilingTick = now;
			raiderCeiling = ComputeRaiderCeiling();
			return raiderCeiling;
		}

		// The median valued cost of the buildable mobile ground pool (distinct names; a free unit is not in it), times the learned permille.
		// An empty pool gives int.MaxValue. Even counts take the lower median.
		int ComputeRaiderCeiling()
		{
			raiderPoolScratch.Clear();
			Census?.TryCandidates(ai => ai.HasTraitInfo<MobileInfo>() && !ai.HasTraitInfo<BuildingInfo>() && !ai.HasTraitInfo<AircraftInfo>()
				&& ai.TraitInfoOrDefault<MobileInfo>()?.Locomotor != "naval", raiderPoolScratch);

			var seen = new HashSet<string>(StringComparer.Ordinal);
			var costs = new List<int>();
			foreach (var candidate in raiderPoolScratch)
			{
				var cost = candidate.Item.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				if (cost > 0 && seen.Add(candidate.Item.Name))
					costs.Add(cost);
			}

			if (costs.Count == 0)
				return int.MaxValue;

			costs.Sort();
			var median = costs[(costs.Count - 1) / 2];

			if (!raiderCeilingKnobsResolved)
			{
				raiderCeilingKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				raiderCeilingKnobsResolved = true;
			}

			var permille = RefineryLearn.Resolve(raiderCeilingKnobs, RaiderCeilingKnob, Info.RaiderCostCeilingPermille, 1000, 10000);
			return (int)Math.Min((long)int.MaxValue, (long)median * permille / 1000);
		}

		// A guerrilla raider the seat may take now. The ceiling is read only for an eligible unit. Census filters pass the ceiling in instead (CostWithin).
		internal bool IsRaiderPick(ActorInfo ai) => IsGuerrillaRaider(ai) && CostWithin(ai, RaiderCostCeiling());

		static bool CostWithin(ActorInfo ai, int ceiling) => (ai.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0) <= ceiling;
	}
}
