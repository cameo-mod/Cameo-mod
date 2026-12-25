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

using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// Zero Hour plays VoiceAttackAir instead of VoiceAttack when an attack order's target is airborne
	// (CommandXlat.cpp 525-529 for MSG_DO_ATTACK_OBJECT and MSG_DO_FORCE_ATTACK_OBJECT, 598-602 for a weapon at a location: info->m_air). AttackBase answers Attack and ForceAttack
	// with one Voice (AttackBase.cs 226-229) and VoiceExts.PlayVoiceForOrder takes the first IOrderVoice whose phrase plays a clip. Attack traits have no Requires on a trait added by
	// yaml, so they are built first (ActorInfo.TraitsInConstructOrder) and are asked first. The rules give each Attack trait of the actor
	// a Voice whose key in its voice set has no clips (a voice key with no clips plays nothing and returns false, as Action does in audio/generals.yaml),
	// so the next IOrderVoice, this one, is asked. It answers what the Attack traits answered: AttackVoice (the Voice they had), except an Attack or
	// ForceAttack aimed at an airborne actor, which gets AttackAirVoice. Armament Voice fields are not read, so the rules leave out an actor whose armament has one.
	[Desc("Plays the Zero Hour AttackAir voice line for an Attack or ForceAttack order aimed at an airborne actor, and AttackVoice (the voice the silenced Attack traits had) for every other target.")]
	public class GeneralsAttackAirVoiceInfo : TraitInfo
	{
		[VoiceReference]
		[Desc("Voice phrase for an Attack or ForceAttack order whose target is an airborne actor.")]
		public readonly string AttackAirVoice = null;

		[VoiceReference]
		[Desc("Voice phrase for a ForceAttack order aimed at a cell (the Zero Hour force attack on the ground, CommandXlat.cpp 482-490).")]
		public readonly string BombardVoice = null;

		[VoiceReference]
		[Desc("The phrase the Attack traits answered Attack and ForceAttack orders with before the rules gave them a silent key.")]
		public readonly string AttackVoice = null;

		public override object Create(ActorInitializer init) { return new GeneralsAttackAirVoice(this); }
	}

	public class GeneralsAttackAirVoice : IOrderVoice
	{
		readonly GeneralsAttackAirVoiceInfo info;

		public GeneralsAttackAirVoice(GeneralsAttackAirVoiceInfo info)
		{
			this.info = info;
		}

		// Zero Hour: info->m_air is Object::isUsingAirborneLocomotor (CommandXlat.cpp 1032; Object.cpp 3360-3363), true while the current locomotor's legal surfaces include AIR, so a
		// helicopter or jet sitting on a helipad or airfield still gets VoiceAttackAir. Here an actor with an Aircraft trait counts as air at any altitude (Aircraft covers the jets,
		// helicopters and the Chinook); any other actor counts as air only while it is off the ground.
		public static bool CountsAsAir(bool isDead, bool hasAircraftTrait, bool atGroundLevel)
		{
			return !isDead && (hasAircraftTrait || !atGroundLevel);
		}

		static bool IsAirActor(Actor a)
		{
			return a != null && CountsAsAir(a.IsDead, a.TraitOrDefault<Aircraft>() != null, a.IsAtGroundLevel());
		}

		static bool IsAirborne(in Target target)
		{
			switch (target.Type)
			{
				case TargetType.Actor:
					return IsAirActor(target.Actor);
				case TargetType.FrozenActor:
					return target.FrozenActor != null && IsAirActor(target.FrozenActor.Actor);
				default:
					return false;
			}
		}

		// The phrase for an order, the whole decision with no engine object in it. A phrase the actor's voice set lacks would throw in Sound.PlayPredefined, so one that has(phrase)
		// denies is never returned; null makes the next IOrderVoice answer.
		public static string ChoosePhrase(string orderString, bool targetIsTerrain, bool targetIsAir, string bombard, string attackAir, string attack, System.Func<string, bool> has)
		{
			if (orderString != "Attack" && orderString != "ForceAttack")
				return null;

			if (bombard != null && orderString == "ForceAttack" && targetIsTerrain)
				return has(bombard) ? bombard : null;

			if (attackAir != null && targetIsAir && has(attackAir))
				return attackAir;

			return attack != null && has(attack) ? attack : null;
		}

		string IOrderVoice.VoicePhraseForOrder(Actor self, Order order)
		{
			if (order.OrderString != "Attack" && order.OrderString != "ForceAttack")
				return null;

			var phrase = ChoosePhrase(order.OrderString, order.Target.Type == TargetType.Terrain, IsAirborne(order.Target), info.BombardVoice, info.AttackAirVoice, info.AttackVoice, self.HasVoice);
			if (phrase != null && phrase != info.AttackVoice)
				Log.Write("debug", "GeneralsAttackAirVoice: " + self.Info.Name + " " + (phrase == info.BombardVoice ? "Bombard " : "AttackAir ") + phrase + " tick " + self.World.WorldTick);

			return phrase;
		}
	}
}
