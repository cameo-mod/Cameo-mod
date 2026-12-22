#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion


using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	partial class BaseBuilderQueueManagerCA
	{
		FrontDefenseObjective recentFrontProbe;
		string recentFrontProbeItem;
		int nextFrontProbeTick;

		bool FrontObjectiveProbeDue(FrontDefenseObjective objective, string item)
		{
			var now = world.WorldTick;
			if (recentFrontProbe == objective && recentFrontProbeItem == item && now < nextFrontProbeTick)
				return false;

			recentFrontProbe = objective;
			recentFrontProbeItem = item;
			nextFrontProbeTick = now + 25;
			return true;
		}

#if CAMEO_DEV_LOGGING
		(FrontDefenseObjective Objective, uint Producer, uint Episode, string Item)? frontTrace;
		(int Field, string Item, string Reason) lastFrontCash;
		int nextFrontCashTick;
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void FrontObjectiveQueueLog(FrontDefenseObjective objective, ProductionQueue queue, string item, string reason,
			CPos? site, uint episode)
		{
#if CAMEO_DEV_LOGGING
			if (CameoTelemetry.Enabled(world))
			{
				frontTrace = (objective, queue.Actor.ActorID, episode, item);
				FrontObjectiveTrace(objective, queue.Actor.ActorID, episode, item, reason, site);
			}
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void FrontObjectiveCashLog(ProductionQueue queue, string item, int bank, int cost, string reason)
		{
#if CAMEO_DEV_LOGGING
			if (!CameoTelemetry.Enabled(world) || baseBuilder.RefineryLawProvider() is not IBotFrontDefenseObjectiveProvider provider
				|| !provider.PeekFrontDefense(item, out var objective))
				return;

			var key = (objective.Field, item, reason);
			if (lastFrontCash == key && world.WorldTick < nextFrontCashTick)
				return;

			lastFrontCash = key;
			nextFrontCashTick = world.WorldTick + 250;
			FrontObjectiveTrace(objective, queue.Actor.ActorID, 0, item, reason, null, bank, cost);
#endif
		}

#if CAMEO_DEV_LOGGING
		void FrontObjectiveTerminalLog(Actor producer, string item, BotQueueTransitionKind kind,
			BotQueueTransitionReason reason, CPos? site, uint episode)
		{
			if (frontTrace is not { } trace || producer?.ActorID != trace.Producer || item != trace.Item
				|| episode == 0 || trace.Episode != episode)
				return;

			frontTrace = null;
			FrontObjectiveTrace(trace.Objective, trace.Producer, episode, item, $"{kind}:{reason}", site);
		}

		void FrontObjectiveTrace(FrontDefenseObjective objective, uint producer, uint episode, string item,
			string reason, CPos? site, int bank = -1, int cost = -1) =>
			Log.Write("debug", $"FRONT-COVER seat={player.ClientIndex} tick={world.WorldTick} field={objective.Field} asset={objective.Asset} anchor={objective.Cell} refinery={objective.Refinery} producer={producer} episode={episode} item={item} event={reason} site={site} bank={bank} cost={cost}");
#endif
	}
}
