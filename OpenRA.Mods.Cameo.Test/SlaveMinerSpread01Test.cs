#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

// SLAVE-MINER-SPREAD-01 (row slave_miner_spread_01): a big field takes more than one mobile refinery, one for every SlaveMinerCellsPerMiner resource cells.
// Pure tests and source pins.
using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using Miner = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionPlannerBotModule.SlaveMinerSite;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class SlaveMinerSpread01Test
	{
		const string Planner = "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule";

		static readonly CVec[] TwoByTwo = [new(0, 0), new(1, 0), new(0, 1), new(1, 1)];

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void AFieldTakesOneRefineryForEveryShareOfResourceCells()
		{
			Assert.That(Miner.Capacity(1, 40), Is.EqualTo(1), "the smallest field still takes one");
			Assert.That(Miner.Capacity(40, 40), Is.EqualTo(1));
			Assert.That(Miner.Capacity(41, 40), Is.EqualTo(2));
			Assert.That(Miner.Capacity(150, 40), Is.EqualTo(4));
			Assert.That(Miner.Capacity(0, 40), Is.EqualTo(1));
			Assert.That(Miner.Capacity(5, 0), Is.EqualTo(5), "a share below one cell counts as one");
		}

		[Test]
		public void TwoDeployCellsNeverOverlap()
		{
			var taken = new HashSet<CPos> { new(10, 10), new(11, 10), new(10, 11), new(11, 11) };

			Assert.That(Miner.Clear(TwoByTwo, new CPos(11, 11), taken), Is.False, "one shared cell");
			Assert.That(Miner.Clear(TwoByTwo, new CPos(12, 10), taken), Is.True, "side by side");
			Assert.That(Miner.Clear(TwoByTwo, new CPos(10, 10), new HashSet<CPos>()), Is.True);
		}

		[Test]
		public void AHeldGoalKeepsTheNumberItWasChosenWith()
		{
			var part = Source(Planner + ".SlaveMinerField01.cs");
			Assert.That(part, Does.Contain("if (MinerFieldServed(goal.Centre, goal.Capacity, mcv.ActorID))"), "no new count while driving");
			Assert.That(part, Does.Contain("Capacity = fields[pick].Capacity,"));
			Assert.That(part, Does.Contain("if (other.Key != ignore?.ActorID && world.GetActorById(other.Key) is { IsDead: false, IsInWorld: true })"), "the cells other miners head for");
			Assert.That(part, Does.Contain("if (!SlaveMinerSite.Clear(footprint, site.Cell, taken) || "));
		}

		[Test]
		public void AnotherMinersFailedTryDoesNotEndAHeldGoal()
		{
			var part = Source(Planner + ".SlaveMinerField01.cs");
			Assert.That(part, Does.Contain("if ((SlaveMinerSpreadOn ? MinerFieldParked(goal.Field) : MinerFieldBlocked(goal.Field))"), "shared field: only a park ends it");
			Assert.That(part, Does.Contain("bool MinerFieldParked(int field) => parkedUntil.TryGetValue(field, out var parked) && world.WorldTick < parked;"));
		}

		[Test]
		public void TheWiring()
		{
			var planner = Source(Planner + ".cs");
			Assert.That(planner, Does.Contain("public readonly bool SlaveMinerSpread = false;"), "code default off");
			Assert.That(planner, Does.Contain("public readonly int SlaveMinerCellsPerMiner = 40;"));

			var part = Source(Planner + ".SlaveMinerField01.cs");
			Assert.That(part, Does.Contain("bool SlaveMinerSpreadOn => Info.SlaveMinerSpread && !ablateSlaveMinerSpread.Off(player, AblationIds.SlaveMinerSpread01);"));
			Assert.That(part, Does.Contain("RefineryLearn.Resolve(RefineryKnobs, \"slave_miner.cells_per_miner\", Info.SlaveMinerCellsPerMiner, 10, 200)"));
			Assert.That(part, Does.Contain(": 1;"), "row off = one refinery fills a field");
			Assert.That(AblationIds.SlaveMinerSpread01, Is.EqualTo("slave_miner_spread_01"));

			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tSlaveMinerSpread: true\n"), "armed for the generic bots");
		}
	}
}
