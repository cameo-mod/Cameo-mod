#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCA
	{
		// AIR-BOMBER-DAMAGE-01 (ranks 352, 353): the learned weights of the bomber damage score. Read through RefineryLearn.Resolve;
		// with no provider, or no learned value yet, the Info prior is used.
		public const string BomberValueWeightKnob = "air.bomber_value_weight_permille";
		public const string BomberAaRiskWeightKnob = "air.bomber_aa_risk_weight_permille";

		AblationLatch ablateBomberDamage;
		IBotLearnedKnobs bomberDamageKnobs;
		bool bomberDamageKnobsResolved;

		// Switch row bomber_damage_targets (capability): the Info flag, armed in ai.yaml, and the ablation. Off = the tag-priority pick.
		internal bool BomberDamageTargetsOn => Info.BomberDamageTargetsOn && !ablateBomberDamage.Off(Player, AblationIds.BomberDamageTargets);

		internal int BomberValueWeightPermille => ResolveBomberKnob(BomberValueWeightKnob, Info.BomberValueWeightPermille);

		internal int BomberAaRiskWeightPermille => ResolveBomberKnob(BomberAaRiskWeightKnob, Info.BomberAaRiskWeightPermille);

		int ResolveBomberKnob(string key, int prior)
		{
			if (!bomberDamageKnobsResolved)
			{
				bomberDamageKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				bomberDamageKnobsResolved = true;
			}

			return RefineryLearn.Resolve(bomberDamageKnobs, key, prior, 0, 4000);
		}

		// The squad's value of a unit (the same read the air and squad code uses).
		internal int BomberTargetValue(Actor actor) => UnitValue(actor);

		// The remembered threat on the target cell: the route risk of a strike on it (through the merged read the other threat rows use).
		internal int BomberRouteThreatAt(CPos cell) => threatProviders == null ? 0 : Math.Max(0, threatProviders.MergedThreatAt(cell));
	}
}
