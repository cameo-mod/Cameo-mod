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

using System;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// UNIT-EFFECT-PORT (Opus R2): the learned unit-effect centre C_t is the LEARN-ALL-02 knob <c>unit_effect.&lt;type&gt;</c>, read through the unchanged IBotUnitEffectCentre seam.
	/// The knob value is the four-axis decision value of LearnTable.Resolve: (G x F_own x E_eff x S_obs)^(1/4), E_eff by the LA02 team rule (the geometric mean of the
	/// all-enemy-players aggregate and the main target), S_obs = the main target's observed style, which is unseen until the B4 classifier names one, so the exact
	/// three-axis result applies (V3 fallback). Centre = prior x permille / 1000 with the prior 1000 (neutral), clamped to 500..2000 once, here.
	/// </summary>
	public static class UnitEffectKnobs
	{
		public const int Prior = 1000;
		public const int CentreMin = 500;
		public const int CentreMax = 2000;

		/// <summary>The knob name of one own unit type. One name = one owner (this centre).</summary>
		public static string Knob(string unitType) => "unit_effect." + unitType;

		/// <summary>The centre of <paramref name="unitType"/> from a knob reader: no reader, the reader off/ablated or a knob the snapshot does not hold = the prior (1000).</summary>
		public static int Centre(IBotLearnedKnobs knobs, string unitType)
		{
			if (knobs == null || string.IsNullOrEmpty(unitType) || !knobs.TryResolvePermille(Knob(unitType), out var permille))
				return Prior;

			return Math.Clamp((int)((long)Prior * permille / 1000), CentreMin, CentreMax);
		}
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("UNIT-EFFECT-PORT: serves the learned unit-effect centres to the unit builder (IBotUnitEffectCentre) from the LEARN-ALL-02 knobs unit_effect.<type> (IBotLearnedKnobs).",
		"No knob reader, LearnAll off or ablated, or an unlearned type = 1000 (neutral). The unit builder's UnitEffectEnabled row decides whether the centres are used at all.")]
	public class UnitEffectKnobCentreInfo : ConditionalTraitInfo
	{
		public override object Create(ActorInitializer init) { return new UnitEffectKnobCentre(init.Self, this); }
	}

	public class UnitEffectKnobCentre : ConditionalTrait<UnitEffectKnobCentreInfo>, IBotUnitEffectCentre
	{
		readonly OpenRA.Player player;
		IBotLearnedKnobs[] knobs;

		public UnitEffectKnobCentre(Actor self, UnitEffectKnobCentreInfo info)
			: base(info)
		{
			player = self.Owner;
		}

		// The personality argument is not used: LearnAllBotModule resolves the bot's current personality itself (IBotCurrentPersonality), so the
		// knob read and the learner's table are always the same one.
		int IBotUnitEffectCentre.CentrePermille(string personality, string unitType)
		{
			if (IsTraitDisabled)
				return UnitEffectKnobs.Prior;

			// One knob provider exists (LearnAllBotModule); the first one is the reader.
			knobs ??= player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().ToArray();
			return UnitEffectKnobs.Centre(knobs.Length == 0 ? null : knobs[0], unitType);
		}
	}
}
