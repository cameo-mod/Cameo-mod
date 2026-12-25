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
using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// DEFENCE-ON-SIGHT-01 (USER 12-23; Orchestrator ruling 12-23): until the second refinery stands no ground defence starts, unless an armed enemy was seen near or
	/// heading for the base, or a base building was hit. The first of these opens the gate for the rest of the game; losing a refinery does not close it again.
	/// Pure state, no world. Every distance derives from the one radius the defence-need gate already uses (DefenceNeedRadius); there is no number of its own.
	/// </summary>
	public sealed class DefenceSightGate
	{
		public enum Reason { Closed, SecondRefinery, SeenNear, SeenHeading, BaseHit }

		/// <summary>Ticks between two looks around the yards, as in the defence-need gate.</summary>
		public const int LookTicks = 25;

		readonly Dictionary<(uint Yard, uint Enemy), int> farthest = [];

		public Reason Opened { get; private set; } = Reason.Closed;

		public bool IsClosed => Opened == Reason.Closed;

		/// <summary>How far around a yard a seen enemy is followed: twice the near radius.</summary>
		public static int WatchCells(int nearCells) => 2 * Math.Max(1, nearCells);

		/// <summary>An enemy that came this much closer to a yard since it was first seen is heading for it: a quarter of the near radius.</summary>
		public static int ClosingCells(int nearCells) => Math.Max(1, nearCells / 4);

		void Open(Reason reason)
		{
			if (!IsClosed)
				return;

			Opened = reason;
			farthest.Clear();
		}

		// DEFENCE-ON-FIRST-SIGHT-01: with that row an unseen enemy keeps the second refinery from opening the gate.
		public void NoteRefineries(int standing, bool enemySeen = true)
		{
			if (standing >= 2 && enemySeen)
				Open(Reason.SecondRefinery);
		}

		/// <summary>An own building was hit by an enemy, <paramref name="cells"/> from the nearest own yard.</summary>
		public void NoteHit(int cells, int nearCells)
		{
			if (cells <= Math.Max(1, nearCells))
				Open(Reason.BaseHit);
		}

		/// <summary>An armed enemy this player can see now, <paramref name="cells"/> from an own yard.</summary>
		public void NoteSeen(uint yard, uint enemy, int cells, int nearCells)
		{
			if (!IsClosed)
				return;

			if (cells <= Math.Max(1, nearCells))
			{
				Open(Reason.SeenNear);
				return;
			}

			if (cells > WatchCells(nearCells))
				return;

			var key = (yard, enemy);
			if (!farthest.TryGetValue(key, out var far) || cells > far)
				farthest[key] = cells;
			else if (far - cells >= ClosingCells(nearCells))
				Open(Reason.SeenHeading);
		}

		/// <summary>Whether one of the queues that build a type is a defence queue.</summary>
		public static bool InDefenceQueue(IEnumerable<string> built, ICollection<string> defenceQueues) => built.Any(defenceQueues.Contains);

		/// <summary>Whether a ground defence start is held. A turtle may start one while the gate is closed.</summary>
		public static bool Holds(bool closed, bool turtle, int groundDefencesOwnedOrQueued) =>
			closed && !(turtle && groundDefencesOwnedOrQueued == 0);
	}
}
