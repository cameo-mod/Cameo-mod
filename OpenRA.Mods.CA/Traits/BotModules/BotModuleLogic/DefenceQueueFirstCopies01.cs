#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// PROD-FIX-02 B (PT1213_PROD_AUDIT_01 section 4, design note PROD_FIX_02_DESIGN_NOTE_01 625d139c, Orchestrator pre-ruling 12-14; row defence_queue_first_copies_01).
	// A split defence queue walks only S4, S9 and S10, so a listed building that is no armed defence but sits on the defence queue (19 of the 23 old superweapon
	// hosts, gap and stealth generators) could come only from the most-closed S10 roll and was effectively never built. With the row on, the split defence
	// queue also walks S5 and offers there the listed first copies of the kind below; S4 and S9 keep the armed defences. Row off = S4, S9, S10 as before.
	public static partial class AblationIds
	{
		public const string DefenceQueueFirstCopies01 = "defence_queue_first_copies_01";
	}

	/// <summary>
	/// The defence-queue first-copy kind, from traits only (USER 12-13: no fixed type lists, so a new faction needs no edit): a building that is no armed
	/// defence (DefenceCapCA.IsArmedDefence), no wall or fake, and has no stage of its own (yard, refinery, power plant, silo: S2, S7, the power rule).
	/// </summary>
	public static class DefenceQueueFirstCopyCA
	{
		public static bool Kind(bool isBuilding, bool armedDefence, bool wallOrFake, bool ownStage) =>
			isBuilding && !armedDefence && !wallOrFake && !ownStage;
	}
}
