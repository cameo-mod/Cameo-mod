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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// YURI-HARV-COUNT-01 (YURI_ECON_RCA_01 7b821e45, Orchestrator ruling 12-18; row yuri_harv_count_01). A Yuri-shaped ruleset built from traits: slaves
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
				new ActorInfo("yrslav", Buildable(null), new HarvesterInfo()),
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
				"no slave (no queue, and a harvester), no truck (a listed harvester), no deployed miner (a building: the base builder's refinery), no carrier");
		}

		[Test]
		public void YuriLiveCountIsAboveZeroWithDeployedAndMobileMiners()
		{
			var r = Rules();
			var producers = HarvesterProducersCA.Derive(r);
			var own = new[] { r["miner_deployed"], r["yrslav"], r["yrslav"], r["yrslav"], r["yrslav"], r["miner"], r["tank"] };
			var (live, pending) = HarvesterProducersCA.Count(own, producers);
			Assert.That(live, Is.EqualTo(4), "the four slaves of the deployed miner count (the old list count read 0)");
			Assert.That(pending, Is.EqualTo(4), "the mobile miner brings four once it deploys");
		}

		[Test]
		public void TheRequestPicksOnlyABuildableItemCheapestPerHarvester()
		{
			Assert.That(HarvesterProducersCA.PickBuildable(Array.Empty<(string, int, int)>()), Is.Null, "nothing buildable: no request (no foreign fallback)");
			Assert.That(HarvesterProducersCA.PickBuildable(new[] { ("truck", 1400, 1), ("miner", 2500, 4) }), Is.EqualTo("miner"), "625 per harvester beats 1400");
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
			Assert.That(module, Does.Contain("CountOwnHarvesters(out numHarvesters, out _);"));

			var target = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvesterTarget.cs");
			Assert.That(target, Does.Contain("harvesterModule.CountOwnHarvesters(out harvestersLive, out pending);"));
			Assert.That(target, Does.Contain("harvestersQueued += effective * harvesterModule.HarvesterYield(type);"));
			Assert.That(target, Does.Contain("harvestersQueued += pending;"));
			Assert.That(target, Does.Contain("queue.BuildableItems().Where(b => harvesterModule.IsHarvesterProduct(b.Name))"));
			Assert.That(target, Does.Contain("!harvesterModule.IsHarvesterProduct(name)"), "the cap covers the producers too");

			Assert.That(AblationIds.YuriHarvCount01, Is.EqualTo("yuri_harv_count_01"));
			Assert.That(new HarvesterBotModuleCAInfo().HarvesterCountByTrait, Is.False, "off in code");
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tHarvesterCountByTrait: true\n"));
		}
	}
}
