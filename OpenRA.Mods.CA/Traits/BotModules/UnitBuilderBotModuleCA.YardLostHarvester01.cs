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
	// YARD-LOST-ONE-HARVESTER-01 (HOLD_INTERACTIONS_B5_01 W4, under row yard_first_01). With the last yard gone HARV-REQUEST-EVENT-01 could fill every free factory with
	// harvesters that draw on the bank the MCV needs. The rules are in YardRecoveryCA; the callers are HarvesterOverCap and ServeHarvesterTarget.
	public partial class UnitBuilderBotModuleCA
	{
		int yardLostTick = -1;
		bool yardLostMcvOpen;

		/// <summary>
		/// No (further) harvester starts now. It ends with the start of the MCV, with a yard, when no queue offers an MCV, or at the outer deadline of the loss
		/// (YardRecoveryCA.LossOpen). The world is read once per tick; an MCV started later in that tick counts at once.
		/// </summary>
		bool YardLostHarvesterWaits()
		{
			// Without the rebuild step nothing would start the MCV and the wait would have no end.
			if (!YardFirstOn || !McvRebuildOn)
				return false;

			var now = world.WorldTick;
			if (yardLostTick != now)
			{
				yardLostTick = now;
				yardLostMcvOpen = YardLostMcvOpen();
			}

			if (!yardLostMcvOpen || now - mcvStartTick < McvOrderLatencyTicks)
				return false;

			if (YardRecoveryCA.HarvesterWaits(true, harvestersLive, harvestersQueued, harvesterRefineries))
				return true;

			// The counts can be 25 ticks old, and the one worker is granted on them: count once more on this tick. A start the queues do not show yet stays counted
			// (HarvesterTarget.EffectiveQueued), and one of this tick is added at once (HarvesterStarted).
			if (harvesterCountTick != now)
			{
				harvesterCountTick = -1;
				RefreshHarvesterCounts();
			}

			return YardRecoveryCA.HarvesterWaits(true, harvestersLive, harvestersQueued, harvesterRefineries);
		}

		// Read here and not from yardDead: that one is up to 25 ticks old, and in the visit that finds the yard gone the harvesters are served first.
		bool YardLostMcvOpen()
		{
			var types = PaygoMcvTypes();
			if (types == null || HasConstructionYard())
				return false;

			var queued = false;
			var offered = false;
			foreach (var pair in AIUtils.SharedQueues(world))
			{
				if (pair.Actor.Owner != player || !pair.Trait.Enabled)
					continue;

				queued |= pair.Trait.AllQueued().Any(i => types.Contains(i.Item));
				offered |= pair.Trait.BuildableItems().Any(b => types.Contains(b.Name));
			}

			var mcvs = world.ActorsHavingTrait<Transforms>().Count(a => a.Owner == player && !a.IsDead && types.Contains(a.Info.Name));
			// The clock of the loss is the one of the cash hold. Until the 25-tick need check has seen the loss, no time has passed.
			return YardRecoveryCA.McvOpen(false, mcvs, queued, world.WorldTick - mcvStartTick, McvOrderLatencyTicks, offered,
				yardDead ? world.WorldTick - yardDeadSince : 0);
		}
	}
}
