#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// DOCTRINE-FINISH-01 (rows tier_finish_hold_01, tier_producer_rear_01).
	[TestFixture]
	public sealed class DoctrineFinish01Test
	{
		const string Modules = "mods/CA/Traits/BotModules/";
		const string Logic = Modules + "BotModuleLogic/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static T Load<T>(params (string Key, string Value)[] fields)
			where T : new() => FieldLoader.Load<T>(new MiniYaml("", fields.Select(f => new MiniYamlNode(f.Key, f.Value)).ToArray()));

		// The doctrine of the game: 5000 credits over 3000 ticks, so 2 credits a tick.
		static bool Step(TierFinishHold hold, int now, object item, int remaining, long bank) => hold.Step(now, item, 5000, 3000, remaining, bank);

		[Test]
		public void TheHoldStartsWhenTheNextTickCannotBePaidAndEndsWithTheDoctrine()
		{
			Assert.That(TierFinishHold.PerTick(5000, 3000), Is.EqualTo(2));
			Assert.That(TierFinishHold.PerTick(0, 0), Is.EqualTo(1));

			var hold = new TierFinishHold();
			var doctrine = new object();
			Assert.That(Step(hold, 100, doctrine, 4000, 2), Is.False, "the next tick is paid");
			Assert.That(Step(hold, 101, doctrine, 4000, 1), Is.True, "short");
			Assert.That(Step(hold, 200, doctrine, 3900, 500), Is.True, "a little cash does not end it");
			Assert.That(Step(hold, 300, null, 0, 0), Is.False, "done, or its producer is lost");
			Assert.That(Step(hold, 301, new object(), 5000, 0), Is.True, "the next doctrine starts its own hold");
		}

		[Test]
		public void TheHoldEndsWhenTheBankCoversTheRest()
		{
			var hold = new TierFinishHold();
			var doctrine = new object();
			Assert.That(Step(hold, 0, doctrine, 3000, 0), Is.True);
			Assert.That(Step(hold, 10, doctrine, 3000, 3000), Is.False);
			Assert.That(hold.Spent, Is.False);
			Assert.That(Step(hold, 20, doctrine, 2900, 0), Is.True, "short again");
		}

		[Test]
		public void TheTimeBoundEndsItForThatDoctrineOnly()
		{
			var hold = new TierFinishHold();
			var doctrine = new object();
			Assert.That(Step(hold, 1000, doctrine, 5000, 0), Is.True);
			Assert.That(Step(hold, 6999, doctrine, 4000, 0), Is.True);
			Assert.That(Step(hold, 7000, doctrine, 4000, 0), Is.False, "twice the build time");
			Assert.That(hold.Spent, Is.True);
			Assert.That(Step(hold, 7001, doctrine, 4000, 0), Is.False, "it does not start again");
			Assert.That(Step(hold, 7002, new object(), 5000, 0), Is.True);
		}

		[Test]
		public void TheTimeBoundCountsFromTheFirstStartAlsoAcrossAPause()
		{
			var hold = new TierFinishHold();
			var doctrine = new object();
			Assert.That(Step(hold, 1000, doctrine, 5000, 0), Is.True);
			Assert.That(Step(hold, 2000, doctrine, 4000, 4000), Is.False, "the bank covers the rest");
			Assert.That(Step(hold, 6000, doctrine, 4000, 0), Is.True, "short again");
			Assert.That(Step(hold, 7000, doctrine, 4000, 0), Is.False, "twice the build time after the first start, not after the second");
			Assert.That(hold.Spent, Is.True);
		}

		[Test]
		public void OnlyTheAntiAirStillNeededPassesTheHold()
		{
			var buildable = new HashSet<string> { "turret", "sam", "flak" };
			Assert.That(TierFinishHold.Passing(buildable, new[] { "flak", "sam" }), Is.EqualTo(new[] { "flak", "sam" }), "need unmet: the anti-air passes, the ground turret does not");
			Assert.That(TierFinishHold.Passing(buildable, new[] { "patriot" }), Is.Empty, "not buildable now");
			Assert.That(TierFinishHold.Passing(buildable, Array.Empty<string>()), Is.Empty, "need met, or no AA-FIRST-01: all of S9 waits");
		}

		[Test]
		public void TheProducerIsFoundFromTheRulesAndADoneDoctrineIsNotOpen()
		{
			var dome = new ActorInfo("dome", new BuildingInfo(), new ProvidesPrerequisiteInfo(), Load<ProductionInfo>(("Produces", "Upgrades")));
			var barracks = new ActorInfo("barracks", new BuildingInfo(), new ProvidesPrerequisiteInfo(), Load<ProductionInfo>(("Produces", "Infantry")));
			var otherDome = new ActorInfo("otherdome", new BuildingInfo(), new ProvidesPrerequisiteInfo(), Load<ProductionInfo>(("Produces", "Upgrades")));
			var doctrine = new ActorInfo("doctrine", Load<BuildableInfo>(("Queue", "Upgrades"), ("Prerequisites", "~dome, barracks, !tier_1")),
				new ProvidesPrerequisiteInfo(), Load<ProvidesPrerequisiteInfo>(("Prerequisite", "tier_1")));
			var ordinary = new ActorInfo("ordinary", Load<BuildableInfo>(("Queue", "Upgrades"), ("Prerequisites", "~otherdome")), new ProvidesPrerequisiteInfo());

			var (all, rear) = TierProducerIndex.Build(new[] { dome, barracks, otherDome, doctrine, ordinary }, new HashSet<string> { "Upgrades" }, n => n == "doctrine");
			Assert.That(rear.Keys, Is.EqualTo(new[] { "dome" }), "not the barracks (other queue), not the producer of an upgrade that unlocks nothing");
			Assert.That(all.Keys, Is.EqualTo(new[] { "dome" }));
			Assert.That(rear["dome"].Single(), Is.EquivalentTo(new[] { "!tier_1", "!doctrine" }));
			Assert.That(TierProducerIndex.OpenTerms(new[] { "~!done", "~dome" }, new[] { "level" }, "doctrine"), Is.EquivalentTo(new[] { "!done", "!level" }));
		}

		static ActorInfo Producer(string name, string produces, params TraitInfo[] more) => new(name,
			new TraitInfo[] { new BuildingInfo(), new ProvidesPrerequisiteInfo(), Load<ProductionInfo>(("Produces", produces)) }.Concat(more).ToArray());

		static ActorInfo Doctrine(string queue, string producer) => new("doctrine",
			Load<BuildableInfo>(("Queue", queue), ("Prerequisites", "~" + producer)), new ProvidesPrerequisiteInfo());

		// The producer is known (a standing one serves the doctrine), but it is never sent to the rear.
		static void NeverRear(ActorInfo producer, ActorInfo doctrine, params ActorInfo[] others)
		{
			var (all, rear) = TierProducerIndex.Build(new[] { producer, doctrine }.Concat(others), new HashSet<string> { "Upgrades", "BuildingAddons" }, n => n == "doctrine");
			Assert.That(all.Keys, Is.EqualTo(new[] { producer.Name }));
			Assert.That(rear, Is.Empty);
		}

		[Test]
		public void AYardIsNeverRear() => NeverRear(Producer("yard", "Upgrades", new BaseBuildingInfo()), Doctrine("Upgrades", "yard"));

		[Test]
		public void AProducerOfMobileUnitsIsNeverRear() =>
			NeverRear(Producer("factory", "Upgrades, Vehicle"), Doctrine("Upgrades", "factory"), new ActorInfo("tank", new MobileInfo(), Load<BuildableInfo>(("Queue", "Vehicle"))));

		[Test]
		public void AProducerThatOnlyMatchesThroughItsPlugsIsNeverRear()
		{
			var plug = new ActorInfo("plug", new PlugInfo(), Load<BuildableInfo>(("Queue", "BuildingAddons")));
			NeverRear(Producer("host", "BuildingAddons"), Doctrine("BuildingAddons", "host"), plug);

			// A plug queue beside the doctrine's own queue excludes nothing.
			var (_, rear) = TierProducerIndex.Build(new[] { Producer("host", "Upgrades, BuildingAddons"), Doctrine("Upgrades", "host"), plug },
				new HashSet<string> { "Upgrades", "BuildingAddons" }, n => n == "doctrine");
			Assert.That(rear.Keys, Is.EqualTo(new[] { "host" }));
		}

		[Test]
		public void AStandingYardThatProducesTheDoctrineStillCounts()
		{
			var module = Source(Modules + "BaseBuilderBotModuleCA.TierDoctrine01.cs");
			Assert.That(module, Does.Contain("!tierRearProducers.TryGetValue(name, out var doctrines)"));
			Assert.That(module, Does.Contain("&& tierProducers.ContainsKey(a.Info.Name))"), "the standing test reads every producer, the excluded kinds too");
		}

		[Test]
		public void OnlyExtraDefencesAndTheCrawlLinkWait()
		{
			var defence = Source(Logic + "BaseBuilderQueueManagerCA.Pipeline01Defence.cs");
			Assert.That(defence.Split("TierFinishHolds()").Length - 1, Is.EqualTo(1), "S9 only: S4, S5 and S8 do not ask");
			var s9 = defence.IndexOf("IEnumerable<string> PipelineExtraDefenceStage(", StringComparison.Ordinal);
			var ask = defence.IndexOf("if (baseBuilder.TierFinishHolds())\n\t\t\t{\n\t\t\t\tforeach (var name in HeldAntiAir(buildable))\n\t\t\t\t\tyield return name;\n\n\t\t\t\tyield break;\n\t\t\t}", StringComparison.Ordinal);
			Assert.That(ask, Is.InRange(s9, defence.IndexOf("bool PipelineStageAdmits(", StringComparison.Ordinal)));
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.BqOrder01.cs"),
				Does.Contain("bqOrderHold || baseBuilder.TierFinishHolds() ? BqOrderCA.WithoutLink(wants, law.WantedLinkBuilding, law.WantedMcvPrerequisite, law.WantedFrontDefence) : wants;"));
		}

		[Test]
		public void TheOnlyProducerIsPlacedLikeAFragileBuildingAndIsNoLink()
		{
			var module = Source(Modules + "BaseBuilderBotModuleCA.cs");
			Assert.That(module, Does.Contain("!ManagedBunkerType(actorName) && (FragileNames.Contains(actorName) || IsTierProducerRear(actorName))"));
			Assert.That(module, Does.Contain("public readonly bool TierFinishHold = false;"));
			Assert.That(module, Does.Contain("public readonly bool TierProducerRear = false;"));

			var queue = Source(Logic + "BaseBuilderQueueManagerCA.cs");
			Assert.That(queue, Does.Contain("if (lawLink && baseBuilder.IsFragileType(currentBuilding.Item))\n\t\t\t\t\t\t\tlawLink = false;"));
			Assert.That(queue, Does.Contain("playerBuildings.Count(a => baseBuilder.FragileNames.Contains(a.Info.Name))"), "the expansion balance counts tech centres as before");
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs"), Does.Contain("if (IsCrawlLink(item, BotBunkerRule.Managed(player, item), colonyBuilder != null) && !TierProducerRear(item))"));
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlLinkNeed.cs"), Does.Contain("!IsCrawlLink(info, BotBunkerRule.Managed(player, info), colonyBuilder != null) || TierProducerRear(info) ||"));

			var ai = Source("packaging/ai.yaml");
			Assert.That(ai.Split("\n\t\tTierFinishHold: true\n").Length - 1, Is.EqualTo(1), "armed once");
			Assert.That(ai.Split("\n\t\tTierProducerRear: true\n").Length - 1, Is.EqualTo(1), "armed once");
		}
	}
}
