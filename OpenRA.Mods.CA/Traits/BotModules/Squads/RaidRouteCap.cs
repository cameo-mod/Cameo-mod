#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// The value cap of the small-squad raid pool (RAID-ROUTE-01 design note, section 2.2; ruling of the Orchestrator 2026-11-29). The first raid squad of the prior size (3 units) is ALWAYS allowed, by unit
	/// count, with no value bound; the share applies only to the value ABOVE that exempt value. Pure integer rules over numbers the caller read from the bot's own units.
	/// </summary>
	public static class RaidRouteCap
	{
		/// <summary>The size of the exempt first squad: the prior squad size. A learned larger squad size is not exempt beyond it.</summary>
		public const int FirstSquadUnits = 3;

		/// <summary>The number of units of the first squad that are exempt from the cap: min(squad size, 3).</summary>
		public static int ExemptUnits(int squadSize) => Math.Clamp(squadSize, 0, FirstSquadUnits);

		/// <summary>
		/// The value of the exempt part of the first squad: the sum of the values of its first <paramref name="exemptUnits"/> units (in the order they joined; a refill after a partial loss takes the vacated
		/// place by count, so the value is that of the units now in the first squad). An empty first squad exempts 0.
		/// </summary>
		public static long ExemptValue(IReadOnlyList<int> firstSquadUnitValues, int exemptUnits)
		{
			if (firstSquadUnitValues == null)
				return 0;

			long sum = 0;
			for (var i = 0; i < firstSquadUnitValues.Count && i < exemptUnits; i++)
				sum += Math.Max(0, firstSquadUnitValues[i]);

			return sum;
		}

		/// <summary>
		/// The cap: <c>poolValue &lt;= exemptValue + share * max(0, armyValue - exemptValue)</c>. <paramref name="armyValue"/> counts the seat's combat units that the wave minimum counts PLUS the units already in raid
		/// squads (peeling a unit never shrinks its own denominator). <paramref name="shareMilli"/> is value_share x 1000.
		/// </summary>
		public static bool Allows(long poolValue, long armyValue, long exemptValue, int shareMilli)
		{
			var exempt = Math.Max(0, exemptValue);
			var above = Math.Max(0, armyValue - exempt);
			return poolValue * 1000 <= (exempt * 1000) + ((long)Math.Max(0, shareMilli) * above);
		}

		/// <summary>
		/// True when one more unit of <paramref name="unitValue"/> may join the raid pool. The first squad's units (while fewer than <paramref name="exemptUnits"/> of them are in it) are always allowed; any other
		/// unit needs the cap. <paramref name="firstSquadCount"/> is the number of units now in the first squad.
		/// </summary>
		public static bool MayAddUnit(int firstSquadCount, int exemptUnits, long poolValue, long unitValue, long armyValue, long exemptValue, int shareMilli)
		{
			if (firstSquadCount < exemptUnits)
				return true;

			return Allows(poolValue + Math.Max(0, unitValue), armyValue, exemptValue, shareMilli);
		}
	}
}
