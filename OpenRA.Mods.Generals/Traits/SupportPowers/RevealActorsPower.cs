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
using System.Linq;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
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
	[Desc("Drops a short-lived camera on every actor of the listed types, anywhere on the map. ",
		"This is the Generals satellite hack: it does not reveal terrain, it shows you where ",
		"everybody's construction yards are.")]
	public class RevealActorsPowerInfo : SupportPowerInfo
	{
		[ActorReference]
		[FieldLoader.Require]
		[Desc("Camera actor to place on each match.")]
		public readonly string CameraActor = null;

		[ActorReference]
		[Desc("Actor types to reveal. Empty reveals nothing.")]
		public readonly HashSet<string> TargetActors = [];

		[Desc("Ticks the cameras live for.")]
		public readonly int LifeTime = 250;

		[Desc("Only reveal actors owned by players in these relationships.")]
		public readonly PlayerRelationship ValidRelationships = PlayerRelationship.Enemy;

		public override object Create(ActorInitializer init) { return new RevealActorsPower(init.Self, this); }
	}

	public class RevealActorsPower : SupportPower
	{
		readonly RevealActorsPowerInfo info;

		public RevealActorsPower(Actor self, RevealActorsPowerInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		public override void Activate(Actor self, Order order, SupportPowerManager manager)
		{
			base.Activate(self, order, manager);
			PlayLaunchSounds();

			if (info.TargetActors.Count == 0)
				return;

			var targets = self.World.Actors.Where(a => a.IsInWorld && !a.IsDead
				&& info.TargetActors.Contains(a.Info.Name)
				&& a.Owner != self.Owner
				&& info.ValidRelationships.HasRelationship(self.Owner.RelationshipWith(a.Owner)))
				.Select(a => a.Location)
				.ToArray();

			if (targets.Length == 0)
				return;

			self.World.AddFrameEndTask(w =>
			{
				foreach (var cell in targets)
				{
					var camera = w.CreateActor(info.CameraActor,
					[
						new LocationInit(cell),
						new OwnerInit(self.Owner),
					]);

					camera.QueueActivity(new Wait(info.LifeTime));
					camera.QueueActivity(new RemoveSelf());
				}
			});
		}
	}
}
