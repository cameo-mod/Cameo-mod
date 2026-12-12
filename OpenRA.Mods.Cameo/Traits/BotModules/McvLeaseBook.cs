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
using System.Linq;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>How an MCV's field lease ended (the DEV stream records it).</summary>
	public enum McvLeaseEnd
	{
		/// <summary>The MCV is gone: deployed into a yard, dead or no longer ours (the planner's holder-gone sweep).</summary>
		HolderGone = 1,

		/// <summary>McvSafe aborted the trip (zone or threat) and parked the field.</summary>
		Abort = 2,

		/// <summary>Row mcv_lease_stall_release: the MCV has not changed cell for McvLeaseStallTicks.</summary>
		Stall = 3,

		/// <summary>The saved site became short-range, active-crawl, parked or otherwise ineligible.</summary>
		SiteInvalidated = 4,

		/// <summary>M2-d (switch McvSingleIssuer, Fable condition C1): another owner or purpose took the live MCV's unit lease, so its field reservation ends too.</summary>
		LeaseLost = 5,
	}

	/// <summary>
	/// CONSOLIDATE-03 P8 (a) (CONSOLIDATE_03_P8_DESIGN_01.md): the ONE record of "this MCV is heading for this field". It replaces the planner's bare inflightMcvSites map; every grant,
	/// release and read goes through it, so the lifecycle (granted, moving, released by holder gone / abort / stall / invalidated site) is in one place. The book orders nothing: the engine's
	/// McvExpansionManager stays the only owner of MCV move and deploy orders. Pure, no world.
	/// </summary>
	public sealed class McvLeaseBook
	{
		/// <summary>`Generation` (UBA-CORE-01b) is the BotUnitLeaseRegistry token (64-bit) of the MCV's unit lease at grant time, 0 = none stamped. It lets a late release name the grant it means.</summary>
		public readonly record struct Lease(int Field, CPos Center, int GrantTick, CPos LastCell, int LastMoveTick, long Generation = 0);

		readonly Dictionary<uint, Lease> leases = new();

		public int Count => leases.Count;

		/// <summary>Grants (or re-grants: a later hand-out replaces the lease and restarts its movement clock) the lease of <paramref name="id"/> on a field.</summary>
		public void Grant(uint id, int field, CPos center, CPos mcvCell, int tick, long generation = 0) => leases[id] = new Lease(field, center, tick, mcvCell, tick, generation);

		/// <summary>Ends the lease of <paramref name="id"/>. False = it held none.</summary>
		public bool Release(uint id) => leases.Remove(id);

		/// <summary>
		/// UBA-CORE-01b: token-required. Ends the lease only when `generation` is EXACTLY the token stamped on the grant: a stale token
		/// (the MCV was re-granted since) leaves it, and there is no zero wildcard any more (R_LEASE_MERGE_01 #2): 0 matches only a grant
		/// that was stamped 0 (unversioned), never a stamped one. The plain <see cref="Release(uint)"/> stays the legacy unconditional end.
		/// </summary>
		public bool Release(uint id, long generation) =>
			leases.TryGetValue(id, out var l) && l.Generation == generation && leases.Remove(id);

		/// <summary>The registry token stamped on <paramref name="id"/>'s grant, 0 = none or unstamped.</summary>
		public long GenerationOf(uint id) => leases.TryGetValue(id, out var l) ? l.Generation : 0;

		public bool Holds(uint id) => leases.ContainsKey(id);

		/// <summary>Reads the current lease, including its target centre, before a deployed MCV lease is released.</summary>
		public bool TryGet(uint id, out Lease lease) => leases.TryGetValue(id, out lease);

		/// <summary>The leased field index of <paramref name="id"/>, -1 = none.</summary>
		public int FieldOf(uint id) => leases.TryGetValue(id, out var l) ? l.Field : -1;

		/// <summary>A snapshot of the ids that hold a lease (the sweep releases while it walks).</summary>
		public uint[] Ids() => leases.Keys.ToArray();

		/// <summary>The centres of every leased field (the claim filter reads these).</summary>
		public IEnumerable<CPos> Centers()
		{
			foreach (var l in leases.Values)
				yield return l.Center;
		}

		/// <summary>Adds the centres of every lease except <paramref name="exceptId"/>'s (the separation avoid list of that MCV's next field).</summary>
		public void AddCentersExcept(uint exceptId, List<CPos> into)
		{
			foreach (var kv in leases)
				if (kv.Key != exceptId)
					into.Add(kv.Value.Center);
		}

		/// <summary>The MCV stands on <paramref name="cell"/> at <paramref name="tick"/>: a changed cell restarts the movement clock of its lease.</summary>
		public void Note(uint id, CPos cell, int tick)
		{
			if (leases.TryGetValue(id, out var l) && l.LastCell != cell)
				leases[id] = l with { LastCell = cell, LastMoveTick = tick };
		}

		/// <summary>The lease of <paramref name="id"/> exists and its MCV has not changed cell for at least <paramref name="stallTicks"/> (0 or less = never).</summary>
		public bool Stalled(uint id, int tick, int stallTicks) => leases.TryGetValue(id, out var l) && IsStalled(l.LastMoveTick, tick, stallTicks);

		/// <summary>No cell change for <paramref name="stallTicks"/> ticks or more. Pure.</summary>
		public static bool IsStalled(int lastMoveTick, int tick, int stallTicks) => stallTicks > 0 && tick - lastMoveTick >= stallTicks;
	}
}
