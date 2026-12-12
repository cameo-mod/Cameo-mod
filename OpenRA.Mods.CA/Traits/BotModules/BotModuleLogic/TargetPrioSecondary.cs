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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// FOCUS-FIRE P0 part B (USER: focus fire = P0; MICRO_01 failure 3: 78-93% of the shooter slots stay free). The secondary focus of the exact-kill allocator:
	/// a shooter the primary plan left free (no volley inside the plan horizon: still on its way, reloading, out of range) is put on the best uncovered target
	/// it can reach inside the longer secondary horizon, so its fire joins the squad's instead of going to whatever the engine picks. It runs inside
	/// PlanAllocator after the last group, on the same targets, needs and margin; it is not a second planner.
	/// Rules: a target takes a secondary shooter only while the damage already planned on it plus this shooter's volley stays within its need (the ledger-adjusted health
	/// still to deal, no margin: the primary margin allows a deliberate overshoot of the exact kill, a secondary never does), so a secondary never pushes a target past lethal
	/// (the minimum-overkill rule); a target with no need left (covered or held) takes none; the
	/// order of preference is: the target the shooter already had (stability), then the highest priority group, the target already carrying the most planned damage
	/// (concentration), the nearest, the lower actor id. Pure and deterministic: integer arithmetic only, shooters in ascending actor id, no allocation after construction.
	/// </summary>
	public sealed class TargetPrioSecondary
	{
		public const int MaxShooters = TargetPrioAllocator.MaxShooters;
		public const int MaxTargets = TargetPrioAllocator.MaxTargets;

		// ---- input ----
		public int ShooterCount;
		public int TargetCount;
		public readonly uint[] ShooterId = new uint[MaxShooters];

		/// <summary>The target the shooter was last ordered on (0 = none): a stability preference only.</summary>
		public readonly uint[] PreviousTargetId = new uint[MaxShooters];
		public readonly uint[] TargetId = new uint[MaxTargets];

		/// <summary>Priority group of the target (lower is first).</summary>
		public readonly int[] TargetGroup = new int[MaxTargets];

		/// <summary>Health still to deal (the primary plan's need, ledger-adjusted), floor 0.</summary>
		public readonly long[] Need = new long[MaxTargets];

		/// <summary>Damage the primary plan already put on the target.</summary>
		public readonly long[] Planned = new long[MaxTargets];
		public readonly long[] DistSq = new long[MaxTargets];

		/// <summary>Volley of shooter i on target j inside the secondary horizon, index i * MaxTargets + j; 0 = cannot hit it in time.</summary>
		public readonly long[] Volley = new long[MaxShooters * MaxTargets];

		// ---- output ----
		/// <summary>Target index per shooter, or -1 (the shooter stays free).</summary>
		public readonly int[] Assigned = new int[MaxShooters];

		readonly int[] order = new int[MaxShooters];

		public static int Pair(int shooter, int target) => shooter * MaxTargets + target;

		/// <summary>
		/// The pairs the secondary pass may still evaluate. <paramref name="used"/> = the bot's pairs charged this tick (it already holds this squad's admission charge
		/// <paramref name="admit"/>). With the S2 (f) true-up (<paramref name="fair"/>) the admission charge is replaced by the primary pairs actually evaluated, so those
		/// replace it in the sum; without it the admission charge stays and counts once. Never negative.
		/// </summary>
		public static int Budget(int quota, int used, int admit, int primary, bool fair)
		{
			var charged = fair ? (long)used - admit + primary : used;
			return (int)Math.Max(0, Math.Min(int.MaxValue, (long)quota - charged));
		}

		public void Reset(int shooters, int targets)
		{
			ShooterCount = shooters;
			TargetCount = targets;
			for (var i = 0; i < shooters; i++)
				for (var j = 0; j < targets; j++)
					Volley[Pair(i, j)] = 0;
		}

		public void Plan()
		{
			for (var i = 0; i < ShooterCount; i++)
			{
				Assigned[i] = -1;
				order[i] = i;
			}

			// shooters in ascending actor id (insertion sort, at most 40)
			for (var a = 1; a < ShooterCount; a++)
			{
				var x = order[a];
				var b = a - 1;
				while (b >= 0 && ShooterId[order[b]] > ShooterId[x])
				{
					order[b + 1] = order[b];
					b--;
				}

				order[b + 1] = x;
			}

			for (var k = 0; k < ShooterCount; k++)
			{
				var i = order[k];
				var best = -1;
				for (var j = 0; j < TargetCount; j++)
				{
					var v = Volley[Pair(i, j)];
					if (v <= 0)
						continue;

					// Remaining need; the subtraction cannot overflow (both are >= 0) where Planned + v could.
					var remaining = Need[j] - Planned[j];
					if (remaining <= 0 || v > remaining)
						continue;

					if (best < 0 || Better(i, j, best))
						best = j;
				}

				if (best >= 0)
				{
					Assigned[i] = best;
					Planned[best] += Volley[Pair(i, best)];
				}
			}
		}

		bool Better(int shooter, int a, int b)
		{
			var previous = PreviousTargetId[shooter];
			if (previous != 0 && (TargetId[a] == previous) != (TargetId[b] == previous))
				return TargetId[a] == previous;

			if (TargetGroup[a] != TargetGroup[b])
				return TargetGroup[a] < TargetGroup[b];

			if (Planned[a] != Planned[b])
				return Planned[a] > Planned[b];

			if (DistSq[a] != DistSq[b])
				return DistSq[a] < DistSq[b];

			return TargetId[a] < TargetId[b];
		}
	}
}
