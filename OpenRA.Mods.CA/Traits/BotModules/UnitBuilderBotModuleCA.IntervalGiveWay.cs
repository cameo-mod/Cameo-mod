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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// UNIT-INTERVAL-EMPTY-QUEUE-01, row ub_interval_giveway. UnitIntervals is a hard gate of the roll pool: when the interval-held type is the only one a queue can order, the pool is empty
	// and the queue stands idle until the interval ends (build 4: the Japan airfield on the Zero's 1500 ticks, the only aircraft before the tech center). With the row on an interval only
	// chooses between units: the roll runs as before; when it has nothing and the queue holds nothing but can build a combat unit an interval holds, it runs once more with those intervals
	// set aside, and the gate after the pick is asked the same way. Only a mobile combat unit gives way: an unarmed type keeps its interval (before the spawning pool the Overlord is the
	// only unit of the Zerg queue and must not be chained). Every other gate (delay, limit, capturer, aircraft, harvester, cash) stays.
	public partial class UnitBuilderBotModuleCA
	{
		AblationLatch ablateIntervalGiveWay;

		/// <summary>ub_interval_giveway: the row is on and not ablated; it is a rule of the unit roll.</summary>
		bool IntervalGiveWayOn => UnitRollOn && Info.IntervalGiveWay && !ablateIntervalGiveWay.Off(player, AblationIds.UbIntervalGiveWay);

		// True only during the second roll and the gate call that follows it (ShouldBuildRejectCore reads it); false everywhere else, so no other caller sees a waived interval.
		bool intervalsSetAside;

		/// <summary>This type's interval is set aside: the second roll or its gate is running and the type is a mobile combat unit.</summary>
		public static bool IntervalYields(bool setAside, ActorInfo actor) =>
			setAside && actor != null && AdaptiveCounterProduction.IsMobileCombat(actor);

		/// <summary>The give-way test after a roll that named nothing: the queue holds nothing, this pass's own orders included, and can build a combat unit a running interval holds.</summary>
		public static bool IntervalGiveWayDue(IEnumerable<ActorInfo> buildable, IReadOnlyDictionary<string, int> running, int queued, int pending) =>
			queued == 0 && pending == 0 && buildable.Any(a => running.ContainsKey(a.Name) && IntervalYields(true, a));

		bool IntervalSetAsideFor(string name) =>
			intervalsSetAside && world.Map.Rules.Actors.TryGetValue(name, out var actor) && IntervalYields(true, actor);

		ActorInfo ChooseWithIntervalsSetAside(ProductionQueue queue, HashSet<string> skip)
		{
			intervalsSetAside = true;
			UbSubStart(0);
			var unit = ChooseRollUnit(queue, skip);
			UbSubStop(0);
			UbRollDone(true, unit != null);
			intervalsSetAside = false;
			if (unit != null)
				IntervalGiveWayLog(queue.Info.Type, unit.Name);

			return unit;
		}

		// unit_roll.csv (DEV only): the unit the second roll named for an otherwise empty queue.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void IntervalGiveWayLog(string queueType, string unit)
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;

			RollLog($"{world.WorldTick},{System.Array.IndexOf(world.Players, player)},ub_interval_giveway,{unit},{queueType},");
#endif
		}
	}
}
