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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// ENG-REARM-01 (row ub_capturer_rearm; PT1214-ENG, USER 12-12 "no engineers = a regression"): the game-state half of CapturerRearm. A capturer type the bot ordered once but has none of now, while the engineer
	// owner reports a capturable target, is a first copy again for the roll (the FirstBoost weight, the pay-as-you-go first-copy admission and the first-copy deadline all follow the one flag, rollOrdered).
	// Every existing gate stays: the capturer cap, the completion interval and one capturer in production at a time still remove the type from the pool, so a rearmed type is never forced past them.
	// The second half is the DEV-only request trace: why an external request (the engineer owner's DemandCapturers) did not start (unit_roll.csv rows ub_req_fail).
	public partial class UnitBuilderBotModuleCA
	{
		AblationLatch ablateCapturerRearm;
		bool CapturerRearmOn => UnitRollOn && Info.CapturerRearm && !ablateCapturerRearm.Off(player, AblationIds.CapturerRearm);

		// The capturer types whose "ever ordered" flag this module lifted (the order puts it back through NotifyStarted).
		readonly HashSet<string> rollRearmed = new(StringComparer.Ordinal);
		int capturerStartTick = -1;
		int rearmDemandTick = -1;
		bool rearmDemandCached;

		// Called once per roll candidate (the roll's candidate loop). A non-capturer returns at once; the demand reading is cached per tick (the army walk is the one the capturer cap already pays).
		void RearmCapturerType(ActorInfo candidate)
		{
			if (!CapturerRearmOn)
			{
				// The row went off mid-game: every lifted flag goes back, so nothing stays first-copy for good.
				if (rollRearmed.Count > 0)
				{
					foreach (var name in rollRearmed)
						rollOrdered.Add(name);

					rollRearmed.Clear();
				}

				return;
			}

			if (!IsCapturer(candidate))
				return;

			var typeName = candidate.Name;
			var wanted = CapturerRearmWanted();
			var (ordered, rearmed) = CapturerRearm.Step(rollOrdered.Contains(typeName), rollRearmed.Contains(typeName), wanted);
			if (ordered == rollOrdered.Contains(typeName) && rearmed == rollRearmed.Contains(typeName))
				return;

			if (ordered)
				rollOrdered.Add(typeName);
			else
				rollOrdered.Remove(typeName);

			if (rearmed)
			{
				rollRearmed.Add(typeName);
				rollAvailableSince[typeName] = world.WorldTick; // the boost ramp starts again at its base weight, it does not resume from the first sighting
			}
			else
				rollRearmed.Remove(typeName);

			CapturerRearmLog(typeName, rearmed);
		}

		bool CapturerRearmWanted()
		{
			if (rearmDemandTick != world.WorldTick)
			{
				rearmDemandTick = world.WorldTick;
				CapturerArmyCounts(out var alive, out _);
				rearmDemandCached = CapturerRearm.Wanted(alive, QueuedCapturers(), 0, false, CapturerAllowance());
			}

			// The batch of this pass and a start of this tick are not in the world counts yet: they are read live, never cached.
			return rearmDemandCached && (rollGateBatch?.PendingCapturers ?? 0) == 0 && capturerStartTick != world.WorldTick;
		}

		// An order was emitted for <name>: a capturer start blocks a second rearm in the same tick (its queue item is not visible before the next tick).
		void RearmNoteStarted(string name)
		{
			rollRearmed.Remove(name);
			if (CapturerRearmOn && world.Map.Rules.Actors.TryGetValue(name, out var info) && IsCapturer(info))
				capturerStartTick = world.WorldTick;
		}

		// ub_capturer_rearm (DEV, record only): one unit_roll.csv row per flag change: tick,seat,ub_capturer_rearm,type,,rearmed(1)/restored(0);allowance;alive;queued
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CapturerRearmLog(string name, bool rearmed)
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;
#endif

			CapturerArmyCounts(out var alive, out _);
			RollLog($"{world.WorldTick},{Array.IndexOf(world.Players, player)},ub_capturer_rearm,{name},,{(rearmed ? 1 : 0)};{CapturerAllowance()};{alive};{QueuedCapturers()}");
		}

		// ub_req_fail (DEV, record only; PT1214-ENG trace): why an external request did not start this sweep. One unit_roll.csv row per request on sweeps 0, 5, 10, ...:
		// tick,seat,ub_req_fail,type,,reason;sweep;queues;capturer. reason = should_build:<gate> | no_buildable_queue | no_free_slot | queue_cannot_build | headroom | capturer_pending | aircraft.
		// queues = per owned queue that can build the type: type:queued items:live free slots:the batch's free slots (the free-slot test the request meets).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RequestFailLog(BuildIntent intent, string reason, ActorInfo actorInfo, ProducerServiceBatch batch)
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;
#endif

			if (intent.FailedSweeps % 5 != 0)
				return;

			var queues = new List<string>();
			foreach (var buildable in actorInfo.TraitInfos<BuildableInfo>())
				foreach (var pq in buildable.Queue)
					foreach (var q in AIUtils.FindQueues(player, pq))
						if (q.BuildableItems().Any(b => b.Name == actorInfo.Name))
							queues.Add($"{q.Info.Type}:{q.AllQueued().Count()}:{LiveFreeSlots(q)}:{(batch != null ? batch.SlotsFree(q, LiveFreeSlots(q)) : -1)}");

			var capturer = "-";
			if (IsCapturer(actorInfo))
			{
				CapturerArmyCounts(out var alive, out var armed);
				capturer = $"alive={alive}|armed={armed}|queued={QueuedCapturers()}|pending={batch?.PendingCapturers ?? 0}|allowance={CapturerAllowance()}|since={TicksSinceLastCapturerCompletion()}";
			}

			RollLog($"{world.WorldTick},{Array.IndexOf(world.Players, player)},ub_req_fail,{actorInfo.Name},,{reason};{intent.FailedSweeps};{(queues.Count == 0 ? "-" : string.Join("|", queues))};{capturer}");
		}
	}
}
