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
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("A vehicle made at a factory is placed at the exit's spawn point by its own drawn body, not by its actor origin: the drawn body's centroid lands on the",
		"spawn point (the engine has one SpawnOffset per Exit and puts the actor origin there), and a body longer than ReferenceLength sits deeper by half the difference so its nose",
		"stays where a reference vehicle's nose is. Only a unit created by a factory exit is moved (it carries the exit's creation delay and rally point inits).",
		"Length and the centroid are measured from the art (drawn pixels at the unit's own scale, world units, 1024 a cell).")]
	public class SpawnFitInfo : TraitInfo
	{
		[Desc("Length of the drawn body along the unit's nose, in world units.")]
		public readonly int Length = 0;

		[Desc("How far the body's centre lies ahead of the actor origin along the nose (negative: behind it), in world units.")]
		public readonly int CentroidForward = 0;

		[Desc("How far the body's centre lies to the unit's right of the actor origin, in world units.")]
		public readonly int CentroidSide = 0;

		[Desc("The length of the vehicle the exit's SpawnOffset was set for. A longer body is moved back by half the difference. -1: no length correction.")]
		public readonly int ReferenceLength = -1;

		public override object Create(ActorInitializer init) { return new SpawnFit(init, this); }
	}

	public class SpawnFit : INotifyCreated
	{
		readonly SpawnFitInfo info;
		readonly bool fromExit;

		public SpawnFit(ActorInitializer init, SpawnFitInfo info)
		{
			this.info = info;

			// the exit branch of Production.DoProduction adds all three; an actor placed by hand or dropped by a transport carries none of them
			fromExit = init.Contains<CenterPositionInit>() && init.Contains<CreationActivityDelayInit>() && init.Contains<FacingInit>();
		}

		/// <summary>How far back along the nose, and sideways, the actor origin moves so the drawn body sits where the exit means it to (world units).</summary>
		public static void Shift(SpawnFitInfo info, out int forward, out int right)
		{
			forward = -info.CentroidForward;
			right = -info.CentroidSide;
			if (info.ReferenceLength >= 0 && info.Length > info.ReferenceLength)
				forward -= (info.Length - info.ReferenceLength) / 2;
		}

		void INotifyCreated.Created(Actor self)
		{
			if (!fromExit)
				return;


			var mobile = self.TraitOrDefault<Mobile>();
			if (mobile == null)
				return;

			Shift(info, out var forward, out var right);
			if (forward == 0 && right == 0)
				return;

			var nose = new WVec(0, -1024, 0).Rotate(WRot.FromYaw(mobile.Facing));
			var side = new WVec(1024, 0, 0).Rotate(WRot.FromYaw(mobile.Facing));
			var pos = mobile.CenterPosition;
			var moved = pos + new WVec((nose.X * forward + side.X * right) / 1024, (nose.Y * forward + side.Y * right) / 1024, 0);
			mobile.SetCenterPosition(self, moved);
		}
	}
}
