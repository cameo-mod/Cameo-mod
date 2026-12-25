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
using OpenRA.Mods.Common.Traits.Sound;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Plays a speech notification to this actor's owner when an opponent first sees the actor. It is the other half of AnnounceOnSeen, which tells the opponent:",
		"retail Zero Hour plays 'Enemy Black Lotus detected' to the player who spots the hero and 'Our Black Lotus has been detected' to its owner.",
		"Needs AnnounceOnSeen on the same actor (the EnemyWatcher trait of the player actor only reports actors that have it).")]
	public class NotifyOwnerWhenSeenInfo : TraitInfo, Requires<AnnounceOnSeenInfo>
	{
		[NotificationReference("Speech")]
		[Desc("Speech notification played to the owner, in the voice of the owner's faction.")]
		public readonly string Notification = null;

		[FluentReference(optional: true)]
		[Desc("Text notification shown to the owner.")]
		public readonly string TextNotification = null;

		public override object Create(ActorInitializer init) { return new NotifyOwnerWhenSeen(this); }
	}

	public class NotifyOwnerWhenSeen : INotifyDiscovered
	{
		readonly NotifyOwnerWhenSeenInfo info;

		public NotifyOwnerWhenSeen(NotifyOwnerWhenSeenInfo info)
		{
			this.info = info;
		}

		// The rule, kept apart from the engine calls so a test can exercise it: the owner hears it only on the machine that renders the owner,
		// only when the watcher allows a notification now, and only when the watcher is not the owner or an ally of the owner.
		public static bool ShouldNotifyOwner(bool playNotification, bool ownerIsRenderPlayer, bool discovererIsAlliedWithOwner, bool hasNotification)
		{
			return hasNotification && playNotification && ownerIsRenderPlayer && !discovererIsAlliedWithOwner;
		}

		void INotifyDiscovered.OnDiscovered(Actor self, OpenRA.Player discoverer, bool playNotification)
		{
			var owner = self.Owner;
			if (!ShouldNotifyOwner(playNotification, owner == self.World.RenderPlayer, discoverer.IsAlliedWith(owner), !string.IsNullOrEmpty(info.Notification)))
				return;

			Game.Sound.PlayNotification(self.World.Map.Rules, owner, "Speech", info.Notification, owner.Faction.InternalName);
			TextNotificationsManager.AddTransientLine(owner, info.TextNotification);
		}
	}
}
