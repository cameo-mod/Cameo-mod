#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OpenRA.Mods.CA;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules
{
	// M2-e S1 (M2E_STRICT_ARMING_AUDIT_DESIGN_02 section 2, step 1): the one door for squad orders. S1 changes no behaviour: the door queues exactly what its caller
	// queued. DEV builds take the caller's file and line at compile time and count the orders per site; release builds have no caller information at all, so no
	// builder path is compiled into the release assembly. Strict arming (later slices) is the only change that makes the door refuse anything.
	public static class SquadOrderDoor
	{
#if CAMEO_DEV_LOGGING
		// DEV only (S1b): the orders issued at one site for one seat. FirstTick and LastTick are the world ticks of the first and the last order.
		public sealed class DevSiteTally
		{
			public int Issued;
			public int FirstTick;
			public int LastTick;

			// M2-e proof counters (M2E_AFTER_E2 part B). Mobile subjects checked at issue (0 = nothing checked at this site), and those of them without a live
			// squad lease at that moment (no lease, or another owner's).
			public int LeaseSubjects;
			public int UnleasedAtIssue;

			// Units the order gate took over for this site's orders, counted after the commit succeeded: unheld before, or held by another owner.
			public int PreemptUnleased;
			public int PreemptForeign;

			// Units of this site's emergency orders that went out after a successful commit with no lease holder and no takeover.
			public int EmergencyUnclaimed;

			// Shadow count: units of this site's orders that went out and that strict arming would have refused at the drain. Nothing is refused.
			public int RefusedAtDrain;
		}

		static readonly Dictionary<(OpenRA.Player Seat, string File, int Line), DevSiteTally> DevIssuedCounts = new();

		// The site of each queued order, so that a takeover committed later at the gate is counted at the site that issued it. Weak: an entry dies with its order.
		static readonly ConditionalWeakTable<Order, DevSiteTally> DevOrderSite = new();

		// Set only while Issue is inside QueueOrder: the bot tags the order it really queues (a deploy hold may rebuild it).
		static DevSiteTally devQueuing;

		public static void Issue(IBot bot, Order order, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
		{
			var key = (bot.Player, file, line);
			var site = DevSite(key);
			if (site != null)
				DevCountLeases(key.Item1, order, site);

			devQueuing = site;
			bot.QueueOrder(order);
			devQueuing = null;

			if (site == null)
				return;

			site.Issued++;
			site.LastTick = key.Item1.PlayerActor.World.WorldTick;
		}

		// DEV only: the bot calls this for the order it is about to queue.
		public static void DevTag(Order order)
		{
			if (devQueuing == null || order == null)
				return;

			DevOrderSite.AddOrUpdate(order, devQueuing);
			devQueuing = null;
		}

		// DEV only: the bot's order gate calls this once per unit, after a committed takeover.
		public static void DevNoteTakeover(Order queued, bool wasHeld)
		{
			if (queued == null || !DevOrderSite.TryGetValue(queued, out var site))
				return;

			if (wasHeld)
				site.PreemptForeign++;
			else
				site.PreemptUnleased++;
		}

		// DEV only: the bot's order gate calls this once per unit of a committed emergency order that went out with no lease holder and no takeover.
		public static void DevNoteEmergencyUnclaimed(Order queued)
		{
			if (queued != null && DevOrderSite.TryGetValue(queued, out var site))
				site.EmergencyUnclaimed++;
		}

		// DEV only: the bot's order gate calls this once per unit that went out and that strict arming would have refused.
		public static void DevNoteShadowRefusal(Order queued)
		{
			if (queued != null && DevOrderSite.TryGetValue(queued, out var site))
				site.RefusedAtDrain++;
		}

		// DEV only: returns the tallies since the last take and clears them. The S1b row writer takes them once per game, at game over.
		public static Dictionary<(OpenRA.Player Seat, string File, int Line), DevSiteTally> DevTakeAndReset()
		{
			var taken = new Dictionary<(OpenRA.Player Seat, string File, int Line), DevSiteTally>(DevIssuedCounts);
			DevIssuedCounts.Clear();
			return taken;
		}

		static DevSiteTally DevSite((OpenRA.Player Seat, string File, int Line) key)
		{
			if (key.Seat?.PlayerActor?.World is not { } world)
				return null;

			if (!DevIssuedCounts.TryGetValue(key, out var tally))
			{
				tally = new DevSiteTally { FirstTick = world.WorldTick };
				DevIssuedCounts[key] = tally;
			}

			return tally;
		}

		// Read only, before the queue call. Grouped orders count member by member. Without a lease service nothing is checked.
		static void DevCountLeases(OpenRA.Player seat, Order order, DevSiteTally site)
		{
			var leases = BotUnitLeases.Of(seat);
			if (leases == null)
				return;

			if (order.GroupedActors != null)
				foreach (var member in order.GroupedActors)
					DevCountSubject(leases, seat, member, site);
			else
				DevCountSubject(leases, seat, order.Subject, site);
		}

		// Buildings and the player actor have no movement and are not counted, and neither is a unit that another player owns by now (as the gate's own scope).
		static void DevCountSubject(IBotUnitLeases leases, OpenRA.Player seat, Actor subject, DevSiteTally site)
		{
			if (subject == null || subject.IsDead || subject.Owner != seat || !subject.Info.HasTraitInfo<IMoveInfo>())
				return;

			site.LeaseSubjects++;
			if (BotUnitLeases.DevUnheldBy(leases, subject, nameof(SquadManagerBotModuleCA)))
				site.UnleasedAtIssue++;
		}
#else
		public static void Issue(IBot bot, Order order) => bot.QueueOrder(order);
#endif
	}
}
