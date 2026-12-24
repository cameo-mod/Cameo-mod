#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// HARV-VALUE-02 (row harv_income_edge_01; HARV_VALUE_02_INCOME_EDGE_SIZING_01 6b02081d; Orchestrator rulings Q1-Q4 and spawner ruling A; USER 12-14
	// income edge; USER 12-18 miner rule). Pure maths of HarvIncomeEdgeCA plus source pins of the glue.
	[TestFixture]
	public sealed class HarvIncomeEdge01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheEnemyValueIsTheMeanOverObservedEnemies()
		{
			Assert.That(HarvIncomeEdgeCA.EnemyValue(Array.Empty<long>()), Is.EqualTo(0), "nothing observed = 0");
			Assert.That(HarvIncomeEdgeCA.EnemyValue(new long[] { 0, 0 }), Is.EqualTo(0));
			Assert.That(HarvIncomeEdgeCA.EnemyValue(new long[] { 1400, 0, 2800 }), Is.EqualTo(2100), "an unscouted enemy does not dilute the mean");
			Assert.That(HarvIncomeEdgeCA.EnemyValue(new long[] { 1, 2 }), Is.EqualTo(2), "rounded half up");
		}

		[Test]
		public void TheHarvesterTargetLeansAboveBaseWithinTheCap()
		{
			// Nothing observed: still margin x base (Q1), within the cap.
			var e = HarvIncomeEdgeCA.Harvesters(8, 10, 0, 1400, 1200);
			Assert.That((e.Want, e.Final, e.Excess, e.FieldBoundHit), Is.EqualTo((10, 10, 0, false)));

			// An observed enemy with 14 trucks: want 17, capped at 10, the excess goes to the DEV row only (Q3).
			e = HarvIncomeEdgeCA.Harvesters(8, 10, 14 * 1400, 1400, 1200);
			Assert.That((e.Want, e.Final, e.Excess), Is.EqualTo((17, 10, 7)));

			// The floor 1000 = parity (Q4): a lower margin is clamped up.
			Assert.That(HarvIncomeEdgeCA.Harvesters(8, 10, 0, 1400, 500).Final, Is.EqualTo(8));
			Assert.That(HarvIncomeEdgeCA.Harvesters(8, 100, 0, 1400, 9000).Final, Is.EqualTo(24), "the ceiling 3000");

			// Never below the base target, none without a refinery, no division by a zero value.
			Assert.That(HarvIncomeEdgeCA.Harvesters(8, 6, 0, 1400, 1200).Final, Is.EqualTo(8));
			Assert.That(HarvIncomeEdgeCA.Harvesters(0, 0, 5000, 1400, 1200).Final, Is.EqualTo(0));
			Assert.That(HarvIncomeEdgeCA.Harvesters(8, 10, 5000, 0, 1200).Final, Is.EqualTo(10));
		}

		[Test]
		public void TheMinerTargetIsBoundedByPlanAndFields()
		{
			// USER 12-18, in miners: planned 2, nothing observed: ceil(2.4) = 3.
			var e = HarvIncomeEdgeCA.Miners(2, 10, 0, 1000, 1200);
			Assert.That((e.Want, e.Final, e.FieldBoundHit), Is.EqualTo((3, 3, false)));

			// An enemy with 11200 of harvesters against 1000 per miner: 12 -> want 15, the field bound 10 holds (flag for the DEV row).
			e = HarvIncomeEdgeCA.Miners(2, 10, 11200, 1000, 1200);
			Assert.That((e.Want, e.Final, e.Excess, e.FieldBoundHit), Is.EqualTo((15, 10, 5, true)));
			Assert.That(HarvIncomeEdgeCA.Miners(2, 0, 0, 1000, 1200).Final, Is.EqualTo(0), "no field, no miner");

			// No runaway: the target reads the plan, not the own miner count, so owning the target ends the want.
			Assert.That(HarvIncomeEdgeCA.MinerWanted(2, e = HarvIncomeEdgeCA.Miners(2, 10, 0, 1000, 1200)), Is.True);
			Assert.That(HarvIncomeEdgeCA.MinerWanted(3, e), Is.False);
			Assert.That(HarvIncomeEdgeCA.FieldBound(3, 2), Is.EqualTo(5));
		}

		[Test]
		public void OnlyAFullySpawningEconomyTakesTheMinerPath()
		{
			Assert.That(HarvIncomeEdgeCA.SpawnerEconomy(3, 3), Is.True, "Yuri: every deployed miner spawns");
			Assert.That(HarvIncomeEdgeCA.SpawnerEconomy(3, 2), Is.False, "TKM refinery before its plug, or a captured plain refinery");
			Assert.That(HarvIncomeEdgeCA.SpawnerEconomy(0, 0), Is.False, "no refinery");
		}

		[Test]
		public void FieldsAreGroupedDescribedAndHeld()
		{
			var fields = HarvIncomeEdgeCA.GroupFields(new[] { new CPos(10, 0), new CPos(5, 6), new CPos(1, 1), new CPos(0, 0), new CPos(5, 5) });
			Assert.That(fields.Count, Is.EqualTo(3), "8-connected: the diagonal joins");
			Assert.That(fields[0], Is.EqualTo(new[] { new CPos(0, 0), new CPos(1, 1) }));
			Assert.That(fields[1], Is.EqualTo(new[] { new CPos(5, 5), new CPos(5, 6) }));
			Assert.That(fields[2], Is.EqualTo(new[] { new CPos(10, 0) }));

			var f = HarvIncomeEdgeCA.Describe(new[] { new CPos(0, 0), new CPos(1, 0), new CPos(2, 0) });
			Assert.That((f.Center, f.MinX, f.MinY, f.MaxX, f.MaxY), Is.EqualTo((new CPos(1, 0), 0, 0, 2, 0)));
			Assert.That(HarvIncomeEdgeCA.Held(f, new CPos(6, 0), 4), Is.True);
			Assert.That(HarvIncomeEdgeCA.Held(f, new CPos(7, 0), 4), Is.False);
			Assert.That(HarvIncomeEdgeCA.Held(f, new CPos(1, -4), 4), Is.True);

			Assert.That(HarvIncomeEdgeCA.FieldFree(true, true, false), Is.True);
			Assert.That(HarvIncomeEdgeCA.FieldFree(false, true, false), Is.False, "unseen (fog-honest)");
			Assert.That(HarvIncomeEdgeCA.FieldFree(true, false, false), Is.False, "unreachable");
			Assert.That(HarvIncomeEdgeCA.FieldFree(true, true, true), Is.False, "held");
		}

		[Test]
		public void TheObservedSightingCarriesItsValue()
		{
			Assert.That(new BotObservedEnemy(5, new CPos(3, 4), 1200, true, false, null).Value, Is.EqualTo(0), "old callers: unknown");
			Assert.That(new BotObservedEnemy(5, new CPos(3, 4), 1200, true, false, null, 1400).Value, Is.EqualTo(1400));
			Assert.That(AblationIds.HarvIncomeEdge01, Is.EqualTo("harv_income_edge_01"));
		}

		[Test]
		public void TheGlueIsWired()
		{
			var target = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvesterTarget.cs");
			Assert.That(target, Does.Contain("harvesterTarget = harvesterModule.IncomeEdgeTarget(refineries - spawning, spawning, Info.HarvesterTargetPerRefinery, Info.HarvesterCapSlackPerRefinery);"));
			Assert.That(target, Does.Contain("harvesterCap = Math.Max(harvesterCap, harvesterTarget);"));

			var stage = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(stage, Does.Contain("var minerPick = adequacy == RefineryAdequacy.Met && !handoffWanted ? SpawnerMinerPick(buildableThings) : null;"));
			Assert.That(stage, Does.Contain("var refinery = minerPick ?? GetProducibleBuilding(baseBuilder.Info.RefineryTypes, buildableThings);"), "every later gate still stands");

			var glue = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.HarvIncomeEdge01.cs");
			Assert.That(glue, Does.Contain("if (!HarvIncomeEdgeCA.SpawnerEconomy(own, spawning))"));
			Assert.That(glue, Does.Contain("RefineryLearn.Resolve(edgeKnobs, HarvIncomeEdgeCA.MarginKnob, Info.HarvIncomeEdgeMarginPermille, HarvIncomeEdgeCA.MinMargin, HarvIncomeEdgeCA.MaxMargin)"));
			Assert.That(glue, Does.Contain("var reachable = explored && pathFinder.PathExistsForLocomotor(minerLocomotor, source.Location, field.Center);"));

			var module = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs");
			Assert.That(module.IndexOf("IncomeEdgeInit(info);", StringComparison.Ordinal),
				Is.GreaterThan(module.IndexOf("YuriHarvCountInit(info);", StringComparison.Ordinal)), "the spawner set is read after it is derived");
			Assert.That(module, Does.Contain("public readonly bool HarvIncomeEdge = false;"));

			var situation = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(situation, Does.Contain("yield return new BotObservedEnemy(seen.ActorID, seen.Location, seen.LastSeenTick, true, false, enemy, harvValue, firstSeenTick: seen.FirstSeenTick);"));
		}
	}
}
