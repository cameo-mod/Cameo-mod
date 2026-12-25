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
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// Zero Hour picks the attack voice by
	// the weapon the attack will use (CommandXlat.cpp 541-562): a DAMAGE_SURRENDER weapon (only RangerFlashBangGrenadeWeapon, Weapon.ini
	// 2542) gives VoiceClearBuilding at a structure and VoiceSubdue at anything else (AmericaInfantry.ini 903-904). The ZH Ranger chooses
	// that weapon with a mode switch (CommandSet.ini 153-160). AttackBase answers Attack and ForceAttack with one Voice, and VoiceExts
	// plays the first IOrderVoice that answers, so this subclass re-implements IOrderVoice in place of AttackFrontal's.
	// With SurrenderModeCondition set (the mode switch): in that mode, ClearBuildingVoice at a structure (a Building actor), else
	// SubdueVoice. Without it: ClearBuildingVoice at a ClearBuildingTargetTypes target when an enabled SurrenderWeapons armament can hit it;
	// SubdueVoice, when set, at any other target such an armament can hit. Every other attack keeps AttackBase's voice.
	[Desc("AttackFrontal with the Zero Hour Subdue and ClearBuilding attack voices for SURRENDER weapons (the Ranger flashbang).")]
	public class GeneralsAttackFrontalInfo : AttackFrontalInfo
	{
		[Desc("Weapons whose attack is a Zero Hour SURRENDER attack.")]
		public readonly HashSet<string> SurrenderWeapons = new();

		[VoiceReference]
		[Desc("Voice phrase for an attack order that clears a garrisoned building.")]
		public readonly string ClearBuildingVoice = null;

		[VoiceReference]
		[Desc("Unset: an attack at a target that is not cleared keeps the normal voice.")]
		public readonly string SubdueVoice = null;

		[Desc("Target types of a structure the SURRENDER weapon clears.")]
		public readonly BitSet<TargetableType> ClearBuildingTargetTypes = new("Garrisoned");

		[ConsumedConditionReference]
		[Desc("The weapon mode switch: when set, the SURRENDER voices play only while this is true, whatever the armaments can hit.")]
		public readonly BooleanExpression SurrenderModeCondition = null;

		public override object Create(ActorInitializer init) { return new GeneralsAttackFrontal(init.Self, this); }
	}

	public class GeneralsAttackFrontal : AttackFrontal, IOrderVoice
	{
		readonly GeneralsAttackFrontalInfo ginfo;
		bool surrenderMode;

		public GeneralsAttackFrontal(Actor self, GeneralsAttackFrontalInfo info)
			: base(self, info)
		{
			ginfo = info;
		}

		public override IEnumerable<VariableObserver> GetVariableObservers()
		{
			foreach (var observer in base.GetVariableObservers())
				yield return observer;

			if (ginfo.SurrenderModeCondition != null)
				yield return new VariableObserver(ModeChanged, ginfo.SurrenderModeCondition.Variables);
		}

		void ModeChanged(Actor self, IReadOnlyDictionary<string, int> conditions)
		{
			surrenderMode = ginfo.SurrenderModeCondition.Evaluate(conditions);
		}

		BitSet<TargetableType> TargetTypesOf(in Target target)
		{
			if (target.Type == TargetType.Actor)
				return target.Actor.GetEnabledTargetTypes();

			if (target.Type == TargetType.FrozenActor)
				return target.FrozenActor.TargetTypes;

			return default;
		}

		static bool IsStructure(in Target target)
		{
			if (target.Type == TargetType.Actor)
				return target.Actor.Info.HasTraitInfo<BuildingInfo>();

			if (target.Type == TargetType.FrozenActor)
				return target.FrozenActor.Info.HasTraitInfo<BuildingInfo>();

			return false;
		}

		string SurrenderVoice(Actor self, in Target target)
		{
			if (ginfo.SurrenderModeCondition != null)
			{
				// stock: in the SURRENDER mode, ClearBuilding at any STRUCTURE (KINDOF_STRUCTURE), Subdue at anything else
				if (!surrenderMode)
					return null;

				return IsStructure(target) ? ginfo.ClearBuildingVoice : ginfo.SubdueVoice;
			}

			var clears = TargetTypesOf(target).Overlaps(ginfo.ClearBuildingTargetTypes);

			var canHit = false;
			foreach (var a in Armaments)
			{
				if (!a.IsTraitDisabled && ginfo.SurrenderWeapons.Contains(a.Info.Weapon) && a.Weapon.IsValidAgainst(target, self.World, self))
				{
					canHit = true;
					break;
				}
			}

			if (!canHit)
				return null;

			return clears ? ginfo.ClearBuildingVoice : ginfo.SubdueVoice;
		}

		string IOrderVoice.VoicePhraseForOrder(Actor self, Order order)
		{
			if (order.OrderString != "Attack" && order.OrderString != "ForceAttack")
				return null;

			return SurrenderVoice(self, order.Target)
				?? (currentArmament != null && currentArmament.Info.Voice != null ? currentArmament.Info.Voice : Info.Voice);
		}
	}
}
