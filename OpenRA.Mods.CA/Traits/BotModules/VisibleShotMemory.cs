#region Copyright & License Information
/* Copyright OpenRA Developers and Contributors. See COPYING. */
#endregion

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OpenRA.Effects;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules
{
	// An observation-only armament listener. It never writes shroud, cloak, actor orders or YAML.
	sealed class VisibleShotMemory : INotifyAttack, IEffect
	{
		const int PendingLimit = 256;
		const int WorkPerTick = 64;
		internal const int MaxAgeTicks = 1500;
		const int RevealObservationWindow = 2;

		internal readonly record struct Sighting(CPos Cell, int Tick);
		static readonly ConditionalWeakTable<World, VisibleShotMemory> ByWorld = new();
		readonly ConditionalWeakTable<Actor, object> attached = new();
		readonly ConditionalWeakTable<Actor, Dictionary<Player, Sighting>> seen = new();
		readonly Dictionary<Actor, int> queued = new();
		readonly Queue<Actor> pending = new();
		readonly INotifyAttack[] callback;

		VisibleShotMemory(World world)
		{
			callback = [this];
			foreach (var pair in world.ActorsWithTrait<Armament>())
				Attach(pair.Actor);

			world.ActorAdded += Attach;
			world.AddFrameEndTask(w => w.Add(this));
		}

		internal static VisibleShotMemory AtLoad(World world) => ByWorld.GetValue(world, static w => new VisibleShotMemory(w));

		void Attach(Actor actor)
		{
			if (!actor.Info.HasTraitInfo<ArmamentInfo>() || attached.TryGetValue(actor, out _))
				return;

			attached.Add(actor, this);
			foreach (var armament in actor.TraitsImplementing<Armament>())
				armament.AddNotifyAttacks(actor, callback);
		}

		void INotifyAttack.Attacking(Actor shooter, in Target target, Armament armament, Barrel barrel)
		{
			if (queued.Count >= PendingLimit || !queued.TryAdd(shooter, shooter.World.WorldTick))
				return;

			pending.Enqueue(shooter);
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament armament, Barrel barrel) { }

		void IEffect.Tick(World world)
		{
			var now = world.WorldTick;
			var budget = Math.Min(WorkPerTick, pending.Count);
			while (budget-- > 0)
			{
				var shooter = pending.Dequeue();
				var fired = queued[shooter];
				if (now <= fired)
				{
					pending.Enqueue(shooter);
					continue;
				}

				queued.Remove(shooter);
				if (now - fired > RevealObservationWindow)
					continue;

				foreach (var viewer in world.Players)
				{
					if (!viewer.IsBot || !shooter.CanBeViewedByPlayer(viewer) || !shooter.IsInWorld || shooter.IsDead
						|| viewer.RelationshipWith(shooter.Owner) != PlayerRelationship.Enemy || shooter.OccupiesSpace == null)
						continue;

					seen.GetValue(shooter, static _ => new Dictionary<Player, Sighting>())[viewer] =
						new Sighting(shooter.Location, fired);
				}
			}
		}

		internal Sighting? Read(Player viewer, Actor shooter, int now) =>
			shooter != null && seen.TryGetValue(shooter, out var viewers) && viewers.TryGetValue(viewer, out var last)
				&& now - last.Tick <= MaxAgeTicks ? last : null;

		IEnumerable<IRenderable> IEffect.Render(WorldRenderer renderer) => SpriteRenderable.None;
	}
}
