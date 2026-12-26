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

using System;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Pictures drawn at even screen angles show a heading at that same angle on screen. A shot's start point must show there too.</summary>
	[TestFixture]
	public class ScreenTrueMuzzlesTest
	{
		static readonly BodyOrientationInfo Body = new();

		// How far, in 1024ths of a turn, the engine's own placement of a forward offset shows from the heading on screen.
		static int Miss(WVec offset, WAngle heading)
		{
			var shown = Body.LocalToWorld(offset.Rotate(WRot.FromYaw(heading)));
			var miss = (new WVec(shown.X, shown.Y, 0).Yaw.Angle - heading.Angle + 1536) % 1024 - 512;
			return Math.Abs(miss);
		}

		[Test]
		public void TheShotStartsWhereTheBarrelIsDrawnAtEightHeadings()
		{
			var offset = new WVec(1000, 0, 200);
			for (var h = 0; h < 1024; h += 128)
			{
				var heading = new WAngle(h);
				var turned = GeneralsScreenTrueMuzzles.Turn(offset, heading, Body.CameraPitch);
				Assert.That(Miss(turned, heading), Is.LessThanOrEqualTo(3), $"heading {h}");
				Assert.That(turned.Z, Is.EqualTo(offset.Z));

				// The straight headings were right already and stay exactly as they were.
				if (h % 256 == 0)
					Assert.That(turned, Is.EqualTo(offset), $"heading {h}");
			}
		}

		[Test]
		public void TheEngineAloneMissesTheDrawnBarrelOnDiagonals()
		{
			// 40 units of 1024 are 14 degrees: at 45 degrees the engine shows the point at 57.
			Assert.That(Miss(new WVec(1000, 0, 0), new WAngle(128)), Is.GreaterThan(30));
			Assert.That(Miss(new WVec(1000, 0, 0), new WAngle(384)), Is.GreaterThan(30));
		}

		[Test]
		public void TheDrawnHeadingFollowsTheExactAngleAllTheWayRound()
		{
			var s = Math.Sin(40 * Math.PI / 180);
			for (var h = 0; h < 1024; h++)
			{
				var r = h * Math.PI / 512;
				var exact = Math.Atan2(s * Math.Sin(r), Math.Cos(r)) * 512 / Math.PI;
				var drawn = GeneralsScreenTrueMuzzles.DrawnHeading(new WAngle(h), Body.CameraPitch).Angle;
				var off = ((drawn - exact + 1536) % 1024 + 1024) % 1024 - 512;
				Assert.That(Math.Abs(off), Is.LessThanOrEqualTo(3), $"heading {h}");
			}
		}

		[Test]
		public void PassengersFiringFromInsideAreLeftAlone()
		{
			var transport = new object();
			var rider = new object();
			Assert.That(GeneralsScreenTrueMuzzles.Applies(rider, transport, true), Is.False);
			Assert.That(GeneralsScreenTrueMuzzles.Applies(transport, transport, false), Is.False);
			Assert.That(GeneralsScreenTrueMuzzles.Applies(transport, transport, true), Is.True);
		}
	}
}
