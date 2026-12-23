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
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// HARV-DOCK-QUEUE-01 (row harv_dock_queue_retreat; PT1219 finding, CM_01 ruling 12-19). With the row on, the attack response of a harvester is decided per
	// EPISODE (the hits of one truck under fire, no more than EpisodeGapTicks apart):
	// - at its dock, the truck keeps it for the learned patience of its episode (harv.dock_patience_ticks, rank 419);
	// - otherwise (queued, or the patience is spent) it retreats to another dock: at most one dock change per episode, never to a dock whose field is
	//   under the danger window;
	// - when no such dock exists, it steps clear of the dock it holds (the move aborts the dock activity and ends the reservation). An order is counted (cooldown,
	//   log) only when one is issued.
	// One episode age per truck: a dock change does not restart it, so the truck cannot ping-pong between two docks.
	public partial class HarvesterBotModuleCA
	{
		// One open episode of a truck under fire: its first and last hit, the dock it last held, its dock changes, and which rows were logged (DEV).
		sealed class HarvDockEpisode
		{
			public int Since;
			public int LastHit;
			public IDockHost Dock;
			public int HostChanges;
			public bool LoggedRefused;
			public bool LoggedMoved;
			public (int2 Region, int Since)? EarlyEscape;
		}

		AblationLatch ablateHarvDockQueue;

		// Per own harvester: its open episode (pruned by the episode gap; removed when it dies under attack).
		readonly Dictionary<uint, HarvDockEpisode> harvDockEpisodes = new();

		bool HarvDockQueueRowOn => Info.HarvDockQueueRetreat && HarvSafeOn && !ablateHarvDockQueue.Off(player, AblationIds.HarvDockQueueRetreat);

		int DockPatienceTicks()
		{
			ResolveHarvSafeKnobs();
			return RefineryLearn.Resolve(harvSafeKnobs, HarvSafeCA.DockPatienceKnob, HarvSafeCA.DockPatiencePrior, HarvSafeCA.MinDockPatience,
				HarvSafeCA.MaxDockPatience);
		}

		// The truck is at its dock: docking, unloading, or next in line within the near radius of the dock it holds.
		bool AtDock(Actor self, IDockHost host)
		{
			var near = WDist.FromCells(Info.HarvDockNearCells).Length;
			var delta = self.CenterPosition - host.DockPosition;
			return delta.HorizontalLengthSquared <= (long)near * near;
		}

		// The episode of this hit: a new one when the truck has none open (its last hit is more than the gap ago). Records the hit.
		HarvDockEpisode DockEpisodeAt(Actor self, int now, out bool fresh)
		{
			var open = harvDockEpisodes.TryGetValue(self.ActorID, out var ep);
			fresh = !open || HarvSafeCA.NewEpisode(true, ep.LastHit, now);
			if (fresh)
			{
				if (harvDockEpisodes.Count > 512)
					foreach (var id in harvDockEpisodes.Where(kv => HarvSafeCA.NewEpisode(true, kv.Value.LastHit, now)
						&& !HarvEarlyEscapeActive(kv.Value.EarlyEscape, now)).Select(kv => kv.Key).ToList())
						harvDockEpisodes.Remove(id);

				ep = new HarvDockEpisode { Since = now, EarlyEscape = ep?.EarlyEscape };
			}

			ep.LastHit = now;
			harvDockEpisodes[self.ActorID] = ep;
			return ep;
		}

		// A truck that died under attack ends its episode (the gap prune covers the rest).
		void HarvDockForget(Actor self) => harvDockEpisodes.Remove(self.ActorID);

		// The attack response with the row on (called from HarvSafeRetreat after the claim, air and dock-presence checks and the retreat cooldown).
		// True = an order was issued (the cooldown is stamped and a row logged only then).
		bool HarvDockRetreat(IBot bot, Actor self, DockClientManager dock, int now)
		{
			var ep = DockEpisodeAt(self, now, out _);
			var host = dock.ReservedHost;
			if (host != null)
				ep.Dock = host;

			var patience = DockPatienceTicks();
			var age = now - ep.Since;
			var spent = age > patience;

			// Patience is waived once per live dock danger episode, even across a gap in hits on this truck.
			var exempt = host != null && HarvSafeCA.DockExempt(AtDock(self, host), age, patience);
			var window = exempt && HarvSafeReturnAOn && !HarvEarlyEscapeActive(ep.EarlyEscape, now)
				? HarvDockDanger(host, now) : null;
			if (exempt && !window.HasValue)
				return RefuseHarvDockRetreat(self, dock, ep, now);

			// The dock the truck may not return to: the one it holds or queues at; once the patience is spent, the episode's last dock.
			var pick = dock.ClosestDock(host ?? (spent ? ep.Dock : null), forceEnter: true, ignoreOccupancy: true);
			var target = pick?.Trait;
			var loaded = !self.Trait<Harvester>().IsEmpty;
			var changed = target != null && ep.Dock != null && target != ep.Dock;
			var threatened = target != null && FieldThreatenedAt(world.Map.CellContaining(target.DockPosition));
			var toTarget = loaded && target != null && (exempt
				? changed && ep.HostChanges == 0 && HarvReturnCellSafe(world.Map.CellContaining(target.DockPosition))
				: !changed || (ep.HostChanges == 0 && !threatened));

			if (toTarget)
			{
				if (!HarvestOrderMayIssue(self))
					return false;

				if (changed)
					ep.HostChanges++;

				ep.Dock = target;
				bot.QueueOrder(new Order("ForceDock", self, Target.FromActor(pick.Value.Actor), false));
				HarvReturnDestination(self, target.DockPosition, "alternate_dock");
			}
			else if (exempt)
			{
				if (!StepClearOf(bot, self, host, requireSafe: true))
					return RefuseHarvDockRetreat(self, dock, ep, now);
			}
			else if (loaded && HarvSafeReturnAOn && HarvEarlyEscapeActive(ep.EarlyEscape, now))
				return RefuseHarvDockRetreat(self, dock, ep, now);
			else
			{
				// Steps clear of the dock held, else the dock the episode last held, else the closest dock (an unreserved empty truck, as the old retreat).
				var own = host ?? ep.Dock ?? target;
				if (own == null || !StepClearOf(bot, self, own))
					return false;
			}

			if (window.HasValue)
				ep.EarlyEscape = window;

			return FinishHarvDockRetreat(self, dock, ep, now);
		}

		bool RefuseHarvDockRetreat(Actor self, DockClientManager dock, HarvDockEpisode ep, int now)
		{
			HarvDockRow(self, dock, "retreat_refused", ep, now, ref ep.LoggedRefused);
			return false;
		}

		bool FinishHarvDockRetreat(Actor self, DockClientManager dock, HarvDockEpisode ep, int now)
		{
			harvRetreatTick[self.ActorID] = now;
			if (harvRetreatTick.Count > 512)
				foreach (var id in harvRetreatTick.Where(kv => now - kv.Value >= HarvSafeCA.RetreatCooldownTicks).Select(kv => kv.Key).ToList())
					harvRetreatTick.Remove(id);

			HarvDockRow(self, dock, "retreat", ep, now, ref ep.LoggedMoved);
			return true;
		}

		// Steps a truck clear of the entrance of the dock it holds. The move aborts the dock activity, which ends the reservation. False = no valid cell or no order.
		bool StepClearOf(IBot bot, Actor self, IDockHost host, bool requireSafe = false)
		{
			if (!requireSafe && !HarvestOrderMayIssue(self))
				return false;

			var mobile = self.Trait<Mobile>();
			var deliveryLoc = world.Map.CellContaining(host.DockPosition);
			var preferredRetreatLoc = deliveryLoc + self.Trait<Harvester>().Info.UnblockCell;
			bool IsValidRetreatLoc(CPos loc)
			{
				return loc != deliveryLoc &&
					(!requireSafe || HarvReturnCellSafe(loc)) &&
					mobile.CanEnterCell(loc, check: BlockedByActor.Immovable) &&
					mobile.CanStayInCell(loc) &&
					mobile.PathFinder.PathMightExistForLocomotorBlockedByImmovable(
						mobile.Locomotor, self.Location, loc);
			}

			var retreatLoc = mobile.NearestCell(preferredRetreatLoc, IsValidRetreatLoc, 1, 5);
			if (!IsValidRetreatLoc(retreatLoc) || requireSafe && !HarvestOrderMayIssue(self))
				return false;

			bot.QueueOrder(new Order("Move", self, Target.FromCell(world, retreatLoc), false));
			HarvReturnDestination(self, retreatLoc, requireSafe ? "unsafe_dock_escape" : "dock_clear");

			// An empty truck resumes harvesting queued behind the move, as the old retreat did (FindNextResource applies the field safety).
			if (self.Trait<Harvester>().IsEmpty)
			{
				var wrapper = harvesters.TryGetValue(self, out var existingWrapper) ? existingWrapper : new HarvesterTraitWrapper(self);
				var resourceTarget = FindNextResource(self, wrapper);
				if (resourceTarget.Type != TargetType.Invalid && (!requireSafe || HarvReturnCellSafe(world.Map.CellContaining(resourceTarget.CenterPosition))))
				{
					bot.QueueOrder(new Order("Harvest", self, resourceTarget, true));
					HarvReturnDestination(self, resourceTarget, "dock_resume");
				}
			}

			return true;
		}

		// One row per episode and event kind (DEV logging only). ep_age = ticks since the episode's first hit; queued = reserved at a dock now.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HarvDockRow(Actor self, DockClientManager dock, string evt, HarvDockEpisode ep, int now, ref bool logged)
		{
#if CAMEO_DEV_LOGGING
			if (decisionHub?.Decisions.Enabled != true || logged)
				return;

			logged = true;
			var host = dock.ReservedHost;
			var indice = resourceMapModule?.FindClosestIndiceFromCPos(self.Location);
			var health = self.TraitOrDefault<Health>();
			var near = host != null && AtDock(self, host);

			var row = BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "harv_dock_queue")
				.Str("event", evt)
				.Str("actor", self.Info.Name)
				.Int("indice_x", indice?.IndiceIndex.X ?? -1)
				.Int("indice_y", indice?.IndiceIndex.Y ?? -1)
				.Int("load", self.Trait<Harvester>().Fullness)
				.Int("dock_id", dock.ReservedHostActor != null ? (int)dock.ReservedHostActor.ActorID : -1)
				.Int("ep_age", now - ep.Since)
				.Int("near", near ? 1 : 0)
				.Int("queued", host != null ? 1 : 0)
				.Int("hp_pct", health != null && health.MaxHP > 0 ? health.HP * 100 / health.MaxHP : 100);
			if (HarvSafeReturnAOn)
				row = row.Long("actor_id", self.ActorID);
			decisionHub.Decisions.Commit(row);
#endif
		}
	}
}
