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

using System.Collections.Frozen;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("A Passenger that speaks a different voice phrase when the order is to enter a garrisonable building (a Building with Cargo) than when it is to enter a vehicle or aircraft.",
		"Retail Generals gives infantry a Garrison voice apart from the Enter voice; the engine's Passenger has one Voice field for both. Replace Passenger with this trait",
		"(`-Passenger:` then `GarrisonPassenger:` with the same fields). The Garrison phrase is only used when the actor's voice set defines it.")]
	public class GarrisonPassengerInfo : PassengerInfo
	{
		[VoiceReference]
		[Desc("Voice phrase for entering a building with Cargo.")]
		public readonly string GarrisonVoice = "Garrison";

		[VoiceReference]
		[Desc("Voice phrase for entering one of HealActors. Zero Hour CommandXlat.cpp 379-382: an enter order on a KINDOF_HEAL_PAD object (the barracks) plays VoiceGetHealed, checked before the garrison and hostile cases. Empty (the default) says nothing: a default naming a phrase the actor's voice set lacks fails the engine's check-yaml (CheckVoiceReferences), so the yaml writes the key where the set has it.")]
		public readonly string HealVoice = "";

		[ActorReference]
		[Desc("Actors that count as a heal pad (stock: the barracks). Empty (the default) turns HealVoice off.")]
		public readonly FrozenSet<string> HealActors = FrozenSet<string>.Empty;

		public override object Create(ActorInitializer init) { return new GarrisonPassenger(this); }
	}

	public class GarrisonPassenger : Passenger, IOrderVoice
	{
		readonly GarrisonPassengerInfo garrisonInfo;

		public GarrisonPassenger(GarrisonPassengerInfo info)
			: base(info)
		{
			garrisonInfo = info;
		}

		// The choice, kept apart from the engine calls so a test can exercise it. passengerPhrase is what Passenger itself would say (null when the order is not an
		// enterable EnterTransport order); the Garrison phrase wins only for a building target and only when the voice set has it.
		public static string ChoosePhrase(string passengerPhrase, bool targetIsGarrisonBuilding, bool voiceSetHasGarrison, string garrisonPhrase)
		{
			if (passengerPhrase == null)
				return null;

			return targetIsGarrisonBuilding && voiceSetHasGarrison ? garrisonPhrase : passengerPhrase;
		}

		// A heal pad target wins over the garrison phrase, as in CommandXlat.cpp 379-382, and only when the voice set has the phrase.
		public static string ChooseHealPhrase(string chosen, bool targetIsHealPad, bool voiceSetHasHeal, string healPhrase)
		{
			return chosen != null && targetIsHealPad && voiceSetHasHeal ? healPhrase : chosen;
		}

		string IOrderVoice.VoicePhraseForOrder(Actor self, Order order)
		{
			var phrase = VoicePhraseForOrder(self, order);
			if (phrase == null || order.Target.Type != TargetType.Actor)
				return phrase;

			var target = order.Target.Actor;
			if (garrisonInfo.HealActors.Count > 0 && garrisonInfo.HealActors.Contains(target.Info.Name))
			{
				var hasHeal = self.TraitsImplementing<IVoiced>().Any(v => v.HasVoice(self, garrisonInfo.HealVoice));
				var heal = ChooseHealPhrase(phrase, true, hasHeal, garrisonInfo.HealVoice);
				if (heal != phrase)
					return heal;
			}

			var building = target.Info.HasTraitInfo<BuildingInfo>() && target.Info.HasTraitInfo<CargoInfo>();
			var has = self.TraitsImplementing<IVoiced>().Any(v => v.HasVoice(self, garrisonInfo.GarrisonVoice));
			return ChoosePhrase(phrase, building, has, garrisonInfo.GarrisonVoice);
		}
	}
}
