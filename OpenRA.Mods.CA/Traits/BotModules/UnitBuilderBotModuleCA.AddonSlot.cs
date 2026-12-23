#region Copyright & License Information
/* Copyright OpenRA Developers and Contributors. See COPYING. */
#endregion

using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// ADDON-PLACE-01 point 5 (USER game g4: paid_in_flight=2 and hold_one_at_a_time to the end, with 21,000-29,500 cash). The two "paid" items were add-ons queued
	// behind a finished, unplaced one. They drew no cash and could not start, yet they held the one paid start of every upgrade queue.
	public partial class UnitBuilderBotModuleCA
	{
		AblationLatch ablateAddonSlot;

		bool AddonSlotOn => switchesActive && Info.UpgradeSlotSkipsBlocked && !ablateAddonSlot.Off(player, AblationIds.AddonPlace01);

		/// <summary>True for an unfinished item that waits behind a finished head item of its queue.</summary>
		bool UpgradeSlotBlocked(ProductionQueue queue, ProductionItem queued)
		{
			if (!AddonSlotOn || queued.Done)
				return false;

			var head = queue.AllQueued().FirstOrDefault();
			return head != null && UpgradeGateCA.BehindFinishedHead(head.Done, ReferenceEquals(head, queued));
		}
	}
}
