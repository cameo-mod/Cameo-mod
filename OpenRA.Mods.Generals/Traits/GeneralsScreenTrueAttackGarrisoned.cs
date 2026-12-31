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
	[Desc("AttackGarrisoned for units whose pictures are drawn at even screen angles: each fire port is turned to where the picture",
		"shows it, the way GeneralsScreenTrueMuzzles turns a gun's offset.")]
	public class GeneralsScreenTrueAttackGarrisonedInfo : AttackGarrisonedInfo
	{
		// The engine reads the ports from its rule, and they turn with each actor, so every actor gets its own copy of the rule
		// with its own list of ports.
		public static GeneralsScreenTrueAttackGarrisonedInfo OwnPorts(GeneralsScreenTrueAttackGarrisonedInfo rule)
		{
			var own = (GeneralsScreenTrueAttackGarrisonedInfo)rule.MemberwiseClone();
			typeof(AttackGarrisonedInfo).GetField(nameof(PortOffsets)).SetValue(own, (WVec[])rule.PortOffsets.Clone());
			return own;
		}

		public override object Create(ActorInitializer init)
		{
			return new GeneralsScreenTrueAttackGarrisoned(init.Self, OwnPorts(this), PortOffsets);
		}
	}

	public class GeneralsScreenTrueAttackGarrisoned : AttackGarrisoned
	{
		readonly WVec[] written;
		BodyOrientation body;
		WAngle placedFor;

		public GeneralsScreenTrueAttackGarrisoned(Actor self, GeneralsScreenTrueAttackGarrisonedInfo own, WVec[] written)
			: base(self, own)
		{
			this.written = written;
		}

		protected override void Created(Actor self)
		{
			base.Created(self);
			body = self.Trait<BodyOrientation>();
			placedFor = body.QuantizeOrientation(self.Orientation).Yaw;
			Place(placedFor);
		}

		protected override void Tick(Actor self)
		{
			// The same heading AttackGarrisoned turns a port by. Worked out again only when the body has turned.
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
			for (var i = 0; i < written.Length; i++)
				Info.PortOffsets[i] = GeneralsScreenTrueMuzzles.Turn(written[i], heading, body.CameraPitch);
		}
	}
}
