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
	// HARV-DOCK-QUEUE-01 (row harv_dock_queue_retreat; PT1219 finding, CM_01 ruling 12-19). The dock-reserved exemption of HARV-SAFE-01 held for any truck with a
	// dock reservation, and a reservation is a queue slot: a truck queued behind a docked truck under fire never retreated. With the row on, the exemption holds
	// only for a truck at its dock (docking, unloading, or next in line within HarvDockNearCells) and only for harv.dock_patience_ticks (learned, rank 419).
	// A queued truck retreats like any other; the retreat order ends its reservation.
	// Reservation age: ticks since the first hit under fire at this reservation (set on hits, so a lower bound on the true reservation age).
	public partial class HarvesterBotModuleCA
	{
		AblationLatch ablateHarvDockQueue;

		// Per own harvester: the reservation host it was first hit under and the tick of that first hit.
		readonly Dictionary<uint, (IDockHost Host, int Since)> harvDockSince = new();

		// Per own harvester: the tick of its last refused or retreating hit (the open episode; DEV logging only).
		readonly Dictionary<uint, int> harvEpisodeTick = new();

		bool HarvDockQueueRowOn => Info.HarvDockQueueRetreat && HarvSafeOn && !ablateHarvDockQueue.Off(player, AblationIds.HarvDockQueueRetreat);

		int DockPatienceTicks()
		{
			ResolveHarvSafeKnobs();
			return RefineryLearn.Resolve(harvSafeKnobs, HarvSafeCA.DockPatienceKnob, HarvSafeCA.DockPatiencePrior, HarvSafeCA.MinDockPatience,
				HarvSafeCA.MaxDockPatience);
		}

		// The truck is at its dock: docking, unloading, or next in line within the near radius of the dock it reserved.
		bool AtDock(Actor self, IDockHost host)
		{
			var near = WDist.FromCells(Info.HarvDockNearCells).Length;
			var delta = self.CenterPosition - host.DockPosition;
			return delta.HorizontalLengthSquared <= (long)near * near;
		}

		// True = the truck keeps the dock-reserved exemption and is refused. Row off: always true, as before.
		bool DockReservedExempt(Actor self, DockClientManager dockClientManager, int now)
		{
			if (!HarvDockQueueRowOn)
				return true;

			var host = dockClientManager.ReservedHost;
			if (host == null)
				return false;

			if (!harvDockSince.TryGetValue(self.ActorID, out var seen) || seen.Host != host)
			{
				seen = (host, now);
				harvDockSince[self.ActorID] = seen;
			}

			return HarvSafeCA.DockExempt(AtDock(self, host), now - seen.Since, DockPatienceTicks());
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HarvDockRefusal(Actor self, DockClientManager dockClientManager, int now)
		{
#if CAMEO_DEV_LOGGING
			if (!HarvDockQueueRowOn)
			{
				HarvSafeRefusal(self, "dock_reserved");
				return;
			}

			HarvDockRow(self, dockClientManager, "retreat_refused", now);
#endif
		}

		// One row per episode (a truck's refused or retreating hits no more than HarvSafeCA.EpisodeGapTicks apart), with the fields the PT1219 logs lacked.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HarvDockRow(Actor self, DockClientManager dockClientManager, string evt, int now)
		{
#if CAMEO_DEV_LOGGING
			if (decisionHub?.Decisions.Enabled != true)
				return;

			var open = harvEpisodeTick.TryGetValue(self.ActorID, out var last);
			var newEpisode = HarvSafeCA.NewEpisode(open, last, now);
			harvEpisodeTick[self.ActorID] = now;
			if (!newEpisode)
				return;

			if (harvEpisodeTick.Count > 512)
				foreach (var id in harvEpisodeTick.Where(kv => now - kv.Value > HarvSafeCA.EpisodeGapTicks).Select(kv => kv.Key).ToList())
					harvEpisodeTick.Remove(id);

			var host = dockClientManager.ReservedHost;
			var indice = resourceMapModule?.FindClosestIndiceFromCPos(self.Location);
			var health = self.TraitOrDefault<Health>();
			var age = harvDockSince.TryGetValue(self.ActorID, out var seen) ? now - seen.Since : -1;
			var near = host != null && AtDock(self, host);

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "harv_dock_queue")
				.Str("event", evt)
				.Str("actor", self.Info.Name)
				.Int("indice_x", indice?.IndiceIndex.X ?? -1)
				.Int("indice_y", indice?.IndiceIndex.Y ?? -1)
				.Int("load", self.Trait<Harvester>().Fullness)
				.Int("dock_id", dockClientManager.ReservedHostActor != null ? (int)dockClientManager.ReservedHostActor.ActorID : -1)
				.Int("res_age", age)
				.Int("near", near ? 1 : 0)
				.Int("hp_pct", health != null && health.MaxHP > 0 ? health.HP * 100 / health.MaxHP : 100));
#endif
		}
	}
}
