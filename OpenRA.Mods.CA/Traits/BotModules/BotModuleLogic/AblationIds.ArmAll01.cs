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
	// ARM-ALL-01 (USER 12-08): one registry row per armed feature. Ids equal the grant condition or switch id.
	// A row only names the feature for the DEV ablation runner; it changes no behaviour.
	public static partial class AblationIds
	{
		public const string BuildOrderKnobs = "build_order_knobs";
		public const string PlanBandits = "plan_bandits";
		public const string BaseFrontBack = "base_front_back";
		public const string ArmyStaging = "armystaging";
		public const string SquadDesire = "squad_desire";
		public const string CombatVeto = "combat_veto";
		public const string Tier1Priors = "tier1_priors";
		public const string InMatchAdapt = "inmatch_adapt";
		public const string RadarContacts = "radar_contacts";
		public const string ContextFeatures = "context_features";
		public const string ArmyFirst02 = "army_first_02";
		public const string FightLearning = "fight_learning";
		public const string SiegeMemory = "siege_memory";
	}
}
