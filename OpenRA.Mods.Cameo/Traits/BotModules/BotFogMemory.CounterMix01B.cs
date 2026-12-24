#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	internal sealed partial class BotFogMemory
	{
		Dictionary<uint, int> counterMixKnownDeaths;
		CounterMixObservation counterMixObservation;

		internal CounterMixObservation BeginCounterMixObservation(int memoryTicks)
		{
			if (counterMixKnownDeaths == null)
			{
				counterMixKnownDeaths = new();
				viewer.World.ActorRemoved += ObserveCounterMixDeath;
			}

			var now = viewer.World.WorldTick;
			foreach (var pair in counterMixKnownDeaths)
				if ((long)now - pair.Value > info.ObservationTimeoutTicks)
					counterMixKnownDeaths.Remove(pair.Key);

			counterMixObservation = new CounterMixObservation(now, memoryTicks);
			return counterMixObservation;
		}

		internal bool CounterMixDeathKnown(uint id) => counterMixKnownDeaths?.ContainsKey(id) == true;

		internal void StopCounterMixObservation()
		{
			if (counterMixKnownDeaths == null)
				return;

			viewer.World.ActorRemoved -= ObserveCounterMixDeath;
			counterMixKnownDeaths = null;
			counterMixObservation = null;
		}

		void ObserveCounterMixDeath(Actor actor)
		{
			if (counterMixKnownDeaths == null || !actor.IsDead || actor.Owner == null || actor.OccupiesSpace == null
				|| viewer.RelationshipWith(actor.Owner) != PlayerRelationship.Enemy)
				return;

			if (!CanObserveCounterMixDeath(actor, viewer))
			{
				if (!TeamReads(actor.Owner))
					return;

				var seenByAlly = false;
				foreach (var ally in viewer.World.Players)
					if (ally != viewer && !ally.NonCombatant && ally.IsAlliedWith(viewer) && CanObserveCounterMixDeath(actor, ally))
					{
						seenByAlly = true;
						break;
					}

				if (!seenByAlly)
					return;
			}

			counterMixKnownDeaths[actor.ActorID] = viewer.World.WorldTick;
			counterMixObservation.ForgetVisibleDeath(actor.ActorID);
		}

		static bool CanObserveCounterMixDeath(Actor actor, OpenRA.Player observer) =>
			observer.Shroud?.IsVisible(actor.Location) == true && actor.CanBeViewedByPlayer(observer);
	}
}
