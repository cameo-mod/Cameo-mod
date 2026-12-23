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

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// REF-LOSS-CANCEL-01 (row ref_loss_cancel_01): the glue of RefLossCancelCA. The lost state is read at most once per tick per manager; the cancel runs only
	// on a building queue (never the defence queue: queued defences are never cancelled) with the pipeline armed.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablateRefLossCancel;
		int refLossTick = -1;
		bool refLossState;

		// The producers that already cancelled in the current lost episode: each producer cancels at most once, so a refinery that is buildable but does not
		// start at once (law hold, delay, vote, a search over several visits) cannot make every other building type start and be cancelled in turn (no cancel
		// loop; Fable F3). Cleared when the episode ends (a refinery stands or is in flight, or no refinery can be placed).
		readonly HashSet<uint> refLossCancelled = new();

		bool RefLossCancelOn => baseBuilder.RefLossCancelArmed && PipelineOn && !ablateRefLossCancel.Off(player, AblationIds.RefLossCancel01);

		/// <summary>The lost-refinery state of this player now (row off = false). A refinery is placeable when this queue can build one that is not banned for space.</summary>
		bool RefineryLost(ProductionQueue queue)
		{
			if (!RefLossCancelOn || ThisQueueKind == QueueKind.Defence)
				return false;

			if (refLossTick == world.WorldTick)
				return refLossState;

			var b = baseBuilder.Info;
			var standing = playerBuildings != null ? playerBuildings.Count(a => b.RefineryTypes.Contains(a.Info.Name)) : 0;
			var yards = playerBuildings != null ? playerBuildings.Count(a => b.ConstructionYardTypes.Contains(a.Info.Name)) : 0;
			var placeable = standing <= 0 && yards > 0 && queue.BuildableItems().Any(a => b.RefineryTypes.Contains(a.Name) && !NoSpaceBanned(a.Name));
			refLossState = RefLossCancelCA.Lost(standing, RefineriesInFlight(), yards, placeable);
			refLossTick = world.WorldTick;
			if (!refLossState)
				refLossCancelled.Clear();

			return refLossState;
		}

		/// <summary>A5 exemption: a refinery start while the last refinery is lost is not swapped for a power plant, unless the power floor refuses the refinery.</summary>
		bool RefLossRefineryFirst(ProductionQueue queue, ActorInfo info) =>
			baseBuilder.Info.RefineryTypes.Contains(info.Name) && RefineryLost(queue) && baseBuilder.PowerAllowsPick(queue, info, null);

		/// <summary>POWER-FIRST-REFINERY-01: with the power floor on, the first (or the lost) refinery reaches A5 even when it is short of power. REFINERY-FIRST-01: a due one too.</summary>
		bool FirstRefineryGoesToA5 => (baseBuilder.HardFloorActive && RefineryFirstDueNow)
			|| PipelineOn && baseBuilder.HardFloorActive && baseBuilder.RefineryCountWithQueued() <= 0;

		/// <summary>The barracks-first policy of the old ladder (BarracksBeforeRefineryFactions), which the pipeline did not read.</summary>
		bool FirstBarracksLeads => RefLossCancelCA.FirstBarracksLeads(BaseBuilderQueueEvalCA.OpeningBarracksPolicy(botLimits != null,
			botLimits != null && botLimits.Info.PrioritizeBarracksBeforeRefinery,
			baseBuilder.BarracksFirstFaction,
			baseBuilder.OpeningBarracksPriorityCompleted), baseBuilder.RefineryEverOwned);

		bool OpeningHoldsFirstRefinery(ProductionQueue queue, List<ActorInfo> buildable, BaseBuildSnapshot snapshot) =>
			FirstBarracksLeads && RefLossCancelCA.HoldsFirstRefinery(snapshot.OpeningActive, baseBuilder.RefineryCountWithQueued(), baseBuilder.HasBuiltOrQueuedBarracks(),
				OpeningCheapest(queue, buildable, a => baseBuilder.Info.BarracksTypes.Contains(a.Name), false) != null);

		/// <summary>Cancels the building in production for the lost refinery (the one NO-CANCEL-01 exception). True = the cancel went out (the sweep ends).</summary>
		bool RefLossCancel(IBot bot, ProductionQueue queue, ProductionItem current)
		{
			if (current == null || !RefineryLost(queue))
				return false;

			var b = baseBuilder.Info;
			if (baseBuilder.HardFloorPreserveBeforeRefineryCancel(queue, current.ActorInfo))
				return false;

			// POWER-FIRST-REFINERY-01: the opening's first barracks is not cancelled for a refinery that was never owned.
			if (b.BarracksTypes.Contains(current.Item) && FirstBarracksLeads)
				return false;

			var name = current.Item;
			var sameName = 0;
			foreach (var q in queue.Actor.TraitsImplementing<ProductionQueue>())
				if (q.Enabled)
					sameName += q.AllQueued().Count(i => i.Item == name);

			var isDefence = b.DefenseTypes.Contains(name) || (world.Map.Rules.Actors.TryGetValue(name, out var info) && IsArmedDefenceInfo(info));
			if (!RefLossCancelCA.MayCancel(current.Done, b.RefineryTypes.Contains(name), isDefence, b.ConstructionYardTypes.Contains(name), sameName)
				|| !refLossCancelled.Add(queue.Actor.ActorID))
				return false;

			baseBuilder.TraceNoCancel(NoCancelRowOn, "CANCEL-REFINERY-LOST", 7, name, queue.Actor);
			AIUtils.BotDebug($"{player} cancels {name}: no refinery left at tick {world.WorldTick}, the refinery goes next");
			var cancelTarget = BaseBuilderQueueEvalCA.CancelBindTarget(queue.AllQueued(), i => i.Item, name, current);
			NotePendingTerminal(queue, cancelTarget, name, BotQueueTransitionKind.Cancelled,
				BotQueueTransitionReason.RefineryLost, BotQueueCancellationClass.Production);
			bot.QueueOrder(Order.CancelProduction(queue.Actor, name, 1));
			return true;
		}
	}
}
