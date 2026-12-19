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

namespace OpenRA.Mods.CA.Traits
{
	// Offline acceptance only. Never feed times into bot decisions or grants.
	public static class ArmyActivationGate
	{
		public readonly record struct Coverage(long Ranked, long Eligible, long IndependentEligible);
		public readonly record struct Tick(int Number, long ArmyNs, long SimulationNs, long SlowestCallNs,
			bool SharedPool, bool Complete, long RollBytes);

		public static bool Pass(IReadOnlyList<Coverage> seats, int expectedSeats, IReadOnlyList<Tick> ticks, int lastTick)
		{
			if (seats == null || ticks == null || expectedSeats <= 0 || seats.Count != expectedSeats || lastTick <= 10)
				return false;

			foreach (var seat in seats)
				if (seat.Eligible <= 0 || seat.IndependentEligible != seat.Eligible ||
					seat.Ranked > seat.Eligible || seat.Ranked * 100m < seat.Eligible * 95m)
					return false;

			var expected = 11;
			decimal army = 0, simulation = 0;
			foreach (var tick in ticks)
			{
				if (tick.Number <= 10)
					continue;

				if (tick.Number != expected++ || !tick.Complete || !tick.SharedPool || tick.RollBytes != 0 ||
					tick.ArmyNs < 0 || tick.ArmyNs > 150000 || tick.SimulationNs <= 0 || tick.ArmyNs > tick.SimulationNs ||
					tick.SlowestCallNs < 0 || tick.SlowestCallNs >= 5000000)
					return false;

				army += tick.ArmyNs;
				simulation += tick.SimulationNs;
			}

			return expected - 1 == lastTick && army * 100 < simulation;
		}
	}
}
