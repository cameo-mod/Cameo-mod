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
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// YURI-HARV-COUNT-01 (YURI_ECON_RCA_01 7b821e45, Orchestrator ruling 12-18, USER ruling 12-18: a miner is a refinery AND its harvesters, its slaves are
	// free; row yuri_harv_count_01). A Yuri-shaped ruleset built from traits: slaves
	// (Harvester, Buildable without a Queue), a mobile slave miner (spawner of 4 slaves, transforms into the deployed miner), the deployed miner (a building
	// spawner), a plain harvester truck, a deploy-only miner (no own spawner, transforms into the deployed one) and a drone carrier (spawns no harvester).
	[TestFixture]
	public sealed class YuriHarvCount01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static BuildableInfo Buildable(string queue)
		{
			var b = new BuildableInfo();
			if (queue != null)
				FieldLoader.LoadFieldOrProperty(b, "Queue", queue);
			return b;
		}

		static SlaveMinerSpawnerMasterInfo Spawner(string actors)
		{
			var s = new SlaveMinerSpawnerMasterInfo();
			FieldLoader.LoadFieldOrProperty(s, "Actors", actors);
			return s;
		}

		static TransformsInfo Into(string actor)
		{
			var t = new TransformsInfo();
			FieldLoader.LoadFieldOrProperty(t, "IntoActor", actor);
			return t;
		}

		static Dictionary<string, ActorInfo> Rules()
		{
			var list = new[]
			{
				new ActorInfo("yrslav", Buildable(null), new HarvesterInfo(), new BaseSpawnerSlaveInfo()),
				new ActorInfo("tank", Buildable("Vehicle")),
				new ActorInfo("miner", Buildable("Vehicle"), Spawner("YRSLAV, yrslav, yrslav, yrslav"), Into("miner_deployed")),
				new ActorInfo("miner_deployed", Buildable("Building"), new BuildingInfo(), Spawner("yrslav, yrslav, yrslav, yrslav"), Into("miner")),
				new ActorInfo("deployer", Buildable("Vehicle"), Into("miner_deployed")),
				new ActorInfo("truck", Buildable("Vehicle"), new MobileInfo(), new HarvesterInfo()),
				new ActorInfo("carrier", Buildable("Vehicle"), Spawner("tank, tank")),
			};

			var rules = new Dictionary<string, ActorInfo>(StringComparer.Ordinal);
			foreach (var a in list)
				rules[a.Name] = a;
			return rules;
		}

		[Test]
		public void YieldComesFromTraitsDirectOrThroughTransforms()
		{
			var r = Rules();
			Assert.That(HarvesterProducersCA.Yield(r["yrslav"], r), Is.EqualTo(1), "a harvester brings itself");
			Assert.That(HarvesterProducersCA.Yield(r["truck"], r), Is.EqualTo(1));
			Assert.That(HarvesterProducersCA.Yield(r["miner"], r), Is.EqualTo(4), "own spawner, actor names matched case-insensitively");
			Assert.That(HarvesterProducersCA.Yield(r["deployer"], r), Is.EqualTo(4), "no own spawner: the actor it transforms into spawns 4");
			Assert.That(HarvesterProducersCA.Yield(r["carrier"], r), Is.EqualTo(0), "spawns no harvester");
			Assert.That(HarvesterProducersCA.Yield(r["tank"], r), Is.EqualTo(0));
		}

		[Test]
		public void ProducersAreBuildableNonHarvesterUnitsThatBringHarvesters()
		{
			var producers = HarvesterProducersCA.Derive(Rules());
			Assert.That(producers, Is.EquivalentTo(new Dictionary<string, int> { ["miner"] = 4, ["deployer"] = 4 }),
				"no slave (no queue, and a harvester), no truck (a listed harvester), no deployed miner (a building: the base builder's refinery), no carrier; "
				+ "the producers are sized in miners by HARV-VALUE-02, never bought as harvesters");
		}

		[Test]
		public void ADeployedMinerFillsItsRefineryQuotaAndALostSlaveIsNoShortfall()
		{
			var r = Rules();
			var slaves = new[] { r["yrslav"], r["yrslav"], r["yrslav"], r["yrslav"] };
			Assert.That(HarvesterProducersCA.Live(slaves, 1, 4), Is.EqualTo(4), "one deployed miner = its refinery's full quota (the old list count read 0)");
			Assert.That(HarvesterProducersCA.Live(new[] { r["yrslav"] }, 1, 4), Is.EqualTo(4), "three slaves lost: still the full quota, no harvester demand");
			Assert.That(HarvesterProducersCA.Live(Array.Empty<ActorInfo>(), 2, 4), Is.EqualTo(8), "slaves are never counted one by one");
			Assert.That(HarvesterProducersCA.Live(new[] { r["truck"], r["truck"], r["yrslav"] }, 1, 4), Is.EqualTo(6), "bought harvesters count as before, plus the miner's quota");
			Assert.That(HarvesterProducersCA.Live(new[] { r["truck"] }, 0, 4), Is.EqualTo(1), "no spawner refinery: the plain count");
		}

		[Test]
		public void APausedSpawnerIsAPlainRefinery()
		{
			Assert.That(HarvesterProducersCA.SpawnerActive(new[] { (false, false) }), Is.True, "Yuri deployed miner, Naxis refinery: no pause");
			Assert.That(HarvesterProducersCA.SpawnerActive(new[] { (false, true) }), Is.False, "TKM refinery before its Support Labor plug: paused (Sonnet F1)");
			Assert.That(HarvesterProducersCA.SpawnerActive(new[] { (true, false) }), Is.False, "disabled");
			Assert.That(HarvesterProducersCA.SpawnerActive(new[] { (false, true), (false, false) }), Is.True, "any spawning master");
			Assert.That(HarvesterProducersCA.SpawnerActive(Array.Empty<(bool, bool)>()), Is.False);

			var glue = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.YuriHarvCount01.cs");
			Assert.That(glue, Does.Contain("HarvesterProducersCA.SpawnerActive(a.TraitsImplementing<BaseSpawnerMaster>().Select(m => (m.IsTraitDisabled, m.IsTraitPaused)))"));
			Assert.That(glue, Does.Contain("if (SpawningRefinery(a))"), "the quota counts only a spawning refinery");
		}

		[Test]
		public void TheRequestPicksOnlyABuildableItemCheapestPerHarvester()
		{
			Assert.That(HarvesterProducersCA.PickBuildable(Array.Empty<(string, int, int)>()), Is.Null, "nothing buildable: no request (no foreign fallback)");
			Assert.That(HarvesterProducersCA.PickBuildable(new[] { ("truck", 1400, 1), ("truck2", 1100, 1) }), Is.EqualTo("truck2"), "the cheapest");
			Assert.That(HarvesterProducersCA.PickBuildable(new[] { ("truck", 1400, 1), ("miner", 2500, 4) }), Is.EqualTo("miner"), "per harvester, if ever given a yield");
			Assert.That(HarvesterProducersCA.PickBuildable(new[] { ("b", 1000, 1), ("a", 1000, 1) }), Is.EqualTo("a"), "tie by name");
			Assert.That(HarvesterProducersCA.PickBuildable(new[] { ("zero", 10, 0) }), Is.Null, "a yield of 0 is no harvester product");
		}

		[Test]
		public void TheWiringIsBehindTheRowAndNeverFallsBackToAForeignType()
		{
			var glue = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.YuriHarvCount01.cs");
			Assert.That(glue, Does.Contain("public bool HarvCountByTraitOn => producerIndex != null && !ablateHarvCountByTrait.Off(player, AblationIds.YuriHarvCount01);"));
			Assert.That(glue, Does.Not.Contain("GetInfoByCommonName"), "F3: no mod-wide fallback");
			Assert.That(glue, Does.Contain("if (!info.HarvesterCountByTrait)\n\t\t\t\treturn;"), "row off: no producer set, no index");

			var module = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs");
			Assert.That(module, Does.Contain("YuriHarvCountInit(info);"), "derived in the constructor (load time)");
			Assert.That(module, Does.Contain("var harvInfo = countByTrait ? BuildableHarvesterProduct() : AIUtils.GetBuildableInfoByCommonName(Info.HarvesterTypes, player);"));
			Assert.That(module, Does.Contain("RecordHarvesterChange(\"harvester_request_skipped\", \"no_buildable_harvester\", numHarvesters, limit);"));
			Assert.That(module, Does.Contain("numHarvesters = CountOwnHarvesters(Info.HarvestersPerRefinery);"));
			Assert.That(module, Does.Contain("(countByTrait && a.Info.HasTraitInfo<BaseSpawnerSlaveInfo>())"), "the value cap skips the free slaves");
			Assert.That(module, Does.Contain("liveValue = (int)Math.Min(int.MaxValue, liveValue + (long)spawnerRefineries * perRefinery);"), "a miner fills its slot's value");
			Assert.That(glue, Does.Contain("if (Info.HarvesterTypes.Contains(item.Name) && seen.Add(item.Name))"), "a miner is never bought as a harvester");

			var target = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvesterTarget.cs");
			Assert.That(target, Does.Contain("harvestersLive = harvesterModule.CountOwnHarvesters(Math.Max(2, Info.HarvesterTargetPerRefinery));"), "the quota is the target per refinery");
			Assert.That(target, Does.Contain("h.HarvesterTypes.Contains(a.Info.Name)"), "row off: the old count");

			Assert.That(AblationIds.YuriHarvCount01, Is.EqualTo("yuri_harv_count_01"));
			Assert.That(new HarvesterBotModuleCAInfo().HarvesterCountByTrait, Is.False, "off in code");
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tHarvesterCountByTrait: true\n"));
		}
	}
}
