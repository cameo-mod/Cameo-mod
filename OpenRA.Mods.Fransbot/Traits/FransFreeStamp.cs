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

namespace OpenRA.Mods.Common.Traits
{
	/// <summary>ENGINEER-HANDOFF-FREE-STAMP-01 (row engineer_handoff_free_stamp_01), pure: counts how often the number of free transports went up.
	/// A craft that became busy, a carrier that is not a transport, and a new mission do not count.</summary>
	public static class FransFreeStamp
	{
		public static int Gains(ref int seen, ref int gains, int free)
		{
			if (free > seen)
				gains++;

			seen = free;
			return gains;
		}
	}
}
