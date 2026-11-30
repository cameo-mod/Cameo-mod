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
		/// <summary>True when every record is expected, none repeats and every expected key is present (the actual set equals the expected set exactly). Null on either side is false.</summary>
		public static bool UniqueAndComplete<T>(IEnumerable<T> actual, ISet<T> expected)
		{
			if (actual == null || expected == null)
				return false;

			var seen = new HashSet<T>();
			foreach (var id in actual)
				if (!expected.Contains(id) || !seen.Add(id))
					return false;

			return seen.SetEquals(expected);
		}
	}
}
