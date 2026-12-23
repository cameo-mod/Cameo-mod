#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.GameRules;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Test.TestFixtures;
using OpenRA.Mods.Common.Traits;
using OpenRA.Network;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed partial class PowerHardFloorOwner05Test
	{
		const string Toggle = "power-fixture-on";
		const string PlayerName = "power-fixture-player";
		const string Cheap = "power-fixture-cheap";
		const string Locked = "power-fixture-locked";
		const string Expensive = "power-fixture-expensive";
		const string Mixed = "power-fixture-mixed";
		const string Worse = "power-fixture-worse";
		const string NetNegativePlant = "power-fixture-net-negative-plant";
		const string FirstDraw = "power-fixture-draw-40";
		const string SecondDraw = "power-fixture-draw-50";
		const string Refinery = "power-fixture-refinery";
		const string Yard = "power-fixture-yard";
		const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

		static void Mount<T>(T target, string name, object value)
		{
			var type = typeof(T);
			var field = type.GetField(name, Instance) ?? type.GetField($"<{name}>k__BackingField", Instance);
			Assert.That(field, Is.Not.Null, $"{type.Name}.{name}");
			field.SetValue(target, value);
		}

		static T Configure<T>(params (string Name, object Value)[] values) where T : new()
		{
			var info = new T();
			foreach (var (name, value) in values)
				Mount(info, name, value);
			return info;
		}

		static object Invoke<T>(T owner, string name, params object[] args)
		{
			var method = typeof(T).GetMethod(name, Instance);
			Assert.That(method, Is.Not.Null, $"{typeof(T).Name}.{name}");
			return method.Invoke(owner, args);
		}

		sealed class FloorAblation : IAblationProvider
		{
			public bool IsOff(Player owner, string id) => id == AblationIds.PowerTargetGuard;
		}

		sealed class Handoff : IBotExpansionTargetProvider
		{
			public readonly List<string> Markers = new();
			public int Offers { get; private set; }
			public CPos? ExpansionTarget => new CPos(3, 3);
			public CPos? RefineryClaimTarget => ExpansionTarget;
			public int ExpansionTargetClaimRadius => 3;
			public bool WantsRefineryAtExpansionTarget => true;
			public bool RefineryLawActive => true;
			public bool RefineryHandoffWanted(uint producerId) => producerId == 99;

			public uint RefineryHandoffYard(uint producerId, out CPos yardCell)
			{
				yardCell = ExpansionTarget.Value;
				return 99;
			}

			public void RefineryHandoffBlocked(uint producerId, string reason) => Markers.Add(reason);
			public void RefineryPickOffered() => Offers++;
		}

		sealed class Fixture
		{
			readonly Dictionary<string, ActorInfo> actors;
			readonly World world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			readonly Actor self;
			readonly PlayerResources resources;
			readonly PowerManager power;

			public readonly ProductionQueue Build;
			public readonly ProductionQueue Defence;
			public readonly BaseBuilderBotModuleCA Owner;
			public readonly RecordingBot Bot = new();
			public readonly Handoff Law;

			public Fixture(int supply, int demand, int bank, bool ablated = false, bool historicalLoss = false, bool handoff = false, bool missingLimits = false)
			{
				Log.AddChannel("debug", null);
				var dictionary = typeof(World).Assembly.GetType("OpenRA.TraitDictionary", throwOnError: true);
				Mount(world, "TraitDict", Activator.CreateInstance(dictionary));
				Mount(world, "frameEndActions", new Queue<Action<World>>());
				var worldActors = new SortedDictionary<uint, Actor>();
				Mount(world, "actors", worldActors);
				Mount(world, "ActorMap", DispatchProxy.Create<IActorMap, SuperweaponPlugLimitLifecycleTest.SpatialIndex>());
				Mount(world, "WorldTick", 200);
				var orders = (OrderManager)RuntimeHelpers.GetUninitializedObject(typeof(OrderManager));
				Mount(orders, "LobbyInfo", new Session());
				Mount(world, "OrderManager", orders);

				actors = new Dictionary<string, ActorInfo>(StringComparer.Ordinal)
				{
					[PlayerName] = new(PlayerName, new TechTreeInfo(), new PlayerResourcesInfo(), new DeveloperModeInfo(),
						new PowerManagerInfo(), new MapBuildRadiusInfo(), new BuildingInfluenceInfo(),
						Configure<ProductionQueueInfo>((nameof(ProductionQueueInfo.Type), "Building")),
						Configure<ProductionQueueInfo>((nameof(ProductionQueueInfo.Type), "Defense"))),
					[Cheap] = Offer(Cheap, "Building", 350, 200),
					[Locked] = Offer(Locked, "Building", 100, 400),
					[Expensive] = Offer(Expensive, "Building", 1200, 1000),
					[Mixed] = Offer(Mixed, "Defense", 250, 200, 100),
					[Worse] = Offer(Worse, "Defense", 100, 110, 100),
					[NetNegativePlant] = Offer(NetNegativePlant, "Building", 100, 75, 100),
					[FirstDraw] = Offer(FirstDraw, "Building", 100, 0, 40),
					[SecondDraw] = Offer(SecondDraw, "Defense", 100, 0, 50),
					[Refinery] = Offer(Refinery, "Building", 200, 0, 50, "Defense"),
					[Yard] = new(Yard, Configure<BuildingInfo>((nameof(BuildingInfo.Footprint), new Dictionary<CVec, FootprintCellType> { [new CVec(0, 0)] = FootprintCellType.Occupied }.ToFrozenDictionary())))
				};
				var map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
				Mount(map, "Grid", (MapGrid)RuntimeHelpers.GetUninitializedObject(typeof(MapGrid)));
				Mount(map, nameof(Map.MapSize), new Size(8, 8));
				typeof(Map).GetProperty(nameof(Map.Rules)).SetValue(map, new Ruleset(actors,
					new Dictionary<string, WeaponInfo>(), new Dictionary<string, SoundInfo>(),
					new Dictionary<string, SoundInfo>(), new Dictionary<string, MusicInfo>(),
					new Dictionary<string, PlaylistDefinition>(), null, null));
				Mount(world, "Map", map);

				var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
				Mount(player, "Playable", true);
				Mount(player, "IsBot", true);
				Mount(player, "Faction", new FactionInfo());
				Mount(player, "InternalName", "power-fixture");
				Mount(player, "World", world);
				Mount(world, "Players", new[] { player });

				var ctor = typeof(Actor).GetConstructor(Instance, null,
					new[] { typeof(World), typeof(string), typeof(TypeDictionary) }, null);
				Assert.That(ctor, Is.Not.Null, "Actor(World, string, TypeDictionary)");
				self = (Actor)ctor.Invoke(new object[] { world, PlayerName, new TypeDictionary { new OwnerInit(player) } });
				Mount(player, "PlayerActor", self);
				Mount(world, "WorldActor", self);
				Invoke(self, "Initialize", false);
				typeof(Actor).GetProperty(nameof(Actor.IsInWorld), Instance).SetValue(self, true);
				if (ablated)
					self.AddTrait(new FloorAblation());

				if (historicalLoss)
				{
					var yard = (Actor)ctor.Invoke(new object[]
					{
						world, Yard, new TypeDictionary { new OwnerInit(player), new LocationInit(new CPos(2, 2)) }
					});
					Invoke(yard, "Initialize", false);
					typeof(Actor).GetProperty(nameof(Actor.IsInWorld), Instance).SetValue(yard, true);
					worldActors.Add(yard.ActorID, yard);
				}

				Bot.Activate(player);

				Build = self.TraitsImplementing<ProductionQueue>().Single(q => q.Info.Type == "Building");
				Defence = self.TraitsImplementing<ProductionQueue>().Single(q => q.Info.Type == "Defense");
				foreach (var name in new[] { Cheap, Expensive, FirstDraw, NetNegativePlant })
					Build.PrerequisitesAvailable(name);
				Build.PrerequisitesUnavailable(Locked);
				Build.PrerequisitesAvailable(Refinery);
				foreach (var name in new[] { Mixed, Worse, SecondDraw, Refinery })
					Defence.PrerequisitesAvailable(name);

				resources = self.Trait<PlayerResources>();
				resources.Cash = bank;
				resources.Resources = 0;
				power = self.Trait<PowerManager>();
				Mount(power, nameof(PowerManager.PowerProvided), supply);
				Mount(power, nameof(PowerManager.PowerDrained), demand);

				Owner = new BaseBuilderBotModuleCA(self, Configure<BaseBuilderBotModuleCAInfo>(
					(nameof(BaseBuilderBotModuleCAInfo.BuildingLimits), missingLimits ? null : new Dictionary<string, int>().ToFrozenDictionary()),
					(nameof(BaseBuilderBotModuleCAInfo.PowerTargetGuard), true),
					(nameof(BaseBuilderBotModuleCAInfo.PowerTargetFactorPermille), 1000),
					(nameof(BaseBuilderBotModuleCAInfo.PowerTargetMargin), 0),
					(nameof(BaseBuilderBotModuleCAInfo.RefineryTypes), new[] { Refinery }.ToFrozenSet()),
					(nameof(BaseBuilderBotModuleCAInfo.ConstructionYardTypes), new[] { Yard }.ToFrozenSet()),
					(nameof(BaseBuilderBotModuleCAInfo.ExpYardP1RefineryEnabled), handoff),
					(nameof(BaseBuilderBotModuleCAInfo.SwitchCondition), new BooleanExpression(Toggle))));
				if (historicalLoss)
					Mount(Owner, "refineryEverOwned", true);
				if (handoff)
				{
					Law = new Handoff();
					Mount(Owner, "expansionTargetProviders", new IBotExpansionTargetProvider[] { Law });
				}
				Mount(Owner, "playerResources", resources);
				Mount(Owner, nameof(BaseBuilderBotModuleCA.PlayerPower), power);
				Mount(Owner, "powerTargetFactorPermille", 1000);
				Mount(Owner, "powerTargetMargin", 0);
				Mount(Owner, "powerAssessment", PowerArbiter.Assess(supply, demand, 1000, 0, supply, demand));
			}

			static ActorInfo Offer(string name, string queue, int cost, int supply, int demand = 0, string alternateQueue = null)
			{
				var traits = new List<TraitInfo>
				{
					Configure<BuildableInfo>((nameof(BuildableInfo.Queue), (alternateQueue == null ? new[] { queue } : new[] { queue, alternateQueue }).ToFrozenSet()),
						(nameof(BuildableInfo.BuildDuration), 60)),
					Configure<ValuedInfo>((nameof(ValuedInfo.Cost), cost))
				};
				if (supply > 0)
					traits.Add(Configure<PowerInfo>((nameof(PowerInfo.Amount), supply)));
				if (demand > 0)
					traits.Add(Configure<PowerInfo>((nameof(PowerInfo.Amount), -demand)));
				return new ActorInfo(name, traits.ToArray());
			}

			public ActorInfo Item(string name) => actors[name];

			public void Grant(bool on) => Invoke(Owner, "SwitchConditionChanged", self,
				new Dictionary<string, int>(StringComparer.Ordinal) { [Toggle] = on ? 1 : 0 });

			public void Advance(int elapsed = 1) => Mount(world, nameof(World.WorldTick), world.WorldTick + elapsed);

			public BaseBuilderQueueManagerCA BuildingManager()
			{
				var manager = new BaseBuilderQueueManagerCA(Owner, "Building", self.Owner, power, resources, null);
				Mount(manager, "playerBuildings", Array.Empty<Actor>());
				return manager;
			}

			public ActorInfo Plant(ProductionQueue queue) => (ActorInfo)Invoke(Owner, "HardFloorPlant", queue);
			public bool Allows(ProductionQueue queue, string item) => (bool)Invoke(Owner, "HardFloorAllows", queue, Item(item), true);
			public void Issue(ProductionQueue queue, string name) => Invoke(Owner, "HardFloorNoteOrder", queue, Item(name));

			static List<ProductionItem> Items(ProductionQueue queue)
			{
				var field = typeof(ProductionQueue).GetField("Queue", Instance);
				Assert.That(field, Is.Not.Null, "ProductionQueue.Queue");
				return (List<ProductionItem>)field.GetValue(queue);
			}

			public void Accept(ProductionQueue queue, string name, bool ready = false, bool paused = false)
			{
				var item = new ProductionItem(queue, name, 400, power, null);
				if (ready)
					typeof(ProductionItem).GetProperty(nameof(ProductionItem.Done), Instance).SetValue(item, true);
				if (paused)
					item.Pause(true);
				Items(queue).Add(item);
			}

			public void Empty(ProductionQueue queue) => Items(queue).Clear();
		}

		[Test]
		public void OpeningYardAtTargetOffersOnePlant()
		{
			var yardSupply = PowerArbiter.HardFloorMargin;
			var f = new Fixture(yardSupply, 0, 500);
			f.Grant(true);

			Assert.That(f.Plant(f.Build), Is.SameAs(f.Item(Cheap)));
			Assert.That(f.Allows(f.Build, Cheap), Is.True);
			f.Issue(f.Build, Cheap);
			Assert.That(f.Plant(f.Defence), Is.Null);
		}

		[Test]
		public void MidGameEqualityOffersPlantAndPreservesTheConsumerFloor()
		{
			var target = (int)PowerArbiter.HardFloorTarget(1000, 1000, 0);
			var f = new Fixture(target, 1000, 500);
			f.Grant(true);
			var plant = f.Item(Cheap);
			var refinery = f.Item(Refinery);
			Assert.That(f.Owner.HardFloorAllowsCrawlWant(plant), Is.True);
			Assert.That(f.Allows(f.Build, Cheap), Is.True);
			Assert.That(f.Allows(f.Build, Refinery), Is.False);
			Assert.That(Invoke(f.Owner, "PowerAllowsPick", f.Build, plant, refinery), Is.EqualTo(true));
			f.Issue(f.Build, Cheap);
			Assert.That(Invoke(f.Owner, "PowerAllowsPick", f.Defence, f.Item(Mixed), refinery), Is.EqualTo(false));
		}

		[Test]
		public void BlockedConsumerAboveTheBaselineTargetUsesItsRealDraw()
		{
			var target = (int)PowerArbiter.HardFloorTarget(1000, 1000, 0);
			var f = new Fixture(target + 1, 1000, 500);
			f.Grant(true);

			Assert.That(f.Plant(f.Build), Is.Null);
			Assert.That(f.Allows(f.Build, Refinery), Is.False);
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, f.Item(Refinery)), Is.SameAs(f.Item(Cheap)));
			Assert.That(Invoke(f.Owner, "PowerAllowsPick", f.Build, f.Item(Cheap), f.Item(Refinery)), Is.EqualTo(true));
			f.Accept(f.Build, Cheap);
			f.Advance();
			Assert.That(f.Allows(f.Defence, Refinery), Is.True);
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Defence, f.Item(Refinery)), Is.Null);
		}

		[Test]
		public void SuppliedRefineryNeedsNoExtraPlant()
		{
			var f = new Fixture(1260, 1000, 500);
			f.Grant(true);
			Assert.That(f.Allows(f.Build, Refinery), Is.True);
			Assert.That(f.Owner.HardFloorAllowsCrawlWant(f.Item(Refinery)), Is.True);
			Assert.That(Invoke(f.Owner, "PowerAllowsPick", f.Build, f.Item(Cheap), f.Item(Refinery)), Is.EqualTo(false));
		}

		[Test]
		public void MissingBuildingLimitsMeansNoLimit()
		{
			var f = new Fixture(1200, 1000, 500, missingLimits: true);
			Assert.That(f.Owner.TryGetBuildingLimit(Cheap, out var limit), Is.False);
			Assert.That(limit, Is.Zero);
		}

		[Test]
		public void OwnerFlagFlipRestoresTheLegacyCrawlCandidateVerdict()
		{
			var f = new Fixture(1050, 1000, 500);
			Assert.That(f.Owner.PowerAssessment.TargetSupply, Is.EqualTo(1000));
			Assert.That(f.Owner.PowerPlantFitsTarget(f.Item(Cheap)), Is.False);
			Assert.That(f.Plant(f.Build), Is.Null);
			f.Grant(true);
			Assert.That(f.Owner.PowerAssessment.TargetSupply, Is.EqualTo(1200));
			Assert.That(f.Owner.PowerPlantFitsTarget(f.Item(Cheap)), Is.True);
			Assert.That(f.Plant(f.Build), Is.SameAs(f.Item(Cheap)));

			// A condition flip need not wait for a new census tick.
			f.Grant(false);
			Assert.That(f.Owner.PowerAssessment.TargetSupply, Is.EqualTo(1000));
			Assert.That(f.Owner.PowerPlantFitsTarget(f.Item(Cheap)), Is.False);
			Assert.That(f.Plant(f.Build), Is.Null);
			f.Grant(true);
			Assert.That(f.Plant(f.Build), Is.SameAs(f.Item(Cheap)));
		}

		[Test]
		public void AblationKeepsTheLegacyVerdictWithTheConditionGranted()
		{
			var f = new Fixture(1050, 1000, 500, ablated: true);
			f.Grant(true);
			Assert.That(f.Owner.PowerTargetArmed, Is.False);
			Assert.That(f.Owner.PowerAssessment.TargetSupply, Is.EqualTo(1000));
			Assert.That(f.Owner.PowerPlantFitsTarget(f.Item(Cheap)), Is.False);
			Assert.That(f.Plant(f.Build), Is.Null);
		}

		[Test]
		public void LiveCensusFiltersLockedUnaffordableAndNonImprovingOffers()
		{
			var f = new Fixture(1000, 2000, 500);
			f.Grant(true);
			Assert.That(f.Build.CanBuild(f.Item(Locked)), Is.False);
			Assert.That(f.Build.CanBuild(f.Item(Expensive)), Is.True);
			Assert.That(f.Plant(f.Build), Is.SameAs(f.Item(Cheap)));
			Assert.That(f.Plant(f.Defence), Is.SameAs(f.Item(Mixed)));
			Assert.That(f.Allows(f.Defence, Mixed), Is.True);
			Assert.That(f.Allows(f.Defence, Worse), Is.False);
		}

		[Test]
		public void AcceptanceReplacesTheSameSweepDrainWithoutDoubleCounting()
		{
			var f = new Fixture(2470, 2000, 500);
			f.Grant(true);
			Assert.That(f.Allows(f.Build, FirstDraw), Is.True);
			Assert.That(f.Allows(f.Defence, SecondDraw), Is.True);
			f.Issue(f.Build, FirstDraw);
			Assert.That(f.Owner.PowerAssessment.ProjectedDemand, Is.EqualTo(2040));
			Assert.That(f.Allows(f.Defence, SecondDraw), Is.False);
			f.Accept(f.Build, FirstDraw, paused: true);
			f.Advance();
			Assert.That(f.Owner.PowerAssessment.ProjectedDemand, Is.EqualTo(2040));
			Assert.That(f.Allows(f.Defence, SecondDraw), Is.False);
			f.Empty(f.Build);
			f.Advance();
			Assert.That(f.Owner.PowerAssessment.ProjectedDemand, Is.EqualTo(2000));
			Assert.That(f.Allows(f.Defence, SecondDraw), Is.True);
		}

		[Test]
		public void InFlightPlantGivesNoCreditUntilAnEligibleQueueItemExists()
		{
			var f = new Fixture(1050, 1000, 500);
			f.Grant(true);
			Assert.That(f.Plant(f.Build), Is.SameAs(f.Item(Cheap)));
			f.Issue(f.Build, Cheap);
			Assert.That(f.Owner.PowerAssessment.ProjectedSupply, Is.EqualTo(1050));
			f.Accept(f.Build, Cheap, ready: true);
			f.Advance();
			Assert.That(f.Owner.PowerAssessment.ProjectedSupply, Is.EqualTo(1250));
			f.Empty(f.Build);
			f.Accept(f.Build, Cheap, paused: true);
			f.Advance();
			Assert.That(f.Owner.PowerAssessment.ProjectedSupply, Is.EqualTo(1050));
		}

		// Gap pin only. A passing result means the unreceived debit is still
		// absent at the next census. It cannot close the C2 receipt gap.
		[Test]
		[Category("PowerHardFloorGapPin")]
		public void MissingQueueReceiptLeavesTheCrossTickConsumerGapVisible()
		{
			var f = new Fixture(2470, 2000, 500);
			f.Grant(true);
			f.Issue(f.Build, FirstDraw);
			Assert.That(f.Allows(f.Defence, SecondDraw), Is.False);
			f.Advance();
			Assert.That(f.Build.AllQueued(), Is.Empty);
			Assert.That(f.Owner.PowerAssessment.ProjectedDemand, Is.EqualTo(2000),
				"no engine receipt proves the issued order arrived");
			Assert.That(f.Allows(f.Defence, SecondDraw), Is.True, "scoped implementation cannot retain cross-tick unknown demand");
		}

		[TestCase(349, true)]
		[TestCase(350, false)]
		public void LastRefineryTokenIsOnlyAvailableWithNoAffordablePlant(int bank, bool admitted)
		{
			var f = new Fixture(1000, 2000, bank, historicalLoss: true);
			f.Defence.PrerequisitesUnavailable(Mixed);
			f.Grant(true);
			if (admitted)
				Assert.That(f.Plant(f.Build), Is.Null);
			else
				Assert.That(f.Plant(f.Build), Is.SameAs(f.Item(Cheap)));
			Assert.That(f.Allows(f.Build, Refinery), Is.EqualTo(admitted));
			Assert.That(f.Allows(f.Defence, SecondDraw), Is.False);
		}

		[Test]
		public void LastRefineryTokenExpiresWithoutTreatingIssueAsAcceptance()
		{
			var f = new Fixture(1000, 2000, 349, historicalLoss: true);
			f.Defence.PrerequisitesUnavailable(Mixed);
			f.Grant(true);
			Assert.That(f.Allows(f.Build, Refinery), Is.True);
			f.Issue(f.Build, Refinery);
			f.Advance(71);
			Assert.That(f.Build.AllQueued(), Is.Empty);
			Assert.That(f.Allows(f.Build, Refinery), Is.False);
			f.Advance();
			Assert.That(f.Allows(f.Build, Refinery), Is.True);
			f.Issue(f.Build, Refinery);
			f.Accept(f.Build, Refinery, ready: true);
			f.Advance();
			Assert.That(f.Allows(f.Build, Refinery), Is.False, "the actual READY item replaces the soft token");
		}

		[Test]
		public void P1BlockedByFloorLeavesTheHandoffUntouchedAndThePowerOfferVisible()
		{
			var f = new Fixture(1000, 2000, 500, historicalLoss: true, handoff: true);
			f.Grant(true);
			var manager = f.BuildingManager();
			Assert.That(f.Owner.ExpYardP1RefineryArmed, Is.True);
			Assert.That(Invoke(manager, "ExpYardP1Refinery", f.Bot, f.Build), Is.EqualTo(false));
			Assert.That(f.Bot.QueuedOrders, Is.Empty);
			Assert.That(f.Law.Markers, Is.Empty);
			Assert.That(f.Law.Offers, Is.Zero);
			Assert.That(f.Law.RefineryHandoffWanted(99), Is.True);
			Assert.That(f.Plant(f.Build), Is.SameAs(f.Item(Cheap)));
			var starts = typeof(BaseBuilderQueueManagerCA).GetField("p1StartTick", Instance);
			Assert.That(starts, Is.Not.Null, "BaseBuilderQueueManagerCA.p1StartTick");
			Assert.That((Dictionary<uint, int>)starts.GetValue(manager), Is.Empty);
		}


		[TestCase(2600, false)]
		[TestCase(1000, true)]
		public void P1SuccessfulAdmissionPublishesExactlyOneHandoff(int supply, bool ablated)
		{
			var f = new Fixture(supply, 2000, 500, ablated: ablated, handoff: true);
			f.Grant(true);
			var manager = f.BuildingManager();
			Invoke(manager, "ExpYardP1Refinery", f.Bot, f.Build);
			Invoke(manager, "ExpYardP1Refinery", f.Bot, f.Build);

			Assert.That(f.Bot.QueuedOrders, Has.Count.EqualTo(1));
			Assert.That(f.Bot.LastOrder.OrderString, Is.EqualTo("StartProduction"));
			Assert.That(f.Bot.LastOrder.Subject, Is.SameAs(f.Build.Actor));
			Assert.That(f.Bot.LastOrder.TargetString, Is.EqualTo(Refinery));
			Assert.That(f.Law.Markers, Is.EqualTo(new[] { "picked_in_queue" }));
			Assert.That(f.Law.Offers, Is.EqualTo(1));
		}


		[TestCase(Cheap, true)]
		[TestCase(NetNegativePlant, true)]
		[TestCase(FirstDraw, false)]
		public void PreCancelPreservesQueuedGrossPowerAndLeavesPureDrainCancellable(string name, bool preserve)
		{
			var f = new Fixture(3000, 2000, 349, historicalLoss: true);
			f.Grant(true);
			f.Accept(f.Build, name, paused: true);
			var queued = f.Build.CurrentItem();
			Assert.That(queued.ActorInfo, Is.SameAs(f.Item(name)));
			Assert.That(Invoke(f.Owner, "HardFloorPreserveBeforeRefineryCancel", f.Build, queued.ActorInfo),
				Is.EqualTo(preserve));
			Assert.That(f.Build.CurrentItem(), Is.SameAs(queued), "the pre-cancel decision does not mutate the queue");
		}

		[Test]
		public void TwoRefineryCapableQueuesShareOneSameSweepR1Token()
		{
			var f = new Fixture(1000, 2000, 349, historicalLoss: true);
			f.Defence.PrerequisitesUnavailable(Mixed);
			f.Grant(true);
			Assert.That(f.Build, Is.Not.SameAs(f.Defence));
			Assert.That(f.Build.CanBuild(f.Item(Refinery)), Is.True);
			Assert.That(f.Defence.CanBuild(f.Item(Refinery)), Is.True);
			Assert.That(f.Allows(f.Build, Refinery), Is.True);
			Assert.That(f.Allows(f.Defence, Refinery), Is.True);

			f.Issue(f.Build, Refinery);
			Assert.That(f.Defence.AllQueued(), Is.Empty);
			Assert.That(f.Build.AllQueued(), Is.Empty, "issue alone is not queue acceptance");
			Assert.That(f.Allows(f.Defence, Refinery), Is.False, "the owner token covers both queues");

			f.Accept(f.Build, Refinery, ready: true);
			f.Advance();
			Assert.That(f.Allows(f.Defence, Refinery), Is.False, "the READY refinery replaces the soft token");
		}

	}
}
