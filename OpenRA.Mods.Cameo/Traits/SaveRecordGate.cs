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

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// CP115 (CHATGPT_BOT_CODE_PROPOSALS_13, Sonnet verify 8862A3F3), the engine-free part: a trait that restores a record set REQUIRED to be complete (one record per expected owner or key)
	/// checks the whole set with <see cref="UniqueAndComplete{T}"/> BEFORE it mutates any state, and restores nothing when the check fails (the same "damaged text restores nothing" rule the
	/// lane planner already follows). It is a pure gate: no state, no allocation beyond one hash set, deterministic. The engine's positional save-data index (World.cs applies trait data by
	/// position) is not touched here; that is the on-hold engine-API part of CP115.
	/// </summary>
	public static class SaveRecordGate
	{
		/// <summary>
		/// True when every record is expected, none repeats and every expected key is present (the actual keys equal the expected keys exactly, once each). Null on either side is false.
		/// One comparer decides equality everywhere (the expected keys, the membership test and the duplicate test): <paramref name="comparer"/>, or the default comparer when null. The
		/// expected collection's own comparer, if it is a set, is NOT used, so the result never depends on how the caller built it. Keys that the comparer treats as equal count as one key:
		/// two such actual records are a duplicate, and two such expected keys are one required key.
		/// </summary>
		public static bool UniqueAndComplete<T>(IEnumerable<T> actual, IEnumerable<T> expected, IEqualityComparer<T> comparer = null)
		{
			if (actual == null || expected == null)
				return false;

			var required = new HashSet<T>(expected, comparer);
			var seen = new HashSet<T>(comparer);
			foreach (var id in actual)
				if (!required.Contains(id) || !seen.Add(id))
					return false;

			return seen.Count == required.Count;
		}
	}
}
