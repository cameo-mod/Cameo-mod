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
using System.Globalization;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Parts that sit on a unit whose pictures are drawn at even screen angles must be drawn where the picture has them.</summary>
	[TestFixture]
	public class ScreenTruePartsTest
	{
		static readonly BodyOrientationInfo Body = new();

		// The Battleship's fore and aft turret and the Chinook's four fire ports.
		static readonly WVec[] Parts =
		{
			new(371, 31, 0), new(-500, 31, 0),
			new(304, 152, 1189), new(304, -152, 1189), new(-304, 152, 1189), new(-304, -152, 1189)
		};

		// Where each part is in the picture at the 32 headings, counted counterclockwise from north in steps of 32: screen pixels
		// from the unit's center, x to the right and y down, in the order of the parts above.
		static readonly string[] Drawn =
		{
			"1.5,-11.1 1.5,15.0 7.1,-64.8 -7.1,-64.8 7.1,-46.6 -7.1,-46.6",
			"-0.8,-11.1 4.4,14.7 5.3,-65.3 -8.9,-64.2 8.9,-47.3 -5.3,-46.1",
			"-3.0,-11.0 7.4,14.2 3.2,-65.7 -10.5,-63.4 10.5,-48.1 -3.2,-45.8",
			"-5.5,-10.6 10.5,13.4 1.0,-65.9 -12.1,-62.3 12.1,-49.1 -1.0,-45.6",
			"-8.1,-9.9 13.8,12.1 -1.7,-65.9 -13.7,-61.0 13.7,-50.5 1.7,-45.6",
			"-11.0,-8.7 17.3,10.2 -4.7,-65.5 -15.0,-59.2 15.0,-52.3 4.7,-46.0",
			"-13.8,-6.8 20.5,7.4 -8.1,-64.5 -15.8,-56.9 15.8,-54.6 8.1,-47.0",
			"-16.2,-4.2 22.8,3.6 -11.5,-62.8 -15.7,-54.1 15.7,-57.4 11.5,-48.7",
			"-17.4,-0.9 23.4,-0.9 -14.2,-60.3 -14.2,-51.2 14.2,-60.3 14.2,-51.2",
			"-17.0,2.4 21.9,-5.3 -15.7,-57.4 -11.5,-48.7 11.5,-62.8 15.7,-54.1",
			"-15.4,5.3 18.9,-8.9 -15.8,-54.6 -8.1,-47.0 8.1,-64.5 15.8,-56.9",
			"-13.1,7.4 15.2,-11.5 -15.0,-52.3 -4.7,-46.0 4.7,-65.5 15.0,-59.2",
			"-10.6,8.9 11.4,-13.1 -13.7,-50.5 -1.7,-45.6 1.7,-65.9 13.7,-61.0",
			"-8.2,9.9 7.9,-14.1 -12.1,-49.1 1.0,-45.6 -1.0,-65.9 12.1,-62.3",
			"-5.9,10.5 4.6,-14.7 -10.5,-48.1 3.2,-45.8 -3.2,-65.7 10.5,-63.4",
			"-3.6,10.9 1.5,-15.0 -8.9,-47.3 5.3,-46.1 -5.3,-65.3 8.9,-64.2",
			"-1.5,11.1 -1.5,-15.0 -7.1,-46.6 7.1,-46.6 -7.1,-64.8 7.1,-64.8",
			"0.8,11.1 -4.4,-14.7 -5.3,-46.1 8.9,-47.3 -8.9,-64.2 5.3,-65.3",
			"3.0,11.0 -7.4,-14.2 -3.2,-45.8 10.5,-48.1 -10.5,-63.4 3.2,-65.7",
			"5.5,10.6 -10.5,-13.4 -1.0,-45.6 12.1,-49.1 -12.1,-62.3 1.0,-65.9",
			"8.1,9.9 -13.8,-12.1 1.7,-45.6 13.7,-50.5 -13.7,-61.0 -1.7,-65.9",
			"11.0,8.7 -17.3,-10.2 4.7,-46.0 15.0,-52.3 -15.0,-59.2 -4.7,-65.5",
			"13.8,6.8 -20.5,-7.4 8.1,-47.0 15.8,-54.6 -15.8,-56.9 -8.1,-64.5",
			"16.2,4.2 -22.8,-3.6 11.5,-48.7 15.7,-57.4 -15.7,-54.1 -11.5,-62.8",
			"17.4,0.9 -23.4,0.9 14.2,-51.2 14.2,-60.3 -14.2,-51.2 -14.2,-60.3",
			"17.0,-2.4 -21.9,5.3 15.7,-54.1 11.5,-62.8 -11.5,-48.7 -15.7,-57.4",
			"15.4,-5.3 -18.9,8.9 15.8,-56.9 8.1,-64.5 -8.1,-47.0 -15.8,-54.6",
			"13.1,-7.4 -15.2,11.5 15.0,-59.2 4.7,-65.5 -4.7,-46.0 -15.0,-52.3",
			"10.6,-8.9 -11.4,13.1 13.7,-61.0 1.7,-65.9 -1.7,-45.6 -13.7,-50.5",
			"8.2,-9.9 -7.9,14.1 12.1,-62.3 -1.0,-65.9 1.0,-45.6 -12.1,-49.1",
			"5.9,-10.5 -4.6,14.7 10.5,-63.4 -3.2,-65.7 3.2,-45.8 -10.5,-48.1",
			"3.6,-10.9 -1.5,15.0 8.9,-64.2 -5.3,-65.3 5.3,-46.1 -8.9,-47.3",
		};

		// The engine's own placement of an offset at a heading, in screen pixels of a 48 pixel cell.
		static (double X, double Y) Placed(WVec offset, WAngle heading)
		{
			var world = Body.LocalToWorld(offset.Rotate(WRot.FromYaw(heading)));
			return (world.X * 48 / 1024.0, (world.Y - world.Z) * 48 / 1024.0);
		}

		static double Miss((double X, double Y) a, string drawn)
		{
			var xy = drawn.Split(',');
			var dx = a.X - double.Parse(xy[0], CultureInfo.InvariantCulture);
			var dy = a.Y - double.Parse(xy[1], CultureInfo.InvariantCulture);
			return Math.Sqrt(dx * dx + dy * dy);
		}

		[Test]
		public void EveryPartIsPlacedWhereThePictureHasItAtAllHeadings()
		{
			for (var k = 0; k < 32; k++)
			{
				var heading = new WAngle(k * 32);
				var drawn = Drawn[k].Split(' ');
				for (var i = 0; i < Parts.Length; i++)
				{
					var turned = GeneralsScreenTrueMuzzles.Turn(Parts[i], heading, Body.CameraPitch);
					Assert.That(Miss(Placed(turned, heading), drawn[i]), Is.LessThan(0.25), $"part {i} at step {k}");
					Assert.That(turned.Z, Is.EqualTo(Parts[i].Z));

					// The straight headings were right already and stay exactly as they were.
					if (k % 8 == 0)
						Assert.That(turned, Is.EqualTo(Parts[i]), $"part {i} at step {k}");
				}
			}
		}

		[Test]
		public void TheEngineAloneMissesThePictureByPixels()
		{
			var worst = 0.0;
			for (var k = 0; k < 32; k++)
				for (var i = 0; i < Parts.Length; i++)
					worst = Math.Max(worst, Miss(Placed(Parts[i], new WAngle(k * 32)), Drawn[k].Split(' ')[i]));

			Assert.That(worst, Is.GreaterThan(3));
		}

		[Test]
		public void TwoActorsDoNotShareTheirFirePorts()
		{
			// A port turned for one Chinook must not move on another, nor in the rule both were made from.
			var written = new[] { new WVec(304, 152, 1189), new WVec(-304, -152, 1189) };
			var rule = new GeneralsScreenTrueAttackGarrisonedInfo();
			typeof(AttackGarrisonedInfo).GetField(nameof(AttackGarrisonedInfo.PortOffsets)).SetValue(rule, (WVec[])written.Clone());

			var one = GeneralsScreenTrueAttackGarrisonedInfo.OwnPorts(rule);
			var other = GeneralsScreenTrueAttackGarrisonedInfo.OwnPorts(rule);
			one.PortOffsets[0] = new WVec(1, 2, 3);

			Assert.That(other.PortOffsets, Is.EqualTo(written));
			Assert.That(rule.PortOffsets, Is.EqualTo(written));
			Assert.That(one.PortOffsets[1], Is.EqualTo(written[1]));
		}
	}
}
