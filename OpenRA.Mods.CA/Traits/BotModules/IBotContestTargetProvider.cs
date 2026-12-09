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
	/// <summary>
	/// A resource field the bot has OBSERVED the enemy settling (a refinery from a valid frozen snapshot, harvesters seen working) AND outmatches: its own army is at or above the engage line over the enemy strength the bot observes
	/// there. The expansion planner publishes it instead of marking the field down (CRAWL-LEARN-01 F6d, USER 12-06 "contest the middle"). Nothing here is a read of a hidden actor: <see cref="EnemyCells"/> are the cells of the
	/// sightings the observed-enemy seam holds, <see cref="EnemyStrength"/> is the observed strength (credits) and <see cref="OwnStrength"/> the bot's own army value.
	/// </summary>
	public readonly struct BotContestTarget
	{
		public BotContestTarget(int fieldIndex, CPos center, IReadOnlyList<CPos> enemyCells, int enemyStrength, int ownStrength, int linePermille, int tick)
		{
			FieldIndex = fieldIndex;
			Center = center;
			EnemyCells = enemyCells;
			EnemyStrength = enemyStrength;
			OwnStrength = ownStrength;
			LinePermille = linePermille;
			Tick = tick;
		}

		/// <summary>The planner's resource-map index of the field.</summary>
		public int FieldIndex { get; }

		/// <summary>The field's centre.</summary>
		public CPos Center { get; }

		/// <summary>Cells of the observed enemy refineries and harvesters on the field: the targets to kill (the consumer resolves them to actors through its own fog-honest means).</summary>
		public IReadOnlyList<CPos> EnemyCells { get; }

		/// <summary>The enemy strength the bot observes at the field, in credits.</summary>
		public int EnemyStrength { get; }

		/// <summary>The bot's own army value at the time, in credits.</summary>
		public int OwnStrength { get; }

		/// <summary>The engage line that was met (per mille of the enemy strength the own army must reach).</summary>
		public int LinePermille { get; }

		/// <summary>The world tick of the planner's scoring pass that published it.</summary>
		public int Tick { get; }
	}

	/// <summary>
	/// The seam the army (ARMY-BLOB F1) reads to contest an enemy settlement the bot outmatches (CRAWL-LEARN-01 F6d). Providers live in OpenRA.Mods.Cameo and must not be referenced by name here; a disabled or absent provider
	/// reports nothing. The list is the targets of the planner's latest scoring passes only (empty once they are older than two re-plan periods).
	/// </summary>
	public interface IBotContestTargetProvider
	{
		IReadOnlyList<BotContestTarget> ContestTargets { get; }
	}
}
