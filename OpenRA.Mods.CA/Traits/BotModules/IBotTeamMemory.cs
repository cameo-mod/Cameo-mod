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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>Read-only access to the team's positive ore records in stable observation order.</summary>
	public interface IKnownHarvesterOre
	{
		bool HasKnownOre { get; }
		bool HasOreAt(CPos cell);
		IEnumerable<KeyValuePair<CPos, string>> PositiveCells();
	}

	/// <summary>
	/// BOT-WORLD-MODEL-01 step 5 slice 1 (layer L1, neutral): the enemy memory one shared-vision team keeps, written once per team and read by every member.
	/// Fog honest: a record comes only from the step 4 team visible set or from a member's FrozenActorLayer (with today's Hidden/Shrouded skip), and the same
	/// forget rule as the per-bot BotFogMemory applies, except that a cell counts as seen again when ANY living member sees it.
	///
	/// Slice 1 declares only what it can serve honestly: <see cref="Armed"/> and <see cref="Generation"/>. The record members of brief 01 (<c>Remembered(Player)</c> and
	/// <c>TryGet(uint, out ObservedActor)</c>) are NOT here: <c>ObservedActor</c> is an internal type of the Cameo assembly (it carries the style appearance of the
	/// observed style provider) and moving it needs a compiler. They live on the internal <c>TeamMemoryBoard</c> and are read through <c>Situation.Remembered</c>, the
	/// one read door. <c>Regions</c> (slice 2), <c>EnemyValueNear</c> (slice 5) and <c>Contacts</c> (slice 4) are declared when their slices implement them.
	/// </summary>
	public interface IBotTeamMemory
	{
		/// <summary>The switch is on, this bot joined its team's memory board AND the board served the last observation of this bot (a pass over the work budget, or one whose
		/// members are not all on the step 4 board, is declined whole and the bot keeps its own table). Readers keep the old per-bot path when false.</summary>
		bool Armed { get; }

		/// <summary>Grows on every completed write pass of the team's board; 0 before the first. A reader that caches a view of the table compares it with this.</summary>
		int Generation { get; }

		/// <summary>
		/// Slice 5 (row bwm_harvester_counts): the enemy counts per resource-map indice from REMEMBERED enemy records (the team table where the board serves, else the bot's own table:
		/// never the live engine counts), shared per world tick. False when the row is off or ablated, or the bot has no memory: the reader keeps the engine counts. The view is shared;
		/// callers never mutate it.
		/// </summary>
		bool TryEnemyIndiceView(ResourceMapBotModule map, out IndiceEnemyView view);

		/// <summary>
		/// Slice 5 (the host of engine option FogHonestSiteThreat, P1-T seam <c>IBotSiteThreatSource.TryKnownSiteThreat</c>): the five values of <c>KnownSiteThreat</c> for one indice, from the same remembered view as
		/// <see cref="TryEnemyIndiceView"/> (own unit and base counts raw, the neighbour count, the two neighbourhood sums). False when the row is off or ablated or there is no memory.
		/// </summary>
		bool TryKnownSiteCounts(ResourceMapBotModule map, int index, out int ownUnit, out int ownBase, out int neighbourCount, out int nearbyUnit, out int nearbyBase);

		/// <summary>
		/// Slice 8a (row fog_resource_view): what the team remembers about the valuable ore of region <paramref name="index"/> of <paramref name="map"/> (cells, amount, the engine's centre rule, oldest age, any never-seen
		/// authored cell), instead of the live <c>ResourceCellsCount</c> / <c>ResourceCellsCenter</c>. False when the row is off or ablated, the board is not joined (the team memory it needs is off) or there is no layer:
		/// the reader keeps the live layer.
		/// </summary>
		bool TryResourceIndiceView(ResourceMapBotModule map, int index, out IndiceResourceView view);

		/// <summary>Slice 8a: the remembered ore of one cell (type, amount, ticks since the team last saw it). True = the view serves, and type null with amount 0 means no ore is known on the cell. False = the row is off or ablated, there is no board, or the map has no resource layer: the reader keeps the live layer.</summary>
		bool TryResourceAt(CPos cell, out string type, out int amount, out int ageTicks);

		/// <summary>Null only when the team ore service declines. An empty table is a valid answer.</summary>
		IKnownHarvesterOre HarvesterOre();

		/// <summary>
		/// Slice 8b (row fog_resource_sites over fog_resource_view): the ore of one cell AS THE TEAM CAN KNOW IT NOW: the live type and density when a living member of the shared-vision team sees the cell this tick
		/// (the visibility test runs before the value is read), else the remembered record (type null and amount 0 = no ore known). True = the view serves. False = row off or ablated, no board, no resource layer: the
		/// reader keeps the live layer.
		/// </summary>
		bool TryResourceTypeNow(CPos cell, out string type, out int amount);

		/// <summary>Slice 8b follow-up: raised with the cell when the believed ore of a cell changes (a sighting that differs from the record). A reader that caches a scan over <see cref="TryResourceTypeNow"/> marks the cell dirty.</summary>
		event System.Action<CPos> ResourceBeliefChanged;
	}
}
