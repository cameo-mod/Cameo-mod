#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("C1 slice 2 CONTEST ORDER (design 02 section 3.1): the contest ramp's three points read their learned rows (contest.t1..t3_ticks, contest.u1..u3_units). " +
			"The priors below are the registered priors of those rows (the fallback of the knob read, as every learned knob). Slice 2 is the rows and the reader only: " +
			"no order is issued yet (slice 3). Needs the team leader. Off in code: no caller reads the ramp.")]
		public readonly bool ContestOrder = false;

		// The registered priors of the contest rows (tools/ai/learnables.yaml). The knob read returns them only when no learned value is loaded.
		public readonly int ContestT1Ticks = 2850;
		public readonly int ContestT2Ticks = 4500;
		public readonly int ContestT3Ticks = 6750;
		public readonly int ContestU1Units = 3;
		public readonly int ContestU2Units = 8;
		public readonly int ContestU3Units = 24;
	}
}
