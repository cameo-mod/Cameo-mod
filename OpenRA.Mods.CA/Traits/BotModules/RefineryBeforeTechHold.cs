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
	/// <summary>One deadline for an item type across all queues and refinery claims.</summary>
	public sealed class RefineryBeforeTechHold
	{
		readonly Dictionary<string, int> deadlines = new();

		public bool Blocks(string item, int now, int duration)
		{
			if (!deadlines.TryGetValue(item, out var deadline))
			{
				deadline = now + duration;
				deadlines.Add(item, deadline);
			}

			return now < deadline;
		}

		public void ItemPlaced(string item) => deadlines.Remove(item);
	}
}
