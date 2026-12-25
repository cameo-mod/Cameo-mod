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
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// Assigned by the repair facility template, including pads without reverse client references.
	public sealed class BotRepairDepotInfo : TraitInfo<BotRepairDepot> { }
	public sealed class BotRepairDepot { }

	// The production queue has no order ID. Correlate a new item with the oldest issued
	// receipt on the exact queue and name. Never let a standing queue entry consume two receipts.
	public sealed class BuildingStartLedger
	{
		sealed class Entry
		{
			public object Order;
			public object Queue;
			public string Name;
			public int Since;
			public bool Issued;
			public RefineryAnchorClaim? FirstService;
			public bool Outer;
		}

		readonly List<Entry> pending = [];
		HashSet<object> previous = new(ReferenceEqualityComparer.Instance);
		HashSet<object> current = new(ReferenceEqualityComparer.Instance);
		readonly Dictionary<string, int> counts = [];
		readonly HashSet<string> queued = [];
		readonly Dictionary<string, int> outstanding = [];
		int outerPending;
		readonly Dictionary<object, RefineryAnchorClaim> firstService = new(ReferenceEqualityComparer.Instance);

		public static bool IsDepot(bool template, bool repairsUnits, bool groundClient, bool producer, bool armed) =>
			!producer && !armed && (template || (repairsUnits && groundClient));

		public static bool BelowLimit(int count, int limit) => count < limit;

		public static string Pool(string name, bool depot) => depot ? "@repair-depot" : name;

		public void Reserve(object order, object queue, string name, int tick, RefineryAnchorClaim? claim = null, bool outer = false)
		{
			pending.Add(new Entry { Order = order, Queue = queue, Name = name, Since = tick, FirstService = claim, Outer = outer });
			outstanding[name] = outstanding.GetValueOrDefault(name) + 1;
			if (outer)
				outerPending++;
		}

		void Remove(int index)
		{
			outstanding[pending[index].Name]--;
			if (pending[index].Outer)
				outerPending--;

			pending.RemoveAt(index);
		}

		public void Deferred(object order, int tick)
		{
			foreach (var e in pending)
				if (ReferenceEquals(e.Order, order) && !e.Issued)
					e.Since = tick;
		}

		public void Resolve(object order, bool issued, int tick)
		{
			for (var i = 0; i < pending.Count; i++)
			{
				var e = pending[i];
				if (!ReferenceEquals(order, e.Order))
					continue;

				if (!issued)
					Remove(i);
				else
				{
					e.Issued = true;
					e.Since = tick;
				}

				return;
			}
		}

		public void Begin()
		{
			counts.Clear();
			queued.Clear();
			(previous, current) = (current, previous);
			current.Clear();
		}

		public void Count(string name) => counts[name] = counts.GetValueOrDefault(name) + 1;

		public void Visible(object queue, object item, string name, bool trackQueued = false)
		{
			if (!current.Add(item))
				return;

			Count(name);
			if (trackQueued)
				queued.Add(name);

			if (previous.Contains(item))
				return;

			for (var i = 0; i < pending.Count; i++)
			{
				var e = pending[i];
				if (e.Issued && ReferenceEquals(queue, e.Queue) && name == e.Name)
				{
					if (e.FirstService is { } claim)
						firstService.Add(item, claim);

					Remove(i);
					return;
				}
			}
		}

		public RefineryAnchorClaim? FirstServiceFor(object item) => firstService.TryGetValue(item, out var claim) ? claim : null;

		public bool FirstServiceHeld(IBotExpansionTargetProvider law, RefineryAnchorClaim wanted)
		{
			foreach (var entry in pending)
				if (entry.FirstService is { } held && law.FirstServiceSameField(held, wanted))
					return true;

			foreach (var claim in firstService.Values)
				if (law.FirstServiceSameField(claim, wanted))
					return true;

			return false;
		}

		public bool HasQueuedFirstService(Func<RefineryAnchorClaim, bool> eligible)
		{
			foreach (var claim in firstService.Values)
				if (eligible(claim))
					return true;

			return false;
		}

		public void BindFirstService(object item, RefineryAnchorClaim claim) => firstService[item] = claim;

		public void ForgetFirstService(object item) => firstService.Remove(item);

		readonly List<object> lostFirstService = [];

		public void Finish(int tick, int grace, Func<object, bool> alive)
		{
			lostFirstService.Clear();
			foreach (var item in firstService.Keys)
				if (!current.Contains(item))
					lostFirstService.Add(item);

			foreach (var lost in lostFirstService)
				firstService.Remove(lost);

			lostFirstService.Clear();
			for (var i = pending.Count - 1; i >= 0; i--)
				if (!alive(pending[i].Queue) || (long)tick - pending[i].Since > grace)
					Remove(i);
		}

		public int Total(string name) => counts.GetValueOrDefault(name) + outstanding.GetValueOrDefault(name);

		public bool PendingOrQueued(string name) => queued.Contains(name) || outstanding.GetValueOrDefault(name) > 0;

		/// <summary>A start is issued and not yet seen in its queue.</summary>
		public bool OnItsWay(string name) => outstanding.GetValueOrDefault(name) > 0;

		/// <summary>Such a start was ordered by another module of this bot.</summary>
		public bool OuterOnItsWay => outerPending > 0;

		public IEnumerable<string> PendingNames()
		{
			foreach (var name in queued)
				yield return name;

			foreach (var (name, count) in outstanding)
				if (count > 0 && !queued.Contains(name))
					yield return name;
		}
	}

	public partial class BaseBuilderBotModuleCA
	{
		sealed class StartObserver : IBotOrderDisposition
		{
			readonly BaseBuilderBotModuleCA owner;
			readonly IBotOrderDisposition storage;

			public StartObserver(BaseBuilderBotModuleCA owner, IBotOrderDisposition storage)
			{
				this.owner = owner;
				this.storage = storage;
			}

			void IBotOrderDisposition.OrderDisposition(Order order, BotOrderOutcome outcome)
			{
				if (outcome == BotOrderOutcome.Deferred)
					owner.startLedger.Deferred(order, owner.world.WorldTick);
				else if (outcome == BotOrderOutcome.RefusedLocally || outcome == BotOrderOutcome.IssuedToWorld)
					owner.startLedger.Resolve(order, outcome == BotOrderOutcome.IssuedToWorld, owner.world.WorldTick);

				storage?.OrderDisposition(order, outcome);
			}
		}

		readonly BuildingStartLedger startLedger = new();
		readonly Dictionary<string, int> startLimits = [];
		int startCensusTick = -1;

		readonly FrozenSet<string> repairDepots;
		static readonly ConditionalWeakTable<Ruleset, FrozenSet<string>> RepairDepotsByRules = new();

		internal bool IsRepairDepot(ActorInfo info) => repairDepots.Contains(info.Name);

		// Rule data only, so it is the same on every client (RepairPadService uses it too).
		internal static FrozenSet<string> RepairDepotsAtLoad(Ruleset rules) =>
			RepairDepotsByRules.GetValue(rules, static r =>
			{
				var ground = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				foreach (var info in r.Actors.Values)
				{
					if (!info.HasTraitInfo<MobileInfo>() || info.HasTraitInfo<AircraftInfo>())
						continue;

					var types = info.GetAllTargetTypes();
					if (!types.Contains("Vehicle") || !types.Contains("Ground") || types.Contains("Ship"))
						continue;

					foreach (var repair in info.TraitInfos<RepairableInfo>())
						ground.UnionWith(repair.RepairActors);
					foreach (var near in info.TraitInfos<RepairableNearInfo>())
						ground.UnionWith(near.RepairActors);
				}

				// Armed support and defence sites can also be named by ground clients.
				var sites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				foreach (var info in r.Actors.Values)
					if (info.HasTraitInfo<BuildingInfo>() && BuildingStartLedger.IsDepot(
						info.HasTraitInfo<BotRepairDepotInfo>(), info.HasTraitInfo<RepairsUnitsInfo>(),
						ground.Contains(info.Name), info.HasTraitInfo<ProductionInfo>(), info.HasTraitInfo<ArmamentInfo>()))
						sites.Add(info.Name);

				return sites.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
			});

		string StartKey(ActorInfo info) => BuildingStartLedger.Pool(info.Name, IsRepairDepot(info));

		bool OwnedProducer(object value)
		{
			var actor = ((ProductionQueue)value).Actor;
			return actor.IsInWorld && !actor.Disposed && !actor.IsDead && actor.Owner == player;
		}

		// Once per player tick with a pick, shared by every queue manager. The census
		// retires visible cancellations and replaces the queue count with the live actor at birth.
		void RefreshStarts()
		{
			if (startCensusTick == world.WorldTick)
				return;

			startCensusTick = world.WorldTick;
			startLimits.Clear();
			startLedger.Begin();
			var trackDedicatedAa = AaNeedSeenArmed;
			foreach (var actor in world.ActorsHavingTrait<Building>())
				if (actor.Owner == player && actor.IsInWorld && !actor.IsDead)
				{
					if (trackDedicatedAa)
						AaNeedSeenPrice(actor.Info);
					startLedger.Count(StartKey(actor.Info));
				}

			foreach (var pair in world.ActorsWithTrait<ProductionQueue>())
				if (OwnedProducer(pair.Trait))
					foreach (var entry in pair.Trait.AllQueued())
					{
						if (trackDedicatedAa)
							AaNeedSeenPrice(entry.ActorInfo);
						startLedger.Visible(pair.Trait, entry, StartKey(entry.ActorInfo),
							(RefineryBeforeTechArmed && RefineryBeforeTechType(entry.Item)) || TracksProducerReplacement(entry.ActorInfo));
					}

			// A 30-tick local grace is shorter than the observed 32-tick visibility lag.
			startLedger.Finish(world.WorldTick, Math.Max(2 * OrderGraceTicks, Info.ReadyWatchdogTicks), OwnedProducer);
		}

		int StartLimit(ActorInfo info)
		{
			if (startLimits.TryGetValue(info.Name, out var cached))
				return cached;

			var limit = TryGetBuildingLimit(info.Name, out var configured) ? configured : int.MaxValue;
			foreach (var b in info.TraitInfos<BuildableInfo>())
				if (b.BuildLimit > 0)
					limit = Math.Min(limit, b.BuildLimit);

			if (IsRepairDepot(info))
				limit = Math.Min(limit, 1);

			limit = TechBuildIndex.Limit(TechBuildings.Strategic.Contains(info.Name), limit);
			startLimits[info.Name] = limit;
			return limit;
		}

		internal bool StartAllowed(ActorInfo info)
		{
			if (FragileRearStartHeld(info.Name) || BunkerSiteRetryHeld(info.Name)
				|| BunkerCrewProvider?.AllowsBunkerStart(info) == false)
				return false;

			if (!AaNeedSeenCanStart(info))
				return false;

			RefreshStarts();
			if (RefineryBeforeTechArmed && RefineryBeforeTechType(info.Name) && startLedger.PendingOrQueued(info.Name))
				return false;

			// GENERALS-BOT-REFINERY-01: another module ordered a refinery that no queue shows yet.
			if (startLedger.OuterOnItsWay && Info.RefineryTypes.Contains(info.Name))
				return false;

			var limit = StartLimit(info);
			if (limit == int.MaxValue)
				return true;

			var key = StartKey(info);
			var count = startLedger.Total(key);
			if (key == info.Name && info.TraitInfoOrDefault<PlaceBuildingVariantsInfo>() is { } variants)
				foreach (var variant in variants.Actors)
					if (variant != key)
						count += startLedger.Total(variant);

			return BuildingStartLedger.BelowLimit(count, limit);
		}

		internal void UntrackedStart(Order order) => startLedger.Resolve(order, true, world.WorldTick);

		internal IBotOrderDisposition TrackStart(ProductionQueue queue, ActorInfo info, Order order, IBotOrderDisposition storage, RefineryAnchorClaim? firstService = null)
		{
			BunkerCrewProvider?.NoteBunkerStart(info);

			if (!firstService.HasValue && StartLimit(info) == int.MaxValue && !TechBuildings.Providers.Contains(info.Name)
				&& !(RefineryBeforeTechArmed && RefineryBeforeTechType(info.Name))
				&& !(AaNeedSeenArmed && AaNeedSeenPrice(info) > 0) && !TracksProducerReplacement(info))
				return storage;

			startLedger.Reserve(order, queue, StartKey(info), world.WorldTick, firstService);
			return new StartObserver(this, storage);
		}
	}
}
