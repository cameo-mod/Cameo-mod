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
	// CONSOLIDATE-FINISH row G, G-REF-0 (CONSOLIDATE_FINISH_ROW_G_DESIGN_02 sections 3.1 and 4). Pure count of the refineries in the base-builder queues.
	// Nothing in a release code path reads it yet: the DEV row ref_owner_shadow is its only caller (G-REF-1 switches the law to it).
	public static class RefineryInFlightCA
	{
		/// <summary>
		/// Counts the refinery entries of <paramref name="queues"/> (each queue in its order, head first).
		/// All = refinery entries in every position of every queue. Bound = those whose OWN entry is bound (it already holds an anchor).
		/// Unbound = those whose own entry is not bound: counted per entry, never All minus an outside count of bindings (review condition C1),
		/// so it cannot go below 0. HeadOnly = queues whose first entry is a refinery (today's recount in BaseBuilderBotModuleCA).
		/// The bound flag of an entry that is not a refinery is ignored.
		/// </summary>
		public static (int All, int Bound, int Unbound, int HeadOnly) Count(
			IEnumerable<IReadOnlyList<(string Item, bool Bound)>> queues, ICollection<string> refineryTypes)
		{
			var all = 0;
			var bound = 0;
			var unbound = 0;
			var headOnly = 0;
			if (queues == null || refineryTypes == null)
				return (all, bound, unbound, headOnly);

			foreach (var queue in queues)
			{
				if (queue == null)
					continue;

				for (var i = 0; i < queue.Count; i++)
				{
					var entry = queue[i];
					if (entry.Item == null || !refineryTypes.Contains(entry.Item))
						continue;

					all++;
					if (entry.Bound)
						bound++;
					else
						unbound++;

					if (i == 0)
						headOnly++;
				}
			}

			return (all, bound, unbound, headOnly);
		}
	}
}
