#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// MASTERAI-COST-01: the cheaper enemy profile must give the numbers of the old one.
	[TestFixture]
	public sealed class MasterAiCost01Test
	{
		[Test]
		public void TheZoneAnswersAsTheOldDistanceTestForEveryCell()
		{
			var centres = new[] { new CPos(40, 40), new CPos(47, 52), new CPos(90, 12) };
			foreach (var radius in new[] { -1, 0, 1, 15 })
			{
				var zone = new PressureZone(centres, radius);
				var different = 0;
				var inside = 0;
				for (var x = 0; x <= 120; x++)
				{
					for (var y = 0; y <= 80; y++)
					{
						var cell = new CPos(x, y);
						var old = centres.Any(b => (cell - b).Length <= radius);
						if (zone.Contains(cell) != old)
							different++;
						if (old)
							inside++;
					}
				}

				Assert.That(different, Is.EqualTo(0), "radius " + radius);
				Assert.That(inside > 0, Is.EqualTo(radius >= 0), "radius " + radius);
			}

			Assert.That(new PressureZone(Array.Empty<CPos>(), 15).Contains(new CPos(1, 1)), Is.False);
		}

		static string Source(string path, [System.Runtime.CompilerServices.CallerFilePath] string testPath = "") =>
			File.ReadAllText(Path.Combine(Path.GetDirectoryName(testPath), "..", path)).Replace("\r\n", "\n");

		[Test]
		public void TheRowIsItsOwnNeutralSwitchAndTheOldPathStays()
		{
			var switches = Source("tools/ai/increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  masterai_cost_01: neutral"));
			Assert.That(switches, Does.Contain("\n    MasterAiBotModule:\n      FastEnemyProfile: true\n"));
			Assert.That(Source("mods/cameo/ai/ai.yaml"), Does.Contain("\n\t\tFastEnemyProfile: true\n"));

			var module = Source("OpenRA.Mods.Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(module, Does.Contain("public readonly bool FastEnemyProfile = false;"));
			Assert.That(module, Does.Contain("var records = fast ? (IEnumerable<ObservedActor>)observed : observed.OrderBy(a => a.ActorID);"));
			Assert.That(module, Does.Contain("if (fast ? zone.Contains(actor.Location) : AnyOwnBuildingNear(ownBuildings, actor.Location))"));
		}
	}
}
