#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// LEARN-SIGNAL-PRODUCERS-02: the producer of harv.value_per_refinery. DEV only and observation only: it reads own refineries and their
	// docks at the existing demand decision and issues nothing.
	public partial class HarvesterBotModuleCA : IBotLearnSignals
	{
		readonly LearnSignalSet normSignals = new();
		readonly HarvNormSignalCA normWindow = new();
		readonly Dictionary<IDockHost, int> normAtDock = new();
		LearnKnob normKnob;
		bool normSampled;

		partial void LearnValueLook(ValueDemand demand, long queued)
		{
			// Only a decision the norm itself makes: not the rebuy hold, not the income edge above it, nothing still in production.
			if (resourceMapModule == null || demand.Held || demand.Demand != demand.Norm || queued != 0
				|| !HarvNormSignalCA.Marginal(demand.Live, demand.Demand))
			{
				normWindow.Reset();
				return;
			}

			normKnob ??= normSignals.Declare(HarvesterRefineryCap.Knob, HarvNormSignalCA.Floor, () => normSampled);
			normSampled = true;
			normWindow.Begin(demand.Norm);

			// A dock is reserved when a truck starts its trip home; only the trucks that are there can show a wait.
			normAtDock.Clear();
			foreach (var h in harvesters.Values)
			{
				if (h.Actor.IsDead || !h.Actor.IsInWorld)
					continue;

				var host = h.Actor.TraitOrDefault<DockClientManager>()?.ReservedHost;
				if (host != null && AtDock(h.Actor, host))
					normAtDock[host] = normAtDock.GetValueOrDefault(host) + 1;
			}

			foreach (var a in refineries.Actors)
			{
				if (a.IsDead || !a.IsInWorld || SpawningRefinery(a))
					continue;

				var reserved = 0;
				var atOneDock = 0;
				foreach (var dock in a.TraitsImplementing<IDockHost>())
				{
					reserved += dock.ReservationCount;
					atOneDock = Math.Max(atOneDock, normAtDock.GetValueOrDefault(dock));
				}

				normWindow.Note(a.ActorID, reserved, atOneDock, world.Map.FindTilesInCircle(a.Location, HarvNormSignalCA.OreRadiusCells).Any(ValuableOreCell));
			}

			var vote = normWindow.Vote();
			if (vote > 0)
				normKnob.Raise();
			else if (vote < 0)
				normKnob.Lower();
		}

		void IBotLearnSignals.CollectLearnSignals(in LearnGameEnd end, ICollection<LearnSignal> into)
		{
			normSignals.Collect(end, into);
			if (normKnob != null && CameoTelemetry.Enabled(world))
				Log.Write("debug", $"M9-03 seat={player.InternalName} tick={end.Ticks} knob={normKnob.Name} raised={normKnob.RaiseCount} lowered={normKnob.LowerCount}");
		}
	}
}
#endif
