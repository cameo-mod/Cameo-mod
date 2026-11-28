#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.Player)]
	[Desc("The arsenal ledger (AI_ARCHITECTURE.md §12.3, phase CA-1): per actor type, how many this player created and",
		"lost, the value lost, and the value of what that type destroyed, broken down by victim type. Filled by Cameo's",
		"UpdatesPlayerStatistics shadow; read only by bot code and the match log. Never synced, never read by the simulation.")]
	public class BotArsenalLedgerInfo : TraitInfo<BotArsenalLedger> { }

	public class BotArsenalLedger
	{
		public sealed class Entry
		{
			public int Created;

			// How many of this type the player owns right now. Created and Lost are match totals and do not give this: a captured,
			// sold, transformed or otherwise disposed actor changes it without a creation or a kill.
			public int Alive;
			public int Lost;
			public int LostValue;
			public int KilledValue;

			// Victim type -> value this attacker type destroyed of it: the data a per-type combat factor is fitted from.
			public readonly Dictionary<string, int> KilledValueByVictim = new(StringComparer.Ordinal);
		}

		readonly Dictionary<string, Entry> byType = new(StringComparer.Ordinal);

		public IReadOnlyDictionary<string, Entry> ByType => byType;

		Entry Of(string type)
		{
			if (!byType.TryGetValue(type, out var entry))
				byType[type] = entry = new Entry();

			return entry;
		}

		public void RecordCreated(string type) => Of(type).Created++;

		void Enter(string type) => Of(type).Alive++;

		void Leave(string type)
		{
			var entry = Of(type);
			if (entry.Alive > 0)
				entry.Alive--;
		}

		/// <summary>
		/// One actor's place in the live counts. It is counted in at most one ledger at a time and leaves exactly once, whatever order
		/// the kill, the disposal and owner changes arrive in. A player without a ledger (null) is simply not booked.
		/// </summary>
		public struct LiveToken
		{
			bool counted;

			public void Enter(BotArsenalLedger owner, string type)
			{
				if (counted)
					return;

				counted = true;
				owner?.Enter(type);
			}

			public void Leave(BotArsenalLedger owner, string type)
			{
				if (!counted)
					return;

				counted = false;
				owner?.Leave(type);
			}

			public void Move(BotArsenalLedger from, BotArsenalLedger to, string type)
			{
				if (!counted || ReferenceEquals(from, to))
					return;

				from?.Leave(type);
				to?.Enter(type);
			}
		}

		public void RecordLost(string type, int value)
		{
			var entry = Of(type);
			entry.Lost++;
			entry.LostValue += value;
		}

		public void RecordKill(string attackerType, string victimType, int value)
		{
			var entry = Of(attackerType);
			entry.KilledValue += value;
			entry.KilledValueByVictim[victimType] = entry.KilledValueByVictim.GetValueOrDefault(victimType) + value;
		}

		/// <summary>Types ordered by what they destroyed, then lost: the ledger as the match log prints it.</summary>
		public IEnumerable<KeyValuePair<string, Entry>> Ordered() =>
			byType.OrderByDescending(kv => kv.Value.KilledValue).ThenByDescending(kv => kv.Value.LostValue).ThenBy(kv => kv.Key, StringComparer.Ordinal);
	}
}
