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
	// UBA-CORE-01 (UBA_IMPL_PLAN_01 Phase 1).
	public static partial class AblationIds
	{
		// BotUnitLeaseRegistryInfo.LeaseGenerationTokens: a release or order carrying a stale lease generation is refused. Off = tokens are counted
		// but never enforced (the old behaviour).
		public const string LeaseGenerationTokens = "lease_generation_tokens";
	}
}
