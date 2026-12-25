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
using System.Collections.Generic;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("For units whose pictures are drawn at even screen angles: turns each shot's start point to where the barrel is drawn.",
		"The engine places a gun offset as a tilted camera would see it, which misses such a picture on the diagonals.")]
	public class GeneralsScreenTrueMuzzlesInfo : TraitInfo, Requires<BodyOrientationInfo>, Requires<ArmamentInfo>
	{
		[Desc("Names of the armaments whose shot point is turned. Empty: every armament of this actor.")]
		public readonly FrozenSet<string> Armaments = FrozenSet<string>.Empty;

		public override object Create(ActorInitializer init) { return new GeneralsScreenTrueMuzzles(this); }
	}

	public class GeneralsScreenTrueMuzzles : INotifyCreated, INotifyAttack
	{
		readonly GeneralsScreenTrueMuzzlesInfo info;
		readonly Dictionary<Barrel, WVec> offsets = new();
		BodyOrientation body;

		public GeneralsScreenTrueMuzzles(GeneralsScreenTrueMuzzlesInfo info)
		{
			this.info = info;
		}

		void INotifyCreated.Created(Actor self)
		{
			body = self.Trait<BodyOrientation>();
			foreach (var armament in self.TraitsImplementing<Armament>())
				if (info.Armaments.Count == 0 || info.Armaments.Contains(armament.Info.Name))
					foreach (var barrel in armament.Barrels)
						offsets[barrel] = barrel.Offset;
		}

		// A transport also hands its own attack listeners to the weapons of those firing from inside it, so the weapon has to be this actor's.
		public static bool Applies(object weaponOwner, object self, bool inWorld)
		{
			return inWorld && ReferenceEquals(weaponOwner, self);
		}

		// The heading an even-angle picture was drawn at: turned so that it shows on screen at the angle of the true heading.
		public static WAngle DrawnHeading(WAngle heading, WAngle cameraPitch)
		{
			return WAngle.ArcTan(cameraPitch.Sin() * heading.Sin() / 1024, heading.Cos());
		}

		// The offset which, turned by the true heading and placed by the engine as usual, lands on the barrel as drawn.
		public static WVec Turn(in WVec offset, WAngle heading, WAngle cameraPitch)
		{
			return offset.Rotate(WRot.FromYaw(DrawnHeading(heading, cameraPitch) - heading));
		}

		// Armament.FireBarrel calls this before it reads the barrel's offset, once for every shot.
		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel)
		{
			if (!Applies(a.Actor, self, self.IsInWorld) || !offsets.TryGetValue(barrel, out var offset))
				return;

			// The same heading Armament.CalculateFireEffectOffset turns the offset by.
			var heading = a.Turret?.WorldOrientation.Yaw ?? body.QuantizeOrientation(self.Orientation).Yaw;
			barrel.Offset = Turn(offset, heading, body.CameraPitch);
		}

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel) { }
	}
}
