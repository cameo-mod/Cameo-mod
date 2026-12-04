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
	// BOT-DECISION-LOG-01 WP1 row. Owner: Code Monkey.
	// Ablation row for the decision log: the DEV host switch Cameo.BotDecisionLog=True is the only arm.
	// The log is observation only; an A/B pair with the switch off and on must produce identical orders and sync.
	public static partial class AblationIds
	{
		public const string BotDecisionLog = "bot_decision_log";
	}
}
