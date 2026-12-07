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

using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>One observed enemy as the filter sees it. <c>InEngagementRange</c> is false for a frozen or remembered actor (02 test 13).</summary>
	public readonly struct TargetPrioCandidate
	{
		public readonly uint Id;
		public readonly TargetClass Class;
		public readonly bool InEngagementRange;
		public readonly long DistSq;

		public TargetPrioCandidate(uint id, TargetClass targetClass, bool inEngagementRange, long distSq = 0)
		{
			Id = id;
			Class = targetClass;
			InEngagementRange = inEngagementRange;
			DistSq = distSq;
		}
	}

	/// <summary>One group of an order: the classes it takes and whether only candidates in engagement range count.</summary>
	public readonly struct TargetPrioGroup
	{
		public readonly int ClassMask;
		public readonly bool InRangeOnly;

		public TargetPrioGroup(bool inRangeOnly, params TargetClass[] classes)
		{
			InRangeOnly = inRangeOnly;
			var mask = 0;
			foreach (var c in classes)
				mask |= 1 << (int)c;

			ClassMask = mask;
		}

		public bool Takes(in TargetPrioCandidate c)
		{
			return (ClassMask & (1 << (int)c.Class)) != 0 && (!InRangeOnly || c.InEngagementRange);
		}
	}

	/// <summary>
	/// TARGET-PRIO TP-1: pure filter (01 section 3.2, 05 E1). It returns the candidates of the first non-empty group of
	/// the role's order. It only drops candidates, never adds one, so it is fog-honest for any fog-honest input. An order
	/// is data: a new order (a gunship order, not decided) is a new array, not a change to <see cref="Keep"/>.
	/// </summary>
	public static class TargetPrioFilter
	{
		/// <summary>02 F4: the cap applies per group, nearest first, after classification.</summary>
		public const int GroupCap = 24;

		public static readonly TargetPrioGroup[] LineOrder =
		[
			new(true, TargetClass.Combat, TargetClass.Defence),
			new(false, TargetClass.HighValue),
			new(false, TargetClass.Other)
		];

		public static readonly TargetPrioGroup[] ArtilleryOrder =
		[
			new(true, TargetClass.Defence),
			new(false, TargetClass.Combat),
			new(false, TargetClass.HighValue),
			new(false, TargetClass.Other)
		];

		public static readonly TargetPrioGroup[] BomberOrder =
		[
			new(false, TargetClass.HighValue),
			new(false, TargetClass.Defence),
			new(false, TargetClass.Combat),
			new(false, TargetClass.Other)
		];

		/// <summary>Row tp_role_exceptions off = artillery and bombers use the Line order.</summary>
		public static TargetOwnRole EffectiveRole(TargetOwnRole role, bool roleExceptions)
		{
			return roleExceptions ? role : TargetOwnRole.Line;
		}

		public static TargetPrioGroup[] OrderFor(TargetOwnRole role)
		{
			return role switch
			{
				TargetOwnRole.Artillery => ArtilleryOrder,
				TargetOwnRole.Bomber => BomberOrder,
				_ => LineOrder
			};
		}

		/// <summary>
		/// Index of the first group that takes a candidate, or the order's length when none does (the rest: for the Line
		/// order, Combat and Defence outside engagement range). -1 for no candidates.
		/// </summary>
		public static int FirstGroup(TargetPrioGroup[] order, IReadOnlyList<TargetPrioCandidate> candidates)
		{
			if (candidates == null || candidates.Count == 0)
				return -1;

			var best = order.Length;
			for (var i = 0; i < candidates.Count && best > 0; i++)
			{
				var c = candidates[i];
				for (var g = 0; g < best; g++)
					if (order[g].Takes(c))
					{
						best = g;
						break;
					}
			}

			return best;
		}

		/// <summary>
		/// Fills <paramref name="kept"/> with the candidates of the first non-empty group, in input order. When no group
		/// takes any candidate the rest is kept, so the result is never empty while candidates exist.
		/// <paramref name="enabled"/> false (row tp_combat_first off) keeps every candidate in input order.
		/// Returns the group index (the order's length for the rest, -1 for none or disabled).
		/// </summary>
		public static int Keep(TargetPrioGroup[] order, IReadOnlyList<TargetPrioCandidate> candidates, List<TargetPrioCandidate> kept, bool enabled = true)
		{
			kept.Clear();
			if (candidates == null || candidates.Count == 0)
				return -1;

			if (!enabled)
			{
				for (var i = 0; i < candidates.Count; i++)
					kept.Add(candidates[i]);

				return -1;
			}

			var group = FirstGroup(order, candidates);
			for (var i = 0; i < candidates.Count; i++)
			{
				var c = candidates[i];
				if (group == order.Length ? GroupOf(order, c) == order.Length : order[group].Takes(c))
					kept.Add(c);
			}

			return group;
		}

		public static int Keep(TargetOwnRole role, IReadOnlyList<TargetPrioCandidate> candidates, List<TargetPrioCandidate> kept, bool enabled = true, bool roleExceptions = true)
		{
			return Keep(OrderFor(EffectiveRole(role, roleExceptions)), candidates, kept, enabled);
		}

		/// <summary>The first group that takes this candidate, or the order's length.</summary>
		public static int GroupOf(TargetPrioGroup[] order, in TargetPrioCandidate c)
		{
			for (var g = 0; g < order.Length; g++)
				if (order[g].Takes(c))
					return g;

			return order.Length;
		}

		/// <summary>02 F4: keeps the nearest <paramref name="cap"/> of the kept group; ties by lower id. Stable and deterministic.</summary>
		public static void Cap(List<TargetPrioCandidate> kept, int cap = GroupCap)
		{
			if (kept.Count <= cap)
				return;

			kept.Sort((a, b) => a.DistSq != b.DistSq ? a.DistSq.CompareTo(b.DistSq) : a.Id.CompareTo(b.Id));
			kept.RemoveRange(cap, kept.Count - cap);
		}

		/// <summary>A frozen or remembered actor is never in engagement range (02 test 13, 04 G2 input honesty).</summary>
		public static bool InEngagementRange(bool seenLive, long distSq, long radius)
		{
			return seenLive && distSq <= radius * radius;
		}
	}
}
