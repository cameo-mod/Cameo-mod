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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>BOT-WORLD-MODEL-01 step 4 (Fable F1 on S4b): a pass is up to one tick old. An enemy that left the world since (it entered a transport) or died is still in the list,
	/// and CanBeViewedByPlayer on an out-of-world actor can answer true, so every reader skips such an entry; the old live walks (World.Actors) could never serve it.</summary>
	public static class TeamVisibleSetRules
	{
		public static bool ServesEntry(bool isInWorld, bool isDead) => isInWorld && !isDead;
	}

	/// <summary>
	/// BOT-WORLD-MODEL-01 step 4: the world-free core of the team visible-enemy set. A pass feeds candidates in actor-id order, each with a member bit mask
	/// (bit i = member i can view it); candidates nobody views are dropped. Two buffers: a reader holding the published list never sees it change while a pass
	/// builds the next one, and nothing is allocated per pass once the buffers have grown. The mask dictionary is looked up only, never iterated.
	/// </summary>
	public sealed class TeamVisibleSetCore<T>
		where T : class
	{
		public const int MaxMembers = 64;

		List<T> building = new();
		List<T> published = new();
		Dictionary<uint, ulong> buildingMasks = new();
		Dictionary<uint, ulong> publishedMasks = new();

		/// <summary>World tick of the last completed pass; -1 before the first.</summary>
		public int Tick { get; private set; } = -1;

		public IReadOnlyList<T> Items => published;

		public static ulong BitOf(int member) => member is >= 0 and < MaxMembers ? 1UL << member : 0UL;

		public void Begin()
		{
			building.Clear();
			buildingMasks.Clear();
		}

		/// <summary>Adds one candidate. Callers feed actor-id order; a candidate no member views (mask 0) is dropped.</summary>
		public void Add(uint id, T item, ulong mask)
		{
			if (mask == 0)
				return;

			building.Add(item);
			buildingMasks[id] = mask;
		}

		public void End(int tick)
		{
			(building, published) = (published, building);
			(buildingMasks, publishedMasks) = (publishedMasks, buildingMasks);
			Tick = tick;
		}

		/// <summary>The member's own answer for the candidate; false for a candidate no member viewed, or an unknown member.</summary>
		public bool IsVisibleTo(uint id, int member) =>
			publishedMasks.TryGetValue(id, out var mask) && (mask & BitOf(member)) != 0;
	}
}
