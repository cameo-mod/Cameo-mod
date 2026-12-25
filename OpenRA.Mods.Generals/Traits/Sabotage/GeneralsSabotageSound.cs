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

using System.Collections.Generic;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Zero Hour plays a sound at a building when a saboteur hits it (CrateCollide.cpp 195-236, doSabotageFeedbackFX):",
		"MiscAudio.ini SabotageResetTimeBuilding (command center, superweapon), SabotageShutDownBuilding (internet center, military factory, power plant) and MoneyWithdraw",
		"(supply center, drop zone). Ours: the saboteur infiltrates through the building's own InfiltrateFor* trait, which has no sound field. This trait implements INotifyInfiltrated:",
		"when the infiltration's types meet Types, it plays AttackSound and, when that clip has finished, Sound (retail AudioEventRTS.cpp 388 and 471-475: the Attack portion, then the Sounds portion).",
		"SoundEffects.ini types: SabotageBuilding and SabotageBuildingPower are 'world everyone' (positional, heard by every player in range), MoneyWithdraw is 'ui player' with no player given, which",
		"GameAudio.cpp 1048 plays for everyone as a 2D sound: Ui true plays the clips as UI sounds for everyone, Ui false plays them at the building. Clip names are file names with extension (bits/generals).",
		"The retail MinRange 400 and MaxRange 1000 have no counterpart in the engine's sound call and are not applied.")]
	public class GeneralsSabotageSoundInfo : TraitInfo
	{
		[Desc("Targetable types of the infiltration that play the sound.")]
		public readonly BitSet<TargetableType> Types = new("SpyInfiltrate");

		[Desc("Clip played first (the retail event's Attack clip). Empty plays Sound at once.")]
		public readonly string AttackSound = null;

		[FieldLoader.Require]
		[Desc("Clip played at the building after AttackSound has finished.")]
		public readonly string Sound = null;

		[Desc("Volume of both clips (the retail event's Volume divided by 100).")]
		public readonly float Volume = 1f;

		[Desc("Play the clips as 2D UI sounds heard by every player instead of at the building.")]
		public readonly bool Ui = false;

		public override object Create(ActorInitializer init) { return new GeneralsSabotageSound(this); }
	}

	public class GeneralsSabotageSound : INotifyInfiltrated, ITick
	{
		readonly GeneralsSabotageSoundInfo info;
		readonly List<(ISound Attack, WPos Pos)> waiting = new();

		public GeneralsSabotageSound(GeneralsSabotageSoundInfo info)
		{
			this.info = info;
		}

		/// <summary>Whether an infiltration of the given types plays the sound (any wanted type among them).</summary>
		public static bool Accepts(BitSet<TargetableType> types, BitSet<TargetableType> wanted)
		{
			return types.Overlaps(wanted);
		}

		/// <summary>The clips in the order they are played: the Attack clip first when there is one, then the Sound clip (retail Attack portion, then Sounds portion).</summary>
		public static string[] PlayOrder(string attackSound, string sound)
		{
			return string.IsNullOrEmpty(attackSound) ? new[] { sound } : new[] { attackSound, sound };
		}

		ISound Play(string clip, WPos pos)
		{
			return info.Ui
				? Game.Sound.Play(SoundType.UI, clip, info.Volume)
				: Game.Sound.Play(SoundType.World, clip, pos, info.Volume);
		}

		void INotifyInfiltrated.Infiltrated(Actor self, Actor infiltrator, BitSet<TargetableType> types)
		{
			if (!Accepts(types, info.Types))
				return;

			var pos = self.CenterPosition;
			var attack = string.IsNullOrEmpty(info.AttackSound) ? null : Play(info.AttackSound, pos);
			if (attack == null)
				Play(info.Sound, pos);
			else
				waiting.Add((attack, pos));
		}

		void ITick.Tick(Actor self)
		{
			for (var i = waiting.Count - 1; i >= 0; i--)
			{
				if (!waiting[i].Attack.Complete)
					continue;

				Play(info.Sound, waiting[i].Pos);
				waiting.RemoveAt(i);
			}
		}
	}
}
