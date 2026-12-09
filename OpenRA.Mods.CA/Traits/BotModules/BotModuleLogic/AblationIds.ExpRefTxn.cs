#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// EXP-REF-TXN-01 (USER playtest 12-07, pending/PLAYTEST_20261207_DISPATCH_01.md).
	public static partial class AblationIds
	{
		// An expansion MCV's yard is bound to its field by the transform (team claims too), its queue picks a field-matched refinery, a farther same-field site is used when no flush
		// site exists, and the 750-tick deadline is reported (Info ExpRefTxn on the expansion planner). Off = the lease-only distance handoff.
		public const string ExpRefTxn = "exp_ref_txn";

		// A new expansion yard is a defence objective from its deploy (Info ExpYardDefence on the expansion planner). Off = only an operational, threatened expansion refinery asks.
		public const string ExpYardDefence = "exp_yard_defence";
	}
}
