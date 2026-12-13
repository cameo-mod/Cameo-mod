#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System.Collections.Generic;
using OpenRA.Graphics;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	[TraitLocation(SystemActors.Player)]
	[Desc("SHARED-INDEX-01 (BOT-WORLD-MODEL-01 step 2): the one own-asset index of a bot player. Own actors by class (buildings, yards, refineries, power,",
		"production, defences, harvesters, MCVs, combat units; SHARED-INDEX-02: every unit, aircraft, repairable units, capturers, units stowed out of the world), kept",
		"from the world's add and remove events, so the modules stop walking the world for them.")]
	public class BotOwnAssetIndexInfo : ConditionalTraitInfo
	{
		[Desc("SHARED-INDEX-01 switch: off = the index is never hooked and every reader keeps its own scan.")]
		public readonly bool OwnAssetIndex01 = false;

		[Desc("Entries the stale check visits per bot tick (a perf budget, not a behaviour value).")]
		public readonly int StaleCheckEntriesPerTick = 32;

		public override object Create(ActorInitializer init) { return new BotOwnAssetIndex(init.Self, this); }
	}

	/// <summary>
	/// The trait side of <see cref="OwnAssetIndexCore{TItem}"/>. One world walk at load (the seed), then the world's add and remove events. An owner change needs no path
	/// of its own: the engine removes a captured actor from the world, sets the owner and adds it back (Actor.ChangeOwnerSync), so the loser's index gets the remove and
	/// the winner's gets the add. The class of an actor comes from its ActorInfo alone and is cached per type.
	/// The stale check is the safety net for a missed remove: a few entries per bot tick, dropped when dead, out of the world or no longer ours. It never walks the
	/// world, so it cannot find an actor whose ADD was missed; no such path is known (every in-world actor goes through World.Add).
	/// Unsynced, like every bot module: read and written only from the world's actor events and the bot tick, in actor-id order.
	/// </summary>
	public sealed class BotOwnAssetIndex : ConditionalTrait<BotOwnAssetIndexInfo>, IBotOwnAssets, IBotTick, IWorldLoaded, INotifyActorDisposing
	{
		readonly World world;
		readonly OpenRA.Player player;
		readonly OwnAssetIndexCore<Actor> core = new();
		readonly Dictionary<ActorInfo, OwnAssetClass> classByInfo = new();
		static readonly IReadOnlyList<Actor> Empty = System.Array.Empty<Actor>();

		readonly List<uint> stale = new();
		bool hooked;
		bool seeded;
		int staleSlot;
		int stalePos;

		public BotOwnAssetIndex(Actor self, BotOwnAssetIndexInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
		}

		public bool Armed => seeded && !IsTraitDisabled;

		public int Version => core.Version;

		public int VersionOf(OwnAssetClass classes) => core.VersionOf(classes);

		public IReadOnlyList<Actor> Of(OwnAssetClass single) => core.Of(single);

		public int CountOf(OwnAssetClass single) => core.CountOf(single);

		// Seeded at load, once, and only for a bot player with the switch on: every other player (and every other game mode) pays nothing.
		void IWorldLoaded.WorldLoaded(World w, WorldRenderer wr)
		{
			// A bot whose condition leaves the trait disabled at load (the classic bot) has no reader either, so it is not hooked.
			if (!Info.OwnAssetIndex01 || !player.IsBot || IsTraitDisabled)
				return;

#if CAMEO_DEV_LOGGING
			var loadStart = LoadCacheSpanDev.Begin();
#endif
			hooked = true;
			world.ActorAdded += Added;
			world.ActorRemoved += Removed;

			// The one world walk: the owner test, then the type's cached class.
			foreach (var a in world.Actors)
				if (a.Owner == player && a.IsInWorld && !a.IsDead)
					core.Add(a.ActorID, ClassOf(a.Info), a);

			// SHARED-INDEX-02 slice 1b: the own units that start out of the world (a transport's initial cargo) are Stowed. One trait walk, at load only.
			foreach (var a in world.ActorsHavingTrait<IPositionable>())
				if (!a.IsInWorld && StowOnRemove(a.IsDead, a.WillDispose, a.Owner == player, ClassOf(a.Info)))
					core.Add(a.ActorID, OwnAssetClass.Stowed, a);

			seeded = true;
#if CAMEO_DEV_LOGGING
			LoadCacheSpanDev.End(w, "own_asset_index", loadStart);
#endif
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			if (!hooked)
				return;

			hooked = false;
			world.ActorAdded -= Added;
			world.ActorRemoved -= Removed;
		}

		// An own actor is filed under its classes; that also takes a Stowed entry back out (Add replaces). An actor that is not ours is dropped: a unit stowed
		// under us that comes back out under another owner leaves our Stowed list here.
		void Added(Actor a)
		{
			if (!seeded)
				return;

			if (a.Owner == player)
				core.Add(a.ActorID, ClassOf(a.Info), a);
			else
				core.Remove(a.ActorID);
		}

		// An actor the index never held (an enemy, a neutral, a projectile's dummy) costs one dictionary miss. SHARED-INDEX-02 slice 1b: an own live unit that
		// leaves the world without being disposed (it enters a transport, a garrison, a hangar) is filed under Stowed alone. Dispose is known here because the engine
		// sets WillDispose before its frame-end World.Remove; a kill is known by IsDead.
		void Removed(Actor a)
		{
			if (!seeded)
				return;

			if (StowOnRemove(a.IsDead, a.WillDispose, a.Owner == player, ClassOf(a.Info)))
				core.Add(a.ActorID, OwnAssetClass.Stowed, a);
			else
				core.Remove(a.ActorID);
		}

		/// <summary>SHARED-INDEX-02 slice 1b: a removed actor is stowed when it is alive, not being disposed, ours, and a unit.</summary>
		public static bool StowOnRemove(bool dead, bool willDispose, bool own, OwnAssetClass classes)
		{
			return !dead && !willDispose && own && (classes & OwnAssetClass.Unit) != 0;
		}

		/// <summary>SHARED-INDEX-02 slice 1b: a Stowed entry is dropped when its unit died or is being disposed (a passenger killed or disposed inside its transport gets
		/// no world event), changed owner while out of the world, or is back in the world without an add event.</summary>
		public static bool StowedStale(bool dead, bool willDispose, bool own, bool inWorld)
		{
			return dead || willDispose || !own || inWorld;
		}

		void IBotTick.BotTick(IBot bot)
		{
			if (!seeded)
				return;

			// SHARED-INDEX-02 slice 1b: the Stowed list is checked whole every tick (it is small: the units in transports), so a dead or re-owned passenger leaves
			// it within one bot tick. A reader that runs before this tick in the same frame still skips IsDead entries itself.
			stale.Clear();
			foreach (var a in core.Of(OwnAssetClass.Stowed))
				if (StowedStale(a.IsDead, a.WillDispose, a.Owner == player, a.IsInWorld))
					stale.Add(a.ActorID);

			// Stale check: walk the other class lists by position, a bounded number of entries per tick. A removal moves later entries one place down, so the ids are
			// collected first and removed after the walk; an entry skipped by that shift is visited on the next round. The Stowed slot is skipped: its entries are
			// out of the world by definition and are checked above.
			var budget = Info.StaleCheckEntriesPerTick;
			for (var hops = 0; budget > 0 && hops <= OwnAssetIndexCore<Actor>.ClassCount; hops++)
			{
				var list = (OwnAssetClass)(1 << staleSlot) == OwnAssetClass.Stowed ? Empty : core.Of((OwnAssetClass)(1 << staleSlot));
				for (; stalePos < list.Count && budget > 0; stalePos++, budget--)
				{
					var a = list[stalePos];
					if (a.IsDead || !a.IsInWorld || a.Owner != player)
						stale.Add(a.ActorID);
				}

				if (stalePos < list.Count)
					break;

				stalePos = 0;
				staleSlot = (staleSlot + 1) % OwnAssetIndexCore<Actor>.ClassCount;
			}

			foreach (var id in stale)
				core.Remove(id);
		}

		/// <summary>The classes of an actor type. Static per ActorInfo (no condition state is read), so it is computed once per type.</summary>
		OwnAssetClass ClassOf(ActorInfo info)
		{
			if (classByInfo.TryGetValue(info, out var known))
				return known;

			var classes = Classify(info, world.Map.Rules);
			classByInfo[info] = classes;
			return classes;
		}

		/// <summary>
		/// For the classes both share (Building, ConstructionYard, Refinery, Production, Harvester, Mcv, Combat) these are the tests the fog memory uses for a seen enemy
		/// (BotFogMemory.Classify, IsMcvType). Defence here is the static part only (an armed building); the fog memory also counts target types, which are not static.
		/// </summary>
		public static OwnAssetClass Classify(ActorInfo info, Ruleset rules)
		{
			var classes = OwnAssetClass.None;
			var building = info.HasTraitInfo<BuildingInfo>();
			var hasAttack = info.HasTraitInfo<AttackBaseInfo>();
			var harvester = info.HasTraitInfo<HarvesterInfo>();
			if (building)
			{
				classes |= OwnAssetClass.Building;
				if (info.HasTraitInfo<BaseBuildingInfo>())
					classes |= OwnAssetClass.ConstructionYard;

				if (info.HasTraitInfo<RefineryInfo>())
					classes |= OwnAssetClass.Refinery;

				if (info.HasTraitInfo<ProductionInfo>())
					classes |= OwnAssetClass.Production;

				if (hasAttack)
					classes |= OwnAssetClass.Defence;

				foreach (var p in info.TraitInfos<PowerInfo>())
				{
					if (p.Amount > 0)
					{
						classes |= OwnAssetClass.Power;
						break;
					}
				}
			}
			else
			{
				if (hasAttack && !harvester)
					classes |= OwnAssetClass.Combat;

				var transforms = info.TraitInfoOrDefault<TransformsInfo>();
				if (transforms?.IntoActor != null && rules.Actors.TryGetValue(transforms.IntoActor, out var into) && into.HasTraitInfo<BaseBuildingInfo>())
					classes |= OwnAssetClass.Mcv;
			}

			if (harvester)
				classes |= OwnAssetClass.Harvester;

			// SHARED-INDEX-02 slice 1 (Fable plan review f206c827 point 3): the own units by role, armed or not. Static per type like the rest. Unit is tested on the
			// info, so it holds exactly the actors whose runtime traits make ActorsHavingTrait<IPositionable> yield them (every IPositionable trait has an IPositionableInfo).
			if (info.HasTraitInfo<IPositionableInfo>())
				classes |= OwnAssetClass.Unit;

			if (info.HasTraitInfo<AircraftInfo>())
				classes |= OwnAssetClass.Aircraft;

			if (info.HasTraitInfo<RepairableInfo>())
				classes |= OwnAssetClass.Repairable;

			if (info.HasTraitInfo<CapturesInfo>())
				classes |= OwnAssetClass.Capturer;

			return classes;
		}
	}
}
