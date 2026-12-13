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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using Category = OpenRA.Mods.CA.Traits.QueueCategoryCA.Category;
using Facts = OpenRA.Mods.CA.Traits.QueueCategoryCA.BuildableFacts;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>QUEUE-CAT-01 (TEMPLATE-ROLES item 2): the queue categories derived from the buildables that list each queue. Pure facts; the engine adapter is source-pinned.</summary>
	[TestFixture]
	public sealed class QueueCategoryCATest
	{
		static readonly string[] LiteralUnit = { "VehicleSQ", "InfantrySQ", "AircraftSQ", "ShipSQ", "VehicleMQ", "InfantryMQ", "AircraftMQ", "ShipMQ" };
		static readonly string[] LiteralFloor = { "Infantry", "RAInfantry", "SCZergInfantry" };
		static readonly string[] LiteralAir = { "Aircraft", "RAAircraft" };
		static readonly string[] LiteralUpgrade = { "Promotions", "Upgrades", "Research", "Addons" };

		static readonly Facts Vehicle = new(true, false, false, false);
		static readonly Facts Foot = new(true, false, false, true);
		static readonly Facts Plane = new(false, true, false, false);
		static readonly Facts Wall = new(false, false, true, false);
		static readonly Facts Lab = new(false, false, false, false);

		[Test]
		public void EachBuildableResolvesToOneCategory()
		{
			Assert.That(QueueCategoryCA.CategoryOf(Vehicle), Is.EqualTo(Category.Unit));
			Assert.That(QueueCategoryCA.CategoryOf(Foot), Is.EqualTo(Category.Infantry));
			Assert.That(QueueCategoryCA.CategoryOf(Plane), Is.EqualTo(Category.Aircraft));
			Assert.That(QueueCategoryCA.CategoryOf(Wall), Is.EqualTo(Category.Building));
			Assert.That(QueueCategoryCA.CategoryOf(Lab), Is.EqualTo(Category.Upgrade));
		}

		// Addendum (Orchestrator, 12-13): infantry = Mobile + SharesCell + no AircraftInfo. The fakeaircraft and jumpjet locomotors also set SharesCell (world.yaml :436, :607).
		// LOG: a fakeaircraft-locomotor actor with no AircraftInfo resolves to Infantry; the same locomotor with AircraftInfo resolves to Aircraft.
		[Test]
		public void AFakeAircraftLocomotorActorResolvesToInfantryUnlessItHasAircraftInfo()
		{
			Assert.That(QueueCategoryCA.CategoryOf(new Facts(true, false, false, true)), Is.EqualTo(Category.Infantry), "fakeaircraft locomotor, no AircraftInfo");
			Assert.That(QueueCategoryCA.CategoryOf(new Facts(true, true, false, true)), Is.EqualTo(Category.Aircraft), "fakeaircraft locomotor with AircraftInfo");
		}

		[Test]
		public void ADummyFactionsNewQueueNamesArePickedUp()
		{
			var memberships = new (string Queue, Facts Facts)[]
			{
				("DummyForge", Foot), ("DummyForge", Foot),
				("DummyFoundry", Vehicle),
				("DummyPad", Plane),
				("DummyLab", Lab),
				("DummyWallQueue", Wall),
			};
			var sets = QueueCategoryCA.Derive(memberships, LiteralUnit, LiteralFloor, LiteralAir, LiteralUpgrade);
			Assert.That(sets.IdleQueueFloorQueues, Is.EqualTo(new[] { "DummyForge" }));
			Assert.That(sets.UnitMixAircraftQueues, Is.EqualTo(new[] { "DummyPad" }));
			Assert.That(sets.UpgradeServiceQueues, Is.EqualTo(new[] { "DummyLab" }));
			Assert.That(sets.UnitQueues, Is.EquivalentTo(new[] { "DummyForge", "DummyFoundry", "DummyPad" }), "building-only queues are in no set");
		}

		[Test]
		public void TheLiteralOrderIsKeptAndNewQueuesFollowIt()
		{
			var memberships = new (string Queue, Facts Facts)[]
			{
				("InfantrySQ", Foot), ("VehicleSQ", Vehicle), ("ZNewQ", Vehicle), ("ShipSQ", Vehicle),
			};
			var sets = QueueCategoryCA.Derive(memberships, LiteralUnit, LiteralFloor, LiteralAir, LiteralUpgrade);
			Assert.That(sets.UnitQueues, Is.EqualTo(new[] { "VehicleSQ", "InfantrySQ", "ShipSQ", "ZNewQ" }));
		}

		[Test]
		public void AMixedQueueTakesItsMajorityAndATieGoesToUnit()
		{
			var classes = QueueCategoryCA.ClassifyQueues(new (string Queue, Facts Facts)[]
			{
				("MixQ", Foot), ("MixQ", Foot), ("MixQ", Vehicle),
				("TieQ", Vehicle), ("TieQ", Foot),
			});
			Assert.That(classes["MixQ"], Is.EqualTo(Category.Infantry));
			Assert.That(classes["TieQ"], Is.EqualTo(Category.Unit));
		}

		[Test]
		public void TheSwitchRowIsReadAndOffByDefault()
		{
			var unitBuilder = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs")).Replace("\r\n", "\n");
			Assert.That(unitBuilder, Does.Contain("public readonly bool DerivedQueues = false;"));
			Assert.That(unitBuilder, Does.Contain("bool DerivedQueuesOn => Info.DerivedQueues && !ablateDerivedQueues.Off(player, AblationIds.DerivedQueues);"));
			Assert.That(unitBuilder, Does.Contain("derivedQueues = QueueCategoryCA.Derive(QueueMemberships(rules), Info.UnitQueues, Info.IdleQueueFloorQueues, Info.UnitMixAircraftQueues, Info.UpgradeServiceQueues);"));
			var ablation = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.DerivedQueues.cs"));
			Assert.That(ablation, Does.Contain("public const string DerivedQueues = \"derived_queues\";"));
		}

		[Test]
		public void ATiedQueueIsFlaggedAndAMajorityIsNot()
		{
			var summaries = QueueCategoryCA.Describe(new (string Queue, Facts Facts)[]
			{
				("MixQ", Foot), ("MixQ", Foot), ("MixQ", Vehicle),
				("TieQ", Vehicle), ("TieQ", Foot),
			});
			Assert.That(summaries["TieQ"].Tied, Is.True);
			Assert.That(summaries["TieQ"].Category, Is.EqualTo(Category.Unit));
			Assert.That(summaries["MixQ"].Tied, Is.False);
			Assert.That(summaries["MixQ"].Buildables, Is.EqualTo(3));
		}

		[Test]
		public void TheLogLinesNameEachQueueAndMarkTheTie()
		{
			var lines = QueueMembershipsCA.FormatLines(QueueCategoryCA.Describe(new (string Queue, Facts Facts)[]
			{
				("TieQ", Vehicle), ("TieQ", Foot), ("MixQ", Foot),
			}));
			Assert.That(lines[0], Does.StartWith("queue MixQ category Infantry buildables 1"));
			Assert.That(lines[1], Does.StartWith("queue TieQ category Unit buildables 2 TIE"));
			Assert.That(lines[1], Does.Contain("resolved to Unit by tie order"));
		}

		[Test]
		public void TheQueueLogIsWrittenOnlyAfterTheBotRoleLogGate()
		{
			var roles = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/BotUnitRoles.cs")).Replace("\r\n", "\n");
			var gate = roles.IndexOf("if (!BotRoleLog.Enabled)", StringComparison.Ordinal);
			Assert.That(gate, Is.GreaterThan(0));
			Assert.That(roles.IndexOf("QueueMembershipsCA.LogLines(self.World.Map.Rules)", StringComparison.Ordinal), Is.GreaterThan(gate));
		}

		// F1 (Sonnet review of d64b85c2): the adapter resolves the locomotor by name, not through MobileInfo's locomotor object, which is assigned only in MobileInfo.RulesetLoaded and can still be unset when this derivation runs.
		// Load order matters: the Player actor's RulesetLoaded runs inside the same ruleset actor loop. No unit fixture reaches this path (tests feed BuildableFacts directly), so this source pin is the guard; the DEV bot-roles.log queue lines are the runtime check.
		[Test]
		public void TheAdapterResolvesTheLocomotorByNameNotThroughMobileInfo()
		{
			var adapter = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/BotModuleLogic/QueueMembershipsCA.cs")).Replace("\r\n", "\n");
			Assert.That(adapter, Does.Not.Contain(".LocomotorInfo"));
			Assert.That(adapter, Does.Contain("rules.Actors[SystemActors.World].TraitInfos<LocomotorInfo>()"));
			Assert.That(adapter, Does.Contain("mobile?.Locomotor != null && sharesCell.TryGetValue(mobile.Locomotor, out var shares) && shares"));
		}
	}
}
