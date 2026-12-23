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

namespace OpenRA.Mods.CA.Traits
{
	// REPAIR-QUEUE-HUMAN-01: the checksum of the repair queues. Each visit and each depot has one number over all of its state, and
	// the queues' checksum is the sum of these. A change exchanges one number, so nothing walks a queue for it.
	// Every value is mixed in non-linearly: two units that swap their cells change the sum.
	public static class RepairPadChecksum
	{
		public static int Mix(int hash, int value)
		{
			unchecked
			{
				var h = ((uint)hash + 0x9e3779b9u) ^ (uint)value;
				h = (h ^ (h >> 16)) * 0x85ebca6bu;
				h = (h ^ (h >> 13)) * 0xc2b2ae35u;
				return (int)(h ^ (h >> 16));
			}
		}

		public static int Of(ReadOnlySpan<int> values)
		{
			var hash = values.Length;
			foreach (var value in values)
				hash = Mix(hash, value);

			return hash;
		}
	}
}
