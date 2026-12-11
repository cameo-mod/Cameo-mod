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

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// PERF-UB-01 census (row ub_visit_census, design PERF_UB_CENSUS_01_DESIGN_01 706b9fb6): the own actors the unit builder used to find by walking the world,
	/// built once per world tick from the own-asset index. World-free so the tests can drive it. Each site keeps its own filters (owner, IsDead, IsInWorld) and only
	/// swaps its source, so a site reads the same actors as its walk:
	/// - <see cref="InWorld"/> replaces world.Actors: the in-world Unit entries and the in-world Building entries (a building with a positionable trait is already a
	///   Unit entry and is not added twice).
	/// - <see cref="Positionable"/> replaces ActorsHavingTrait&lt;IPositionable&gt;: every Unit entry plus every Stowed entry that is not dead. The census reads
	///   Unit + Stowed (Fable G1 ruling, Option A), so a unit in a transport, a garrison or a hangar still counts; a dead Stowed entry is skipped (Fable N2: the index
	///   sweep may not have dropped it yet this tick). Two walks (:3063, :3252) have no IsDead filter, so a passenger killed this tick before its dispose is the one
	///   case they count and the census does not.
	/// - <see cref="AliveInWorld"/> replaces the per-name counts over world.Actors (!IsDead): in-world, alive, by actor name.
	/// Order is the index order (Unit, then Stowed or Building, each in actor-id order), not world order; every site only counts, so order does not matter.
	/// Declared bot-only deviations (Fable rulings on 88079b0d): (1) a passenger killed this tick is not counted at :3063/:3252 (the correct value; the parity row
	/// shows it as stowed_dead); (3) <see cref="AliveInWorld"/> is a once-per-tick snapshot, so a kill later in the same tick is seen on the next tick;
	/// (4) G2: an own in-world actor that is neither a unit nor a building is in no source, and no site counts one.
	/// </summary>
	public sealed class OwnUnitCensus<TItem>
	{
		readonly List<TItem> inWorld = new();
		readonly List<TItem> positionable = new();
		readonly Dictionary<string, int> aliveInWorldByName = new(StringComparer.Ordinal);

		/// <summary>The world tick the census was built for (-1 = never).</summary>
		public int Tick { get; private set; } = -1;

		/// <summary>Dead Stowed entries skipped by this build (Fable ruling 1: the :3063/:3252 delta, shown in the DEV parity row as stowed_dead).</summary>
		public int StowedDeadSkipped { get; private set; }

		/// <summary>How many times the census was built (the DEV parity counter runs every 250th build).</summary>
		public int Builds { get; private set; }

		/// <summary>The source for a world.Actors walk.</summary>
		public IReadOnlyList<TItem> InWorld => inWorld;

		/// <summary>The source for an ActorsHavingTrait&lt;IPositionable&gt; walk.</summary>
		public IReadOnlyList<TItem> Positionable => positionable;

		/// <summary>Own in-world alive actors (units and buildings) of this name.</summary>
		public int AliveInWorld(string name) => aliveInWorldByName.GetValueOrDefault(name);

		public void Begin(int tick)
		{
			inWorld.Clear();
			positionable.Clear();
			aliveInWorldByName.Clear();
			StowedDeadSkipped = 0;
			Tick = tick;
			Builds++;
		}

		/// <summary>A Unit entry: always positionable (dead or not, in or out of the world: the trait walk yields it until its dispose).</summary>
		public void AddUnit(TItem item, string name, bool dead, bool isInWorld)
		{
			positionable.Add(item);
			if (isInWorld)
				AddInWorld(item, name, dead);
		}

		/// <summary>A Stowed entry: positionable unless dead (Fable N2). Never in the world (the census reads Unit + Stowed).</summary>
		public void AddStowed(TItem item, bool dead)
		{
			if (!dead)
				positionable.Add(item);
			else
				StowedDeadSkipped++;
		}

		/// <summary>A Building entry: in the world list when it is in the world and not already a Unit entry.</summary>
		public void AddBuilding(TItem item, string name, bool dead, bool isInWorld, bool alsoUnit)
		{
			if (isInWorld && !alsoUnit)
				AddInWorld(item, name, dead);
		}

		void AddInWorld(TItem item, string name, bool dead)
		{
			inWorld.Add(item);
			if (!dead)
				aliveInWorldByName[name] = aliveInWorldByName.GetValueOrDefault(name) + 1;
		}
	}
}
