#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// REFINERY-FIRST-01 (row refinery_first_01), the queue side: a due refinery is the first offer of S2, and what it was refused for does not go to a bigger item.
	partial class BaseBuilderQueueManagerCA
	{
		bool refineryFirstRefused; // this visit
		int refineryFirstRefusedSince = -1; // the first visit of the running wait
		int refineryFirstRefusedCost;

		bool RefineryFirstDueNow => PipelineOn && ThisQueueKind != QueueKind.Defence && baseBuilder.RefineryFirstDue(out _);

		void RefineryFirstVisit()
		{
			refineryFirstRefused = false;
			if (refineryFirstRefusedSince >= 0 && !RefineryFirstDueNow)
				refineryFirstRefusedSince = -1;
		}

		/// <summary>The walk refused a refinery candidate at this visit.</summary>
		void RefineryFirstNoteRefused(string name)
		{
			if (!baseBuilder.RefineryFirstArmed || name == null || !baseBuilder.Info.RefineryTypes.Contains(name) || !RefineryFirstDueNow
				|| !world.Map.Rules.Actors.TryGetValue(name, out var info))
				return;

			refineryFirstRefused = true;
			refineryFirstRefusedCost = ValuedCost(info);
			if (refineryFirstRefusedSince < 0)
				refineryFirstRefusedSince = world.WorldTick;
		}

		/// <summary>A new start that is neither a refinery nor a power plant waits: for the cash of a started refinery, or because it is too big for the lane a refused one waits for.</summary>
		bool RefineryFirstRefuses(ActorInfo info)
		{
			if (!baseBuilder.RefineryFirstArmed || baseBuilder.Info.RefineryTypes.Contains(info.Name)
				|| info.TraitInfos<PowerInfo>().Where(i => i.EnabledByDefault).Sum(p => p.Amount) > 0)
				return false;

			return baseBuilder.RefineryFirstCashHold || RefineryFirstCA.LaneGuard(refineryFirstRefused, world.WorldTick - refineryFirstRefusedSince,
				ValuedCost(info), CashLedger.Bank(playerResources), refineryFirstRefusedCost);
		}

		/// <summary>Called before the start counts as in flight.</summary>
		void RefineryFirstNoteStart(ProductionQueue queue, ActorInfo item)
		{
			if (!baseBuilder.Info.RefineryTypes.Contains(item.Name) || !baseBuilder.RefineryFirstDue(out var anchor))
				return;

			refineryFirstRefusedSince = -1;
			baseBuilder.RefineryFirstStarted(queue, item, anchor);
		}

		// The planner names a missing MCV prerequisite at its replan; the building may stand by the time the lane is free (USER games g2, g4: a second blacksmith 20 ticks after the first).
		bool RefineryFirstStalePrerequisite(string want)
		{
			var law = baseBuilder.RefineryFirstArmed ? baseBuilder.RefineryLawProvider() : null;
			return law != null && playerBuildings != null && RefineryFirstCA.StalePrerequisite(want, law.WantedMcvPrerequisite, law.WantedLinkBuilding, law.WantedFrontDefence,
				playerBuildings.Any(a => !a.IsDead && a.Info.Name == want));
		}
	}
}
