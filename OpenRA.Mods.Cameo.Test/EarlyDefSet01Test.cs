#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// EARLY-DEF-SET-01: a small early ground defence set without a sighting; more and earlier on a short way and a small map.
	[TestFixture]
	public class EarlyDefSet01Test
	{
		const int Near = 40;
		const int Mid = 100;
		const int Far = 160;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Module(string file) => Source("mods/CA/Traits/BotModules/" + file);

		[TestCase(20, 3, 4)]
		[TestCase(40, 3, 4)]
		[TestCase(70, 2, 3)]
		[TestCase(100, 2, 3)]
		[TestCase(130, 1, 2)]
		[TestCase(160, 1, 1)]
		[TestCase(300, 1, 1)]
		public void TheSetShrinksWithTheMapDistance(int distance, int min, int max)
		{
			Assert.That(EarlyDefencePlan.ByDistance(distance, Near, Mid, Far, 3, 2, 1), Is.EqualTo(min));
			Assert.That(EarlyDefencePlan.ByDistance(distance, Near, Mid, Far, 4, 3, 1), Is.EqualTo(max));
		}

		[TestCase(40, 0)]
		[TestCase(70, 750)]
		[TestCase(100, 1500)]
		[TestCase(160, 3000)]
		public void TheSetStartsLaterOnALongWay(int distance, int offset) =>
			Assert.That(EarlyDefencePlan.ByDistance(distance, Near, Mid, Far, 0, 1500, EarlyDefencePlan.MaxStartOffsetTicks), Is.EqualTo(offset));

		[Test]
		public void TheNearestReachableStartCountsAndNoGroundWayIsTheLongestDistance()
		{
			Assert.That(EarlyDefencePlan.NearestPath([-1, 90, 40, -1]), Is.EqualTo(40));
			Assert.That(EarlyDefencePlan.NearestPath([-1]), Is.EqualTo(int.MaxValue));
			Assert.That(EarlyDefencePlan.NearestPath([]), Is.EqualTo(int.MaxValue));
			Assert.That(EarlyDefencePlan.MapDistance(60, 100, Far), Is.EqualTo(80));
			Assert.That(EarlyDefencePlan.MapDistance(int.MaxValue, 100, Far), Is.EqualTo(Far));
			Assert.That(EarlyDefencePlan.MapDistance(500, 100, Far), Is.EqualTo(Far));
		}

		[Test]
		public void TheSwitchIsOffInCodeAndArmedForTheGenericBot()
		{
			Assert.That(Module("BaseBuilderBotModuleCA.cs"), Does.Contain("public readonly bool EarlyDefenceSet = false;"));

			var player = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;
			var generic = player.Single(n => n.Key == "BaseBuilderBotModuleCA@generic").Value.Nodes;
			Assert.That(generic.Single(n => n.Key == "EarlyDefenceSet").Value.Value.Trim(), Is.EqualTo("true"));
			Assert.That(player.Where(n => n.Key != "BaseBuilderBotModuleCA@generic").SelectMany(n => n.Value.Nodes).Any(n => n.Key == "EarlyDefenceSet"), Is.False);
		}

		[Test]
		public void OnlyTheEarlyStageIsFreeOfTheSightingHolds()
		{
			Assert.That(Module("BotModuleLogic/BaseBuilderQueueManagerCA.DefenceOnSight01.cs"),
				Does.Contain("!(candidate.Stage == BaseBuildStage.S4AntiRush && baseBuilder.EarlyDefenceSetArmed)"));

			var stage = Module("BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01Defence.cs");
			Assert.That(stage, Does.Contain("if (b.RefineryTypes.Count > 0 && AIUtils.CountActorByCommonName(baseBuilder.RefineryBuildings) <= 0)"), "a standing first refinery");
			Assert.That(stage, Does.Contain("&& !EarlyDefenceUnseen();"), "row off = the hold as before");
		}

		// A way five cells east and then ten south: start at (5, 10), home at (0, 0).
		static int Corner(CPos c) =>
			c.Y == 0 && c.X >= 0 && c.X <= 5 ? 15 - c.X : c.X == 5 && c.Y > 0 && c.Y <= 10 ? 10 - c.Y : -1;

		[Test]
		public void TheDefenceFacesTheWayAroundTheCornerNotTheStraightLine()
		{
			Assert.That(EarlyDefencePlan.WayCell(new CPos(0, 0), Corner, 8), Is.EqualTo(new CPos(5, 3)));
			Assert.That(EarlyDefencePlan.WayCell(new CPos(0, 0), Corner, 40), Is.EqualTo(new CPos(5, 10)), "a short way ends at the start");
			Assert.That(EarlyDefencePlan.WayCell(new CPos(9, 9), Corner, 8), Is.Null, "no way from home");
			Assert.That(EarlyDefencePlan.WayCell(new CPos(5, 10), Corner, 8), Is.Null);
		}

		[Test]
		public void TheDefencePlannerTakesTheWayWhileNothingWasSeen()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/DefenseCoveragePlanner.cs");
			Assert.That(planner, Does.Contain("return baseBuilders.FirstOrDefault(b => b.IsTraitEnabled())?.EarlyDefenceWayCell();"));
			Assert.That(planner, Does.Contain("if (EarlyWayCell() is CPos way)\n\t\t\t\treturn way;"), "before the map centre");
			Assert.That(planner, Does.Contain("if (lane < 0 && !antiAir && EarlyWayCell() != null"), "the first ground defences all on the way's side");
			Assert.That(Module("BotModuleLogic/BaseBuilderQueueManagerCA.cs"),
				Does.Contain("!DefenseMasked(actorInfo.Name, bi, cell) && !EarlyDefenceKept(actorInfo.Name, bi, cell)"), "kept cells stay free");
			Assert.That(Source("mods/Cameo/Traits/BotModules/DefenseCoveragePlanner.Local.cs"),
				Does.Contain("if (!expansion && pressure.All(p => p == 0) && EarlyWayCell() is CPos way)"), "main base only, and only before a hit");
			Assert.That(Module("BaseBuilderBotModuleCA.EarlyDefSet01.cs"), Does.Contain("if (!EarlyDefenceSetArmed)\n\t\t\t\treturn null;"), "row off = as before");
		}
	}
}
