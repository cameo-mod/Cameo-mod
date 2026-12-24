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

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// SUPPORT-POWER-VISION-MEMO-01: whether the bot can aim at an item and can see it, each asked once per item until <see cref="Clear"/>.
	/// The support power scan clears it at the start of every metered tick. Orders are only queued there, so nothing in the world changes
	/// between two questions of one tick and the second answer would be the first one.
	/// </summary>
	public sealed class SupportPowerVisionMemo<T>
	{
		readonly Func<T, bool> targetable;
		readonly Func<T, bool> viewable;
		readonly Dictionary<T, bool> aimable = [];
		readonly Dictionary<T, bool> seen = [];

		public SupportPowerVisionMemo(Func<T, bool> targetable, Func<T, bool> viewable)
		{
			this.targetable = targetable;
			this.viewable = viewable;
		}

		public void Clear()
		{
			aimable.Clear();
			seen.Clear();
		}

		public bool Viewable(T item) => Ask(seen, viewable, item);

		/// <summary>
		/// The visibility test of one consideration around its term: a term of 0 asks nothing; else targetable first, then viewable, as the engine asks.
		/// </summary>
		public int Gate(T item, int term) => term == 0 || (Ask(aimable, targetable, item) && Viewable(item)) ? term : 0;

		static bool Ask(Dictionary<T, bool> known, Func<T, bool> ask, T item)
		{
			if (!known.TryGetValue(item, out var answer))
				known.Add(item, answer = ask(item));

			return answer;
		}
	}
}
