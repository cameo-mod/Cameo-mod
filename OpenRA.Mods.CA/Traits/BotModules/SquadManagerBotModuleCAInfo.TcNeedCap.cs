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
	// TEAM-CLUSTER-01 early slice (Orchestrator ruling 2026-11-28). Off in code and in classic, armed in the generic yaml, own row.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("TEAM-CLUSTER-01 (row tc_need_cap; needs the one launcher and WAVE-MIN): a team attack order with no pincer commits only max(need of the target, wave bar) x margin.",
			"The seats nearest to the target fill it; each sends only its allotted part of its free army and the rest stays home. An all-in or rally order is never capped.",
			"Off in code and classic = every seat sends its whole pool, as before.")]
		public readonly bool TcNeedCapEnabled = false;

		[Desc("tc_need_cap prior (learnable team_cluster.need_margin, clamp 800..3000): the margin on the need of the target and on the wave bar, per mille.")]
		public readonly int TcNeedMarginPermille = 1250;
	}
}
