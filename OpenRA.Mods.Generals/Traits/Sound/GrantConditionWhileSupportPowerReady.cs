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

using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// Zero Hour MissileLauncherBuildingUpdate (the Nuclear Missile silo):
	// the door is fully open from the moment the special power is ready (MissileLauncherBuildingUpdate.cpp 259-262) until it fires (213-214), and
	// DoorOpenIdleAudio (FactionBuilding.ini 13699, BuildingNeutronMissileHiss: attack bneutlo1a, loop bneutlo2a/b/c, SoundEffects.ini 2271-2280)
	// plays for exactly that time. The engine tells the actor both moments through INotifySupportPower; an AmbientSound gated on Condition carries
	// the loop.
	[Desc("Grants Condition from the moment the actor's support power is charged until it is activated, and plays StartSound at the actor when the",
		"condition is granted. Use only on an actor with one support power.")]
	public class GrantConditionWhileSupportPowerReadyInfo : TraitInfo
	{
		[FieldLoader.Require]
		[GrantedConditionReference]
		[Desc("Condition granted while the support power is ready.")]
		public readonly string Condition = null;

		[Desc("Sound played once at the actor when the condition is granted (the loop's attack part).")]
		public readonly string StartSound = null;

		[Desc("Volume of StartSound.")]
		public readonly float StartVolume = 1f;

		public override object Create(ActorInitializer init) { return new GrantConditionWhileSupportPowerReady(this); }
	}

	public class GrantConditionWhileSupportPowerReady : INotifySupportPower
	{
		readonly GrantConditionWhileSupportPowerReadyInfo info;
		int token = Actor.InvalidConditionToken;

		public GrantConditionWhileSupportPowerReady(GrantConditionWhileSupportPowerReadyInfo info)
		{
			this.info = info;
		}

		void INotifySupportPower.Charged(Actor self)
		{
			if (token != Actor.InvalidConditionToken || self.IsDead || !self.IsInWorld)
				return;

			token = self.GrantCondition(info.Condition);
			if (!string.IsNullOrEmpty(info.StartSound))
				Game.Sound.Play(SoundType.World, info.StartSound, self.CenterPosition, info.StartVolume);
		}

		void INotifySupportPower.Activated(Actor self, string orderName)
		{
			if (token != Actor.InvalidConditionToken)
				token = self.RevokeCondition(token);
		}
	}
}
