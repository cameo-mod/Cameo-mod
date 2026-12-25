#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.Player)]
	[Desc("BDL-COMPLETE-01: writes the base builder's queue transitions (queued, ready, held with the reason, placed, cancelled) to the bot decision log.",
		"Turns the transition seam on only when the decision log is running, for bot players.")]
	public sealed class BuildQueueDecisionObserverInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new BuildQueueDecisionObserver(init.Self);
	}

	public sealed class BuildQueueDecisionObserver : IBotBuildQueueObserver
	{
		const string ModuleId = "base_builder";
#if CAMEO_DEV_LOGGING
		// READY-PLACE-TIME-01 (R12): a ready building is to be placed within this many ticks. Counted: this bot's placements ordered in time and late on the way.
		const int PlacedWithinTicks = 75;
		int lateOnTheWay;
#endif

		readonly Actor self;
		readonly CameoLogHub hub;
		readonly Dictionary<(uint Producer, string Queue, string Item, uint Episode), BotDecisionReasonTracker> heldByItem = new();

		public BuildQueueDecisionObserver(Actor self)
		{
			this.self = self;
			hub = self.World.WorldActor.TraitOrDefault<CameoLogHub>();
		}

		// The log sink is installed when the world actor is created, before any queue resolves its observers, so this is final when it is read.
		public bool ObservesQueueTransitions => self.Owner.IsBot && hub?.Decisions.Enabled == true;

		public void OnQueueTransition(in BotQueueTransition transition)
		{
			if (hub?.Decisions.Enabled != true)
				return;

			var seat = Array.IndexOf(self.World.Players, self.Owner);
			var key = (transition.ProducerActorId, transition.Queue, transition.ItemId, transition.EpisodeId);
			BotDecisionLine line;
			if (transition.Kind == BotQueueTransitionKind.Held)
			{
				// A hold is re-checked every visit: change-only, plus once per 300 ticks while it lasts.
				if (!heldByItem.TryGetValue(key, out var tracker))
					heldByItem[key] = tracker = new BotDecisionReasonTracker("held");

				line = tracker.Note(transition.Tick, ModuleId, seat, transition.Reason.ToString());
				if (line == null)
					return;
			}
			else
			{
				if (transition.Kind == BotQueueTransitionKind.Placed || transition.Kind == BotQueueTransitionKind.Removed
					|| transition.Kind == BotQueueTransitionKind.Cancelled)
					heldByItem.Remove(key);

				line = BotDecisionLine.Begin("decision", transition.Tick, ModuleId)
					.Int("seat", seat)
					.Str("topic", "queue")
					.Str("reason", transition.Kind.ToString());
				if (transition.Reason != BotQueueTransitionReason.None)
					line.Str("why", transition.Reason.ToString());

				// REF-LATENCY-01: the placement receipt. The ordered cell on PlacementOrdered, Placed and Removed; the building that proved a Placed.
				if (transition.Site is { } site)
					line.Int("cx", site.X).Int("cy", site.Y);

				if (transition.PlacedActorId != 0)
					line.Long("actor", transition.PlacedActorId);
#if CAMEO_DEV_LOGGING
				if (transition.Kind == BotQueueTransitionKind.Placed && transition.Crawl is { Tier: > 0 } proof)
				{
					line.Bool("crawl_advance", proof.Advance).Bool("crawl_known", proof.Known)
						.Int("crawl_delta", proof.Delta).Int("crawl_tier", proof.Tier)
						.Str("crawl_reason", proof.Reason).Str("crawl_source", proof.Source)
						.Int("crawl_issued", proof.Issued)
						.Int("ready_tick", proof.ReadyTick).Int("placed_tick", transition.Tick)
						.Str("placement_phase", proof.GapPhase ?? proof.Phase ?? proof.Source);
					if (ReadyPlaceTimeCA.LateOnTheWay(proof.ReadyTick, proof.Issued, transition.Tick, PlacedWithinTicks))
						line.Int("late_order_only_count", ++lateOnTheWay);

					if (proof.Gap != int.MaxValue)
						line.Int("resource_gap", proof.Gap);

					if (proof.Goal is CPos goal)
						line.Int("crawl_goal_x", goal.X).Int("crawl_goal_y", goal.Y);

					if (proof.Tier >= 2)
						hub.Decisions.Commit(BotDecisionLine.Begin("decision", transition.Tick, ModuleId)
							.Int("seat", seat).Str("topic", "crawl_waste").Str("reason", proof.Reason)
							.Int("crawl_tier", proof.Tier).Str("crawl_source", proof.Source)
							.Str("item", transition.ItemId).Str("queue", transition.Queue)
							.Long("producer", transition.ProducerActorId).Long("episode", transition.EpisodeId)
							.Long("actor", transition.PlacedActorId));
				}
#endif
			}

			hub.Decisions.Commit(line
				.Str("item", transition.ItemId)
				.Str("queue", transition.Queue)
				.Str("category", transition.Category.ToString())
				.Long("producer", transition.ProducerActorId)
				.Long("episode", transition.EpisodeId));
		}
	}
}
