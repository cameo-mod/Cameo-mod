#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System.Collections.Generic;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	[NonParallelizable]
	public sealed class ScrinStargateProductionQueueTest
	{
		static T Info<T>(params (string Field, string Value)[] fields)
			where T : new()
		{
			var info = new T();
			foreach (var (field, value) in fields)
				FieldLoader.LoadFieldOrProperty(info, field, value);

			return info;
		}

		[Test]
		public void LosingTheOnlyOfferBeforeFirstTickEvictsItWithoutCharging()
		{
			const string air = "ScrinAircraft";
			const string capital = "ScrinCapitalAircraft";
			var game = new SuperweaponPlugLimitLifecycleTest.Fixture();
			var rules = game.World.Map.Rules;
			var ship = new ActorInfo("ship", Info<BuildableInfo>(("Queue", air), ("BuildAtProductionType", capital)),
				Info<ValuedInfo>(("Cost", "100")));
			var actors = new Dictionary<string, ActorInfo>(rules.Actors)
			{
				[ship.Name] = ship,
				["port"] = new("port", Info<ProductionInfo>(("Produces", air)),
					Info<ProductionInfo>(("Produces", capital), ("RequiresCondition", "stargate")),
					Info<ScrinStargateProductionQueueInfo>(("Type", air)))
			};

			typeof(Map).GetProperty(nameof(Map.Rules)).SetValue(game.World.Map, new Ruleset(actors,
				rules.Weapons, rules.Voices, rules.Notifications, rules.Music, rules.Playlists, null, null));
			var host = game.World.CreateActor(false, "port", new TypeDictionary { new OwnerInit(game.Player) });
			var queue = host.Trait<ScrinStargateProductionQueue>();
			queue.TechTree.Update();
			var cash = game.Resources.GetCashAndResources();
			Assert.That(cash, Is.GreaterThan(100));
			Assert.That(queue.CanBuild(ship), Is.False);

			// Without an admission snapshot the old and new sets of available products
			// are both empty, so the normal cancellation pass can skip this order.
			var token = host.GrantCondition("stargate");
			Assert.That(queue.CanBuild(ship), Is.True);
			host.ResolveOrder(Order.StartProduction(host, ship.Name, 1));
			var item = queue.CurrentItem();
			Assert.That(item, Is.Not.Null);
			Assert.That(item.TotalCost, Is.EqualTo(100));
			host.RevokeCondition(token);
			Assert.That(queue.CanBuild(ship), Is.False);

			// The engine calls the sound service even for a null cancellation cue.
			var sound = Game.Sound;
			try
			{
				Game.Sound ??= (Sound)RuntimeHelpers.GetUninitializedObject(typeof(Sound));
				((ITick)queue).Tick(host);
			}
			finally
			{
				Game.Sound = sound;
			}

			Assert.That(queue.CurrentItem(), Is.Null);
			Assert.That(queue.TryBindUnbuildableEviction(item, game.Player, 1, game.World.WorldTick), Is.True);
			Assert.That(game.Resources.GetCashAndResources(), Is.EqualTo(cash));
		}
	}
}
