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
	// ARMY-ONE-ISSUER-01 B2 (row sq_one_issuer; design 02 section 2): the read-only view of the B1 duty map that the order gate asks for a listed issuer's orders.
	public partial class SquadManagerBotModuleCA : IBotDutyView
	{
		AblationLatch ablateSqOneIssuer;

		/// <summary>B2 needs B1 (N3, code gate): without the duty map there is nothing to judge. A disabled module (classic, another block) answers off.</summary>
		internal bool SqOneIssuerOn => !IsTraitDisabled && Info.SqOneIssuer && SqRankEnforceOn && !ablateSqOneIssuer.Off(Player, AblationIds.SqOneIssuer);

		bool IBotDutyView.OneIssuerOn => SqOneIssuerOn;

		bool IBotDutyView.TryGetDuty(Actor unit, out DutyHold hold)
		{
			hold = default;
			if (unit == null || !dutyMap.TryGetValue(unit.ActorID, out var entry))
				return false;

			if (DutyStale(unit, entry))
				return false;

			hold = entry.Hold;
			return true;
		}
	}
}
