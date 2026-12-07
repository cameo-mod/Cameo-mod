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

namespace OpenRA.Mods.CA.Traits
{
	// TARGET-PRIO (design TARGET_PRIO_01..05, 05 = 9339f077). Owner: Fable. TP-1 registers the ids only; no reader exists before TP-2.
	public static partial class AblationIds
	{
		// Off = no filter: the Visible tier offers today's nearest enemy.
		public const string TargetPrioCombatFirst = "tp_combat_first";

		// Off = artillery and bombers use the Line order; the bomber draw is today's uniform draw over the whole list.
		public const string TargetPrioRoleExceptions = "tp_role_exceptions";

		// Off = the old time-to-kill focus pick.
		public const string TargetPrioEdpsKernel = "tp_edps_kernel";

		// Off = focus fire for Rush squads only.
		public const string TargetPrioFocusAllSquads = "tp_focus_all_squads";
	}
}
