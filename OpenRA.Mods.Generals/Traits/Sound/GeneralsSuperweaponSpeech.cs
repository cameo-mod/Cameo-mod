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
	// Zero Hour Eva.ini: SuperweaponDetected_* plays to enemies only (the _Own_ and _Ally_ events are commented
	// out, "Currently we play detected only for enemies"); SuperweaponLaunched_Own_* and SuperweaponLaunched_Ally_* are two different lines. The engine's
	// SupportPower plays DetectedSpeechNotification to every other player, allies included, and LaunchSpeechNotification to the owner and allies alike.
	// The rules remove those two fields from the actor's one support power and put the lines here instead.
	[Desc("Generals superweapon speech: DetectedNotification to enemies of the owner when the actor is created, OwnLaunchNotification to the owner and",
		"AllyLaunchNotification to the owner's allies when the actor's support power is activated. The enemy's incoming line stays on the support power.",
		"Use only on an actor with exactly one support power.")]
	public class GeneralsSuperweaponSpeechInfo : TraitInfo
	{
		[NotificationReference("Speech")]
		[Desc("Speech notification played to an enemy when the superweapon is built.")]
		public readonly string DetectedNotification = null;

		[NotificationReference("Speech")]
		[Desc("Speech notification played to the owner when the superweapon is launched.")]
		public readonly string OwnLaunchNotification = null;

		[NotificationReference("Speech")]
		[Desc("Speech notification played to allies when the superweapon is launched.")]
		public readonly string AllyLaunchNotification = null;

		public override object Create(ActorInitializer init) { return new GeneralsSuperweaponSpeech(this); }
	}

	public class GeneralsSuperweaponSpeech : INotifyCreated, INotifySupportPower
	{
		readonly GeneralsSuperweaponSpeechInfo info;

		public GeneralsSuperweaponSpeech(GeneralsSuperweaponSpeechInfo info)
		{
			this.info = info;
		}

		static void Speak(Actor self, Player to, string notification)
		{
			if (string.IsNullOrEmpty(notification))
				return;

			Game.Sound.PlayNotification(self.World.Map.Rules, to, "Speech", notification, to.Faction.InternalName);
		}

		void INotifyCreated.Created(Actor self)
		{
			var lp = self.World.LocalPlayer;
			if (lp == null || lp.Spectating || lp == self.Owner)
				return;

			if (lp.RelationshipWith(self.Owner) == PlayerRelationship.Enemy)
				Speak(self, lp, info.DetectedNotification);
		}

		void INotifySupportPower.Charged(Actor self) { }

		void INotifySupportPower.Activated(Actor self, string orderName)
		{
			var lp = self.World.LocalPlayer;
			if (lp == null || lp.Spectating)
				return;

			if (lp == self.Owner)
				Speak(self, lp, info.OwnLaunchNotification);
			else if (lp.RelationshipWith(self.Owner) == PlayerRelationship.Ally)
				Speak(self, lp, info.AllyLaunchNotification);
		}
	}
}
