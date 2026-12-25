#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Frozen;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;

namespace OpenRA.Mods.Cameo.Test
{
	// DEFENCE-ON-FIRST-SIGHT-01: no ground defence before the first enemy sight, also after the second refinery, unless an enemy is near or hits.
	[TestFixture]
	public class DefenceOnFirstSight01Test
	{
		const int Near = 28;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Module(string file) => Source("mods/CA/Traits/BotModules/" + file);

		static MiniYamlNode[] PlayerBlocks() => MiniYaml.FromString(Source("packaging/ai.yaml"), "ai")
			.Single(n => n.Key == "Player").Value.Nodes.ToArray();

		static string Field(MiniYamlNode node, string key) => node.Value.Nodes.Single(n => n.Key == key).Value.Value.Trim();

		// The queues as the content packs resolve them for these types; tools/tests/test_early_defence_on_sight_01.py reads the yaml itself.
		[TestCase("latinsyndicate_combatbarracks", "Building,RABuilding", false)]
		[TestCase("latinsyndicate_defensebureau", "Building,RABuilding", false)]
		[TestCase("naxis_airfield", "Building,RABuilding", false)]
		[TestCase("schwarzermond_airfield", "Building,RABuilding", false)]
		[TestCase("td_gdi_guardtower", "Defence,RADefence", true)]
		public void OnlyWhatADefenceQueueBuildsIsHeldBeforeFirstSight(string type, string queues, bool held)
		{
			var builder = PlayerBlocks().Single(b => b.Key == "BaseBuilderBotModuleCA@generic");
			var defenceQueues = Field(builder, "DefenseQueues").Split(',').Select(q => q.Trim()).ToFrozenSet();
			Assert.That(DefenceSightGate.InDefenceQueue(queues.Split(','), defenceQueues), Is.EqualTo(held), type);
		}

		[Test]
		public void TwoRefineriesDoNotOpenTheHoldBeforeAnEnemyWasSeen()
		{
			var gate = new DefenceSightGate();
			gate.NoteRefineries(2, false);
			gate.NoteRefineries(4, false);
			Assert.That(gate.IsClosed, Is.True);

			gate.NoteRefineries(2, true);
			Assert.That(gate.Opened, Is.EqualTo(DefenceSightGate.Reason.SecondRefinery));
		}

		[Test]
		public void SightAloneDoesNotOpenItBeforeTheSecondRefinery()
		{
			var gate = new DefenceSightGate();
			gate.NoteRefineries(1, true);
			Assert.That(gate.IsClosed, Is.True, "after first sight the old rule applies");
		}

		[Test]
		public void AnEnemyNearOrHittingOpensItWithoutTheSecondRefinery()
		{
			var near = new DefenceSightGate();
			near.NoteRefineries(2, false);
			near.NoteSeen(1, 2, Near, Near);
			Assert.That(near.Opened, Is.EqualTo(DefenceSightGate.Reason.SeenNear));

			var hit = new DefenceSightGate();
			hit.NoteRefineries(2, false);
			hit.NoteHit(3, Near);
			Assert.That(hit.Opened, Is.EqualTo(DefenceSightGate.Reason.BaseHit));
		}

		[Test]
		public void TheRowIsOffInCodeAndArmedOnTheGenericBot()
		{
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("defence_on_first_sight_01"));

			var module = Module("BaseBuilderBotModuleCA.cs");
			Assert.That(module, Does.Contain("public readonly bool DefenceOnFirstSight = false;"));

			var armed = PlayerBlocks().Where(b => b.Value.Nodes.Any(n => n.Key == "DefenceOnFirstSight")).ToArray();
			Assert.That(armed.Select(b => b.Key), Is.EqualTo(new[] { "BaseBuilderBotModuleCA@generic" }));
			Assert.That(Field(armed[0], "DefenceOnSight"), Is.EqualTo("true"), "the row only tightens that hold");

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("\n  defence_on_first_sight_01: [defence_on_sight_01]"));
			Assert.That(switches, Does.Contain("\n  defence_on_first_sight_01: restraint"));
			Assert.That(switches, Does.Contain("      DefenceOnFirstSight: true\n"));
		}

		[Test]
		public void TheExitIsTheLongestOpening()
		{
			var builder = PlayerBlocks().Single(b => b.Key == "BaseBuilderBotModuleCA@generic");
			var opening = PlayerBlocks().Single(b => b.Value.Nodes.Any(n => n.Key == "OpeningMaxTicks"));
			Assert.That(Field(builder, "DefenceFirstSightExitTicks"), Is.EqualTo(Field(opening, "OpeningMaxTicks")));

			var wiring = Module("BaseBuilderBotModuleCA.DefenceOnSight01.cs");
			Assert.That(wiring, Does.Contain("if (defenceEnemySeen || world.WorldTick >= Info.DefenceFirstSightExitTicks)\n\t\t\t\treturn defenceEnemySeen = true;"));
			Assert.That(wiring, Does.Contain("return !canTell;"), "a bot that cannot tell keeps the second-refinery rule");
		}

		[Test]
		public void BeforeFirstSightEveryStageHoldsAndTheSightComesFromTheBotsOwnMemory()
		{
			var row = Module("BotModuleLogic/BaseBuilderQueueManagerCA.DefenceOnSight01.cs");
			Assert.That(row, Does.Contain("&& baseBuilder.DefenceSightClosed || baseBuilder.DefenceAwaitsFirstSight)"));
			Assert.That(row, Does.Contain("IsArmedDefenceInfo(info) && IsGroundDefence(info)"), "anti-air is not held");
			Assert.That(row, Does.Contain("&& (!baseBuilder.DefenceAwaitsFirstSight || BuiltByDefenceQueue(info)) && EarlyDefenceUnseen();"), "production stays");

			var planner = Module("BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(planner, Does.Contain("&& !FrontDefenceWanted(law))"), "a held front defence want does not keep the opening order off");

			var master = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			var start = master.IndexOf("bool IBotFirstSightProvider.TryGetEnemySeen(out bool seen)", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0));
			var body = master[start..master.IndexOf("long IBotSeenAirValueProvider", start, StringComparison.Ordinal)];
			Assert.That(body, Does.Contain("if (!((IBotFoggedEnemyProvider)this).FoggedObservation)\n\t\t\t\treturn false;"));
			Assert.That(body, Does.Contain("fogMemory.Remembered(enemy).Count > 0"));
			Assert.That(body, Does.Not.Contain("ActorsHaving").And.Not.Contain("world.Actors"), "no walk over actors the bot may not see");
		}
	}
}
