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
	[Desc("A turret for units whose pictures are drawn at even screen angles: its offset is turned to where the picture shows it,",
		"the way GeneralsScreenTrueMuzzles turns a gun's offset. The engine places the offset as a tilted camera would see it.")]
	public class GeneralsScreenTrueTurretedInfo : TurretedInfo
	{
		public override object Create(ActorInitializer init) { return new GeneralsScreenTrueTurreted(init, this); }
	}

	public class GeneralsScreenTrueTurreted : Turreted
	{
		BodyOrientation body;
		WAngle placedFor;

		public GeneralsScreenTrueTurreted(ActorInitializer init, TurretedInfo info)
			: base(init, info) { }

		protected override void Created(Actor self)
		{
			base.Created(self);
			body = self.Trait<BodyOrientation>();
			placedFor = body.QuantizeOrientation(self.Orientation).Yaw;
			Place(placedFor);
		}

		protected override void Tick(Actor self)
		{
			// The same heading Turreted.Position turns the offset by. Worked out again only when the body has turned.
			var heading = body.QuantizeOrientation(self.Orientation).Yaw;
			if (heading != placedFor)
			{
				placedFor = heading;
				Place(heading);
			}

			base.Tick(self);
		}

		void Place(WAngle heading)
		{
			localOffset = GeneralsScreenTrueMuzzles.Turn(Info.Offset, heading, body.CameraPitch) - Info.Offset;
		}
	}
}
