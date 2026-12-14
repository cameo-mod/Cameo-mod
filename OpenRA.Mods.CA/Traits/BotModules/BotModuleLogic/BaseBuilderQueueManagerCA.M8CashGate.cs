#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// M8-CASHGATE-01 row paygo_defence_queue (USER 12-12, pay-as-you-go: a queue never idles while money exists). Two cash tests could close the defence queue, which has no idle-queue rescue:
	//   1. below the tier line the stage-open test shut S9 (unless a threat was seen) and S10 (pb_essentials_low_cash);
	//   2. a defence the mobile/static ratio wanted to hold was admitted only with a floating bank (BankSaturationCash).
	// Also in this batch, with no row (no change on the armed path): the S8 cash hold is passed to the planner only while S8 still has a cash test (StageAdmissionB5 off); under B5 it was never asked.
	// With the row on, the low-cash cut is not passed to the stage-open test and the ratio's "needs a floating bank" verdict is always admitted. The ratio's other verdicts, the stage order and
	// the essentials weight profile (which item first) are unchanged. Row off: both tests as before.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablatePaygoDefenceQueue;
		bool PaygoDefenceQueueOn => baseBuilder.PaygoDefenceQueueArmed && !ablatePaygoDefenceQueue.Off(player, AblationIds.PaygoDefenceQueue);
	}
}
