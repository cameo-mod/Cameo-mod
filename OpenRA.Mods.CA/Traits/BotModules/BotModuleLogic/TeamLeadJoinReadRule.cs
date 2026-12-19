#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// LEASE-CLAIM-SWEEP-01: the answer of a pool read that must not claim. It equals the claiming check's answer: the claim only ever
	// adds an Idle lease to a unit nobody else holds, so the boolean is decided before any claim is made.
	public static class TeamLeadJoinReadRule
	{
		public static bool PoolOk(bool idlePoolOn, bool claimedByOther) => !idlePoolOn || !claimedByOther;
	}
}
