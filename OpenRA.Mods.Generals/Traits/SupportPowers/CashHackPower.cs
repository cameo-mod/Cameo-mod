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
	[Desc("Steals credits from the owner of the targeted actor. This is China's Cash Hack from ",
		"Generals; the engine only ships CashHackable, which is the receiving half.")]
	public class CashHackPowerInfo : SupportPowerInfo
	{
		[Desc("Least amount of credits taken.")]
		public readonly int Minimum = 0;

		[Desc("Most credits taken. The amount is rolled between Minimum and Maximum.")]
		public readonly int Maximum = 0;

		[Desc("Sound played at the target when the hack lands.")]
		public readonly string OnFireSound = null;

		[NotificationReference("Speech")]
		[Desc("Speech notification played to the hacker when credits are taken.")]
		public readonly string Notification = null;

		[Desc("Only take from players in these relationships to the hacker.")]
		public readonly PlayerRelationship ValidRelationships = PlayerRelationship.Enemy;

		public override object Create(ActorInitializer init) { return new CashHackPower(init.Self, this); }
	}

	public class CashHackPower : SupportPower
	{
		readonly CashHackPowerInfo info;

		public CashHackPower(Actor self, CashHackPowerInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		public override void Activate(Actor self, Order order, SupportPowerManager manager)
		{
			base.Activate(self, order, manager);
			PlayLaunchSounds();

			var pos = order.Target.CenterPosition;
			var cell = self.World.Map.CellContaining(pos);

			// The order targets a position, so pick the actor standing on it. A refinery is
			// the intended mark, but anything with a resource-holding owner will do.
			var victim = self.World.ActorMap.GetActorsAt(cell)
				.FirstOrDefault(a => a.Owner != self.Owner
					&& info.ValidRelationships.HasRelationship(self.Owner.RelationshipWith(a.Owner))
					&& a.Owner.PlayerActor.TraitOrDefault<PlayerResources>() != null);

			if (victim == null)
				return;

			var theirs = victim.Owner.PlayerActor.Trait<PlayerResources>();
			var mine = self.Owner.PlayerActor.TraitOrDefault<PlayerResources>();
			if (mine == null)
				return;

			var wanted = info.Maximum > info.Minimum
				? self.World.SharedRandom.Next(info.Minimum, info.Maximum + 1)
				: info.Minimum;

			// Never take more than they actually hold, so the hack cannot push anyone negative.
			var taken = 0;
			if (wanted > 0 && theirs.TakeCash(wanted))
				taken = wanted;
			else if (theirs.Cash + theirs.Resources > 0)
			{
				taken = theirs.Cash + theirs.Resources;
				theirs.TakeCash(taken);
			}

			if (taken <= 0)
				return;

			mine.GiveCash(taken);

			if (info.OnFireSound != null)
				Game.Sound.Play(SoundType.World, info.OnFireSound, pos);

			if (info.Notification != null)
				Game.Sound.PlayNotification(self.World.Map.Rules, self.Owner, "Speech",
					info.Notification, self.Owner.Faction.InternalName);
		}
	}
}
