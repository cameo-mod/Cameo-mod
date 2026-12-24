#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	public sealed partial class PowerHardFloorOwner05Test
	{
		sealed class CrawlGapLaw : IBotExpansionTargetProvider
		{
			public CPos? ExpansionTarget => new CPos(3, 3);
			public CPos? RefineryClaimTarget => ExpansionTarget;
			public int ExpansionTargetClaimRadius => 3;
			public bool WantsRefineryAtExpansionTarget => false;
			public bool RefineryLawActive => true;
			public string WantedLinkBuilding => WaitingCrawlPower?.Load.Name;
			public CrawlPowerWait WaitingCrawlPower { get; set; }
		}

		[Test]
		public void WaitingLinkUsesRealDrawAndKeepsThePlacementFloor()
		{
			var floor = (int)PowerArbiter.HardFloorTarget(1000, 1000, 0);
			var f = new Fixture(floor + 1, 1000, 500);
			f.Grant(true);
			var load = f.Item(FirstDraw);
			Assert.That(f.Plant(f.Build), Is.Null);
			Assert.That(f.Owner.HardFloorAllowsCrawlWant(load), Is.False);
			Assert.That(f.Owner.HardFloorCrawlGap(load), Is.True);
			Assert.That(f.Owner.HardFloorCrawlGap(f.Item(Cheap)), Is.False);
			Assert.That(f.Allows(f.Build, FirstDraw), Is.False);
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, load), Is.SameAs(f.Item(Cheap)));
			f.Accept(f.Build, Cheap);
			f.Advance();
			Assert.That(f.Owner.HardFloorCrawlGap(load), Is.False);
			Assert.That(f.Owner.HardFloorAllowsCrawlWant(load), Is.True);
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, load), Is.Null);
		}

		[Test]
		public void ProbesDoNotSpendAndNoSecondPlantEvenBeforeTheQueueReflectsTheFirst()
		{
			var floor = (int)PowerArbiter.HardFloorTarget(1000, 1000, 0);
			var f = new Fixture(floor + 1, 1000, 500);
			f.Grant(true);
			var load = f.Item(FirstDraw);
			var edge = new CPos(4, 3);
			var start = new CPos(1, 1);
			var wait = CrawlPowerWait.Publish(null, load, FirstDraw, 2, edge, start);
			var law = new CrawlGapLaw { WaitingCrawlPower = wait };
			Mount(f.Owner, "expansionTargetProviders", new IBotExpansionTargetProvider[] { law });
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, load), Is.SameAs(f.Item(Cheap)));
			wait.NotePlantOrdered(f.Item(SecondDraw), f.Owner.PlayerPower.PowerProvided);
			Assert.That(wait.Ordered, Is.False);
			Assert.That(Invoke(f.Owner, "PowerAllowsPick", f.Build, f.Item(Cheap), load), Is.EqualTo(true));
			f.Issue(f.Build, Cheap);
			wait.NotePlantOrdered(load, f.Owner.PlayerPower.PowerProvided);
			f.Advance();
			law.WaitingCrawlPower = CrawlPowerWait.Publish(wait, load, FirstDraw, 2, edge, start);
			Assert.That(law.WaitingCrawlPower, Is.SameAs(wait));
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, load), Is.Null);
			Assert.That(Invoke(f.Owner, "PowerAllowsPick", f.Build, f.Item(Cheap), load), Is.EqualTo(false));
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, f.Item(Refinery)), Is.SameAs(f.Item(Cheap)));
		}

		[Test]
		public void HeavyLinkRearmsOnlyAfterAPlacedIncreaseAndStopsWhenItFits()
		{
			var initial = (int)PowerArbiter.HardFloorTarget(1000, 1000, 0) + 1;
			var f = new Fixture(initial, 1000, 500);
			f.Grant(true);
			var load = new ActorInfo("heavy-link", Configure<PowerInfo>((nameof(PowerInfo.Amount), -300)));

			// The fixture's own items get this from their ruleset. Without it the trait counts as disabled and the load draws nothing.
			load.TraitInfo<PowerInfo>().RulesetLoaded(null, load);
			var wait = CrawlPowerWait.Publish(null, load, load.Name, 2, new CPos(4, 3), null);
			var law = new CrawlGapLaw { WaitingCrawlPower = wait };
			Mount(f.Owner, "expansionTargetProviders", new IBotExpansionTargetProvider[] { law });
			var power = f.Owner.PlayerPower;
			var plant = f.Item(Cheap);
			Assert.That(f.Owner.HardFloorCrawlGap(load), Is.True);
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, load), Is.SameAs(plant));
			f.Issue(f.Build, Cheap);
			wait.NotePlantOrdered(load, power.PowerProvided);
			f.Advance();
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, load), Is.Null);
			Assert.That(wait.SpentForBlockedLoad(load, initial - 1), Is.True);
			Assert.That(wait.SpentForBlockedLoad(f.Item(FirstDraw), initial + 200), Is.False);
			Assert.That(wait.Ordered, Is.True);

			Mount(power, nameof(PowerManager.PowerProvided), initial + 200);
			f.Advance();
			Assert.That(f.Owner.HardFloorAllowsCrawlWant(load), Is.False);
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, load), Is.SameAs(plant));
			Assert.That(wait.Ordered, Is.False);
			Assert.That(Invoke(f.Owner, "PowerAllowsPick", f.Build, plant, load), Is.EqualTo(true));
			f.Issue(f.Build, Cheap);
			wait.NotePlantOrdered(load, power.PowerProvided);
			f.Advance();
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, load), Is.Null);
			Mount(power, nameof(PowerManager.PowerProvided), initial + 400);
			f.Advance();
			Assert.That(f.Owner.HardFloorAllowsCrawlWant(load), Is.True);
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, load), Is.Null);
			Assert.That(wait.Ordered, Is.True);
		}

		[Test]
		public void WithdrawnOrReplannedStepCannotCarryAStaleReceipt()
		{
			var f = new Fixture(0, 0, 500);
			var load = f.Item(FirstDraw);
			var edge = new CPos(4, 3);
			var wait = CrawlPowerWait.Publish(null, load, FirstDraw, 2, edge, null);
			wait.NotePlantOrdered(load, f.Owner.PlayerPower.PowerProvided);
			Assert.That(CrawlPowerWait.Publish(wait, null, FirstDraw, 2, edge, null), Is.Null);
			Assert.That(CrawlPowerWait.Publish(wait, load, null, 2, edge, null), Is.Null);
			Assert.That(CrawlPowerWait.Publish(wait, load, SecondDraw, 2, edge, null), Is.Null);
			Assert.That(CrawlPowerWait.Publish(wait, load, FirstDraw, 3, edge, null).Ordered, Is.False);
			Assert.That(CrawlPowerWait.Publish(wait, load, FirstDraw, 2, edge, new CPos(1, 2)).Ordered, Is.False);
			Assert.That(CrawlPowerWait.Publish(wait, f.Item(SecondDraw), SecondDraw, 2, edge, null).Ordered, Is.False);
		}

		[Test]
		public void WaitingConsumerReachesA5AndOnlyACommittedOrderSpendsIt()
		{
			var root = new DirectoryInfo(AppContext.BaseDirectory);
			while (root != null && !File.Exists(Path.Combine(root.FullName, "mod.config")))
				root = root.Parent;

			Assert.That(root, Is.Not.Null);
			const string queue = "OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.";
			var stages = File.ReadAllText(Path.Combine(root.FullName, queue + "Pipeline01Stages.cs"));
			var pipeline = File.ReadAllText(Path.Combine(root.FullName, queue + "Pipeline01.cs"));
			var planner = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs"));
			var admission = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlAdmissionGate.cs"));
			var update = planner.IndexOf("UpdateCrawlWant(crawlLink,", StringComparison.Ordinal);
			Assert.That(update, Is.GreaterThanOrEqualTo(0));
			Assert.That(planner.IndexOf("crawlPowerWait = CrawlPowerWait.Publish(", StringComparison.Ordinal), Is.GreaterThan(update));
			Assert.That(stages, Does.Contain("WaitingCrawlPower?.Load == pick)"));
			var commit = pipeline.IndexOf("if (!AdmitPlanned(bot, queue, item, pickStage, snapshot.DefenceThreatSeen, pickCandidate != null && pickCandidate != pickName))", StringComparison.Ordinal);
			Assert.That(commit, Is.GreaterThanOrEqualTo(0));
			Assert.That(pipeline.IndexOf("NotePlantOrdered(load, baseBuilder.PlayerPower.PowerProvided)", StringComparison.Ordinal), Is.GreaterThan(commit));
			Assert.That(admission, Does.Contain("crawlPowerWait = null;"));
		}

		[Test]
		public void EqualityAndExactFitStayOutsideTheGap()
		{
			var floor = (int)PowerArbiter.HardFloorTarget(1000, 1000, 0);
			var loaded = (int)PowerArbiter.HardFloorTarget(1040, 1000, 0);
			foreach (var supply in new[] { floor - 1, floor, loaded, loaded + 1 })
			{
				var f = new Fixture(supply, 1000, 500);
				f.Grant(true);
				Assert.That(f.Owner.HardFloorCrawlGap(f.Item(FirstDraw)), Is.False);
			}
		}
	}
}
