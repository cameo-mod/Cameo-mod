#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// OWN-ECONOMY-VALUE-01 (USER 12-23: by value, never by number): the own economy in the tech/expansion posture axis weighs harvesters by price.
	// It follows the switch of ENEMY-HARVESTER-VALUE-01: a worth below 0 means the row is off.
	[TestFixture]
	public sealed class OwnEconomyValue01Test
	{
		static int ByValue(int harvesters, int price, int refineries) =>
			HarvesterWorthCA.Points(harvesters, HarvesterWorthCA.Worth((long)harvesters * price, 1000), refineries);

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void OffAndStandardHarvestersGiveTheOldPoints()
		{
			for (var harvesters = 0; harvesters < 20; harvesters++)
				for (var refineries = 0; refineries < 6; refineries++)
				{
					Assert.That(HarvesterWorthCA.Points(harvesters, -1, refineries), Is.EqualTo(harvesters + refineries * 2), "off");
					Assert.That(ByValue(harvesters, 1000, refineries), Is.EqualTo(harvesters + refineries * 2), "standard price");
				}
		}

		[Test]
		public void WorkersCountHalfAndDearHarvestersMore()
		{
			Assert.That(ByValue(8, 500, 2), Is.EqualTo(8), "8 workers and 2 refineries: 4 + 4, by number 12");
			Assert.That(ByValue(5, 1400, 2), Is.EqualTo(11), "5 dear harvesters and 2 refineries: 7 + 4, by number 9");
			Assert.That(ByValue(1, 500, 0), Is.EqualTo(1), "half a point rounds up");
			Assert.That(HarvesterWorthCA.Points(0, 0, 0), Is.EqualTo(0), "no harvester with the row on is worth 0, not off");
		}

		[Test]
		public void TheAxisSampleReadsTheWorth()
		{
			var master = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(master, Does.Contain("OwnEconomy = HarvesterWorthCA.Points(ownHarvesters, ownHarvesterWorth, ownRefineries),"));
			Assert.That(master, Does.Not.Contain("ownHarvesters + ownRefineries * 2"));
		}

		// The harvester target of ScaleTargetsBotModule still counts enemy harvesters by number. That is harmless only while the generic bot's cap is a value.
		[Test]
		public void TheGenericBotCapsHarvestersByValue()
		{
			var generic = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes
				.Single(n => n.Key == "HarvesterBotModuleCA@generic").Value.Nodes;
			Assert.That(generic.Single(n => n.Key == "HarvesterRefineryValueCap").Value.Value, Is.EqualTo("true"));
		}
	}
}
