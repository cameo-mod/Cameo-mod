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

using System.Collections.Frozen;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 7 (L0, brief BWM_STEP7_L0_AT_LOAD_BRIEF_01): the static tables of the map, built once per world in the loading screen and shared by every bot.
	/// Each table is public map data only (terrain, starting resources, neutral map actors): no actor state of any player, no enemy fact, no learned value, so it is fog honest
	/// by construction. A table is independent: its own switch, its own <c>Ready</c>, a <c>Generation</c> that only grows. A reader that finds a table absent or not ready keeps
	/// its own per-bot build, so the result with the row off is the code that ran before.
	/// </summary>
	public interface IBotMapModel
	{
		/// <summary>The resource-field table built for exactly this set of valuable resource types, or null when none was built (switch off, no bot reads it, another set).</summary>
		IBotResourceFieldTable ResourceFieldsFor(FrozenSet<string> valuableTypes);

		/// <summary>Table 4: the neutral blocking actors, or null when none was built (switch off, no squad manager reads it).</summary>
		IBotNeutralBlockerTable NeutralBlockers { get; }

		/// <summary>Table 3: the multiplayer spawn cells of the map, or null when none was built (switch off, no scout reads it).</summary>
		IBotSpawnPointTable SpawnPoints { get; }
	}

	/// <summary>
	/// Table 3 (brief slice 3, the static spawn part of the scout tables only): the cells of the map's <c>mpspawn</c> actors, in the map's actor-definition order. Public map data
	/// (the same for every player, no actor state). The region index of a cell depends on a bot's own region space, so the table keeps cells and each reader maps them itself.
	/// </summary>
	public interface IBotSpawnPointTable
	{
		bool Ready { get; }

		/// <summary>Only grows. The table is static, so it is 1 once built and 0 before.</summary>
		int Generation { get; }

		/// <summary>The spawn cells in the map's actor-definition order. Shared by every reader: never modify.</summary>
		IReadOnlyList<CPos> Cells { get; }
	}

	/// <summary>The rule of table 3, pure: the regions of the spawn cells other than the reader's own start. The same chain the scout's own build applies (ScoutBotModule.EnemySpawnRegions).</summary>
	public static class SpawnRegionRules
	{
		public const string SpawnActor = "mpspawn";

		public static HashSet<int> RegionsOf(IEnumerable<CPos> cells, System.Func<CPos, int> indexOf, int own)
		{
			var regions = new HashSet<int>();
			foreach (var cell in cells)
			{
				var i = indexOf(cell);
				if (i >= 0 && i != own)
					regions.Add(i);
			}

			return regions;
		}
	}

	/// <summary>
	/// Table 4 (brief slice 4): the actors a stalemate route treats as terrain: alive, in the world, owned by a non-playable (neutral) player, occupying space, not mobile.
	/// Kept from the load snapshot and the world's add/remove events (an owner change is a remove and an add), so the first stalemate route query of a squad manager is a copy
	/// and not a walk of every actor.
	/// </summary>
	public interface IBotNeutralBlockerTable
	{
		bool Ready { get; }

		/// <summary>Only grows (the table is event driven, so it is 1 once built).</summary>
		int Generation { get; }

		/// <summary>A new dictionary of the neutral blockers as of now, in ascending actor id order, each re-checked (alive, in world, owner non-playable). The cell arrays are shared: never modify.</summary>
		Dictionary<uint, CPos[]> Snapshot();
	}

	/// <summary>The rule of table 4, pure. The same conjunction the per-manager walk applies (SquadManagerBotModuleCA.Stalemate.cs StalemateNeutralBlockers).</summary>
	public static class StalemateNeutralRules
	{
		public static bool Qualifies(bool isDead, bool inWorld, bool hasOwner, bool ownerPlayable, bool occupiesSpace, bool isMobile) =>
			!isDead && inWorld && hasOwner && !ownerPlayable && occupiesSpace && !isMobile;
	}

	/// <summary>
	/// Table 1: the valuable resource cells grouped into 8-connected fields (REF-1 field model), plus the cells of the neutral seed-spreading resource actors, both as the
	/// map reads at load. The field list is in the planner's own order (each field's cells X then Y, fields by their smallest cell), so a field's id is its index.
	/// </summary>
	public interface IBotResourceFieldTable
	{
		bool Ready { get; }

		/// <summary>Only grows. The table is static, so it is 1 once built and 0 before.</summary>
		int Generation { get; }

		/// <summary>The valuable resource types the table was built with.</summary>
		FrozenSet<string> ValuableTypes { get; }

		/// <summary>The fields, in the planner's order. Shared by every reader: never modify.</summary>
		IReadOnlyList<IReadOnlyList<CPos>> Fields { get; }

		/// <summary>The cells of the enabled seed-spreading resource actors, in the world's actor-trait order, as they stood at load. Shared: never modify.</summary>
		IReadOnlyList<CPos> Spreaders { get; }

		/// <summary>
		/// True once a valuable cell has entered or left the table's cell set since the build (a latch, never reset). The table is then not what a fresh scan would build:
		/// a reader that has not taken it yet builds its own, as before. LIVE map-wide read, unchanged from the per-bot watch it replaces: step 5's fog-honest resource view owns it.
		/// </summary>
		bool CellsDirty { get; }

		/// <summary>A reader keeps the change watch alive until it has taken or dropped the table. Pair every Watch with one Release.</summary>
		void Watch();

		void Release();
	}
}
