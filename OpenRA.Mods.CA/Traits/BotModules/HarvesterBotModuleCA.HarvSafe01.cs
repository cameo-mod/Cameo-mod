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

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// HARV-SAFE-01 (row harv_safe_01): the glue of HarvSafeCA. Fog-honest: an attack on an own harvester and its loss are own observations; the threat is
	// the merged remembered threat map (aged by the danger window). With the row on, the attack response is per harvester (the old one answered one attack
	// per 30 ticks for the whole module), stamps the field, and on a new stamp evacuates the other own harvesters working that field. The field choice
	// (idle harvesters and the low-effect scan) prefers safe fields and pushes harvesters off unsafe ones. No refinery placement change (USER 12-18).
	public partial class HarvesterBotModuleCA
	{
		AblationLatch ablateHarvSafe;
		IBotLearnedKnobs harvSafeKnobs;
		bool harvSafeKnobsResolved;

		// Per field (resource-map indice): the end of its danger window, and the rebuild value lost there with the tick of the last loss.
		readonly Dictionary<int2, (int Since, int Until)> harvDangerUntil = new();
		readonly Dictionary<int2, (long Loss, int Tick)> harvLoss = new();

		// Per own harvester: the tick of its last retreat order.
		readonly Dictionary<uint, int> harvRetreatTick = new();

		// The unsafe verdict per field, cached for one world tick (FindNextResource asks it per resource cell).
		readonly Dictionary<int2, bool> harvUnsafeCache = new();
		int harvUnsafeCacheTick = -1;

		// HARV-LOSS-01 (row harv_rebuy_hold_01): the rebuy hold's end tick; the hold state memo (per world tick); the any-safe-field memo (per 25 ticks);
		// the trucks already given their dock-side move in this hold.
		AblationLatch ablateHarvRebuyHold;
		int harvRebuyHoldUntil = -1;
		int harvHoldTick = -1;
		bool harvHoldOn;
		int harvAnySafeTick = int.MinValue / 2;
		bool harvAnySafe;
		// The per-truck arm tick (a truck is re-armed at most once per HarvRebuyHoldArmTicks), and the live truck count the quota cap uses (the same
		// number, handed over by the unit builder at its refresh, so the cap and the exit can never disagree).
		readonly Dictionary<uint, int> harvHoldArmedTick = new();
		int harvHoldLive;
		const int HarvRebuyHoldArmTicks = 25;

		// Load time: the mean value of a resource cell (density x the player's value of its type).
		int meanCellValue;

		bool HarvSafeOn => Info.HarvesterSafety && resourceMapModule != null && resourceMapModule.IsReady && !ablateHarvSafe.Off(player, AblationIds.HarvSafe01);

		void ResolveHarvSafeKnobs()
		{
			if (!harvSafeKnobsResolved)
			{
				harvSafeKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				harvSafeKnobsResolved = true;
			}
		}

		int HarvDangerTicks()
		{
			ResolveHarvSafeKnobs();
			return RefineryLearn.Resolve(harvSafeKnobs, HarvSafeCA.DangerKnob, Info.HarvSafeDangerTicks, HarvSafeCA.MinDangerTicks, HarvSafeCA.MaxDangerTicks);
		}

		// WorldLoaded (after resourceTypesByCell is filled): the mean cell value, once.
		void HarvSafeWorldLoaded()
		{
			if (!Info.HarvesterSafety || resourceLayer == null)
				return;

			var values = player.PlayerActor.TraitOrDefault<PlayerResources>()?.Info.ResourceValues;
			long sum = 0;
			var n = 0;
			foreach (var (cell, type) in resourceTypesByCell)
			{
				var value = values != null && values.TryGetValue(type, out var v) ? v : 0;
				sum += (long)resourceLayer.GetResource(cell).Density * value;
				n++;
			}

			meanCellValue = n > 0 ? (int)Math.Min(int.MaxValue, sum / n) : 0;
		}

		bool IndiceUnsafe(ResourceIndice indice)
		{
			if (indice == null)
				return false;

			var now = world.WorldTick;
			if (harvUnsafeCacheTick != now)
			{
				harvUnsafeCache.Clear();
				harvUnsafeCacheTick = now;
			}

			if (harvUnsafeCache.TryGetValue(indice.IndiceIndex, out var cached))
				return cached;

			var window = HarvDangerTicks();
			var attacked = harvDangerUntil.TryGetValue(indice.IndiceIndex, out var danger) && danger.Until > now;
			threatProviders ??= player.PlayerActor.TraitsImplementing<IBotRegionThreatProvider>().ToArray();
			FieldOre(indice, out var fieldCells, out var fieldCentre);
			var center = fieldCells > 0 ? fieldCentre : indice.IndiceCenter;
			var threat = threatProviders.MergedThreatAt(center, window);
			var loss = DecayedLossAt(indice.IndiceIndex, now, window);
			var verdict = HarvSafeCA.Unsafe(attacked, threat, loss, HarvSafeCA.FieldValue(fieldCells, meanCellValue));
			harvUnsafeCache[indice.IndiceIndex] = verdict;
			return verdict;
		}

		long DecayedLossAt(int2 key, int now, int window) =>
			harvLoss.TryGetValue(key, out var l) ? HarvSafeCA.DecayedLoss(l.Loss, now - l.Tick, window) : 0;

		// The low-effect scan: the rebuild cost in resource cells taken off a field's attraction.
		int HarvLossCells(ResourceIndice indice)
		{
			var fieldCells = FieldCells(indice);
			return HarvSafeCA.LossCells(DecayedLossAt(indice.IndiceIndex, world.WorldTick, HarvDangerTicks()), fieldCells,
				HarvSafeCA.FieldValue(fieldCells, meanCellValue));
		}

		// FindNextResource: the target cells in safe fields; all of them when none is safe (never stranded).
		IEnumerable<CPos> HarvSafeTargets(IEnumerable<CPos> targets)
		{
			var safe = targets.Where(c => !IndiceUnsafe(resourceMapModule.FindClosestIndiceFromCPos(c))).ToList();
			if (safe.Count > 0)
				return safe;

			// HARV-LOSS-01: during a rebuy hold no field is safe, and the trucks hold at the dock instead of entering an unsafe field (no target).
			return RebuyHoldOn() ? Array.Empty<CPos>() : targets;
		}

		// The attack response with the row on (replaces the old one; the old body is RetreatToDock).
		void HarvSafeRespond(IBot bot, Actor self, AttackInfo e)
		{
			if (self.Owner != player || !self.Info.HasTraitInfo<HarvesterInfo>() || self.Info.HasTraitInfo<BaseSpawnerSlaveInfo>()
				|| e.Attacker == null || (!e.Attacker.IsDead && !e.Attacker.AppearsHostileTo(self)))
				return;

			var indice = resourceMapModule.FindClosestIndiceFromCPos(self.Location);
			if (indice == null)
				return;

			var now = world.WorldTick;
			var key = indice.IndiceIndex;
			var fresh = HarvSafeCA.FreshStamp(harvDangerUntil.TryGetValue(key, out var danger), danger.Until, now);
			harvDangerUntil[key] = (fresh ? now : danger.Since, now + HarvDangerTicks());
			HarvReturnStamp(key);
			harvUnsafeCache.Remove(key);

			if (e.DamageState == DamageState.Dead)
			{
				// The rebuild cost of the lost harvester counts against the field (the decayed loss so far plus this one).
				var cost = self.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				harvLoss[key] = (DecayedLossAt(key, now, HarvDangerTicks()) + cost, now);
				harvRetreatTick.Remove(self.ActorID);
				HarvDockForget(self);
				HarvFleeNoteLoss(self.Location, now);
				HarvSafeRow("harvester_lost", key, cost, 0, self, e.Attacker);

				// HARV-LOSS-01: a lost truck opens the rebuy hold for its learned window.
				if (HarvRebuyHoldRowOn)
					harvRebuyHoldUntil = now + HarvRebuyHoldTicks();
			}
			else
				HarvSafeRetreat(bot, self, now, e.Attacker);

			if (!fresh)
				return;

			// HARV-LOSS-01: the field threat flag (defence and protection read it through FieldThreatenedAt).
			HarvSafeRow("field_threatened", key, 0, 0);

			// A new stamp: every other own harvester working this field leaves it once (full ones dock, empty ones go to a safe field).
			HarvSafeRow("field_stamped", key, 0, HarvEvacuateField(bot, key, self, e.Attacker, now));
		}

		// Every other own harvester working the field leaves it once. Returns how many got an order.
		int HarvEvacuateField(IBot bot, int2 key, Actor except, Actor attacker, int now)
		{
			var evacuated = 0;
			foreach (var a in harvestersIndex.Actors.ToList())
				if (a != except && !a.IsDead && a.IsInWorld && resourceMapModule.FindClosestIndiceFromCPos(a.Location)?.IndiceIndex == key
					&& HarvSafeRetreat(bot, a, now, attacker))
					evacuated++;

			return evacuated;
		}

		// One retreat order for an own harvester, at most once per RetreatCooldownTicks for that harvester. True = ordered.
		bool HarvSafeRetreat(IBot bot, Actor self, int now, Actor attacker = null)
		{
			if (HarvWithdrawRouting(self))
				return false;

			if (!HarvSafeCA.RetreatDue(harvRetreatTick.TryGetValue(self.ActorID, out var last), last, now))
				return false;

			// §B4: while another module holds the unit, the order is its own.
			if (Info.UseHarvesterLogistics && BotUnitLeases.IsClaimedByOther(BotUnitLeases.Of(player), self, nameof(HarvesterBotModuleCA)))
			{
				HarvSafeRefusal(self, "claimed");
				return false;
			}

			var parach = self.TraitOrDefault<Parachutable>();
			if (parach != null && parach.IsInAir)
			{
				HarvSafeRefusal(self, "air");
				return false;
			}

			var dockClientManager = self.TraitOrDefault<DockClientManager>();
			if (dockClientManager == null)
			{
				HarvSafeRefusal(self, "no_dock");
				return false;
			}

			// HARV-HIT-FAR-GUARD-01: away from its dock, the flight takes the first safe goal; none = the responses below.
			if (HarvFlee(bot, self, dockClientManager, attacker, now))
				return true;

			// HARV-DOCK-QUEUE-01 (row on): the episode response owns the dock cases; it stamps the cooldown only when it orders a move.
			if (HarvDockQueueRowOn)
				return HarvDockRetreat(bot, self, dockClientManager, now);

			if (dockClientManager.ReservedHostActor != null)
			{
				HarvSafeRefusal(self, "dock_reserved");
				return false;
			}

			harvRetreatTick[self.ActorID] = now;
			if (harvRetreatTick.Count > 512)
				foreach (var id in harvRetreatTick.Where(kv => now - kv.Value >= HarvSafeCA.RetreatCooldownTicks).Select(kv => kv.Key).ToList())
					harvRetreatTick.Remove(id);

			RetreatToDock(bot, self, dockClientManager);
			return true;
		}

		// HARV-LOSS-01 (row harv_rebuy_hold_01): the row is on with the safety row and the ablation latch open.
		bool HarvRebuyHoldRowOn => Info.HarvRebuyHold01 && HarvSafeOn && !ablateHarvRebuyHold.Off(player, AblationIds.HarvRebuyHold01);

		int HarvRebuyHoldTicks()
		{
			ResolveHarvSafeKnobs();
			return RefineryLearn.Resolve(harvSafeKnobs, HarvSafeCA.RebuyKnob, HarvSafeCA.RebuyPrior, HarvSafeCA.MinRebuyHold, HarvSafeCA.MaxRebuyHold);
		}

		// Called by the unit builder's refresh with the cap's own live count (the one number both the quota and the hold's exit read).
		public void NoteLiveHarvesters(int live) => harvHoldLive = live;

		// Whether any resource cell of the map is in a safe field. Memoised for 25 ticks (the hold's scan cadence; the verdict changes slowly).
		bool AnySafeFieldCached()
		{
			var now = world.WorldTick;
			if (now - harvAnySafeTick < 25)
				return harvAnySafe;

			harvAnySafeTick = now;
			var known = KnownOre();
			harvAnySafe = known != null
				? HarvestCells(known).Any(pair => !IndiceUnsafe(resourceMapModule.FindClosestIndiceFromCPos(pair.Key)))
				: resourceTypesByCell.Keys.Any(c => !IndiceUnsafe(resourceMapModule.FindClosestIndiceFromCPos(c)));
			return harvAnySafe;
		}

		// The rebuy hold, memoised per world tick. Its start clears the arm record (harvHoldArmedTick); its end hands the armed trucks back to the order path.
		public bool RebuyHoldOn()
		{
			var now = world.WorldTick;
			if (harvHoldTick == now)
				return harvHoldOn;

			harvHoldTick = now;
			// The window is checked first, so the count and the field scan run only inside it.
			var on = HarvRebuyHoldRowOn && now < harvRebuyHoldUntil && HarvSafeCA.RebuyHoldActive(harvRebuyHoldUntil, now, harvHoldLive, AnySafeFieldCached());
			if (on && !harvHoldOn)
			{
				harvHoldArmedTick.Clear();
				HarvRebuyRow("on", harvHoldLive);
			}
			else if (!on && harvHoldOn)
			{
				ReleaseHeldTrucks();
				HarvRebuyRow("off", harvHoldLive);
			}

			harvHoldOn = on;
			return on;
		}

		// Each own truck gets one dock-side move per hold (the same cell RetreatToDock clears to), so a truck that is not working stays off the fields.
		void HarvRebuyHoldTick(IBot bot)
		{
			if (!RebuyHoldOn())
				return;

			var now = world.WorldTick;
			foreach (var a in harvestersIndex.Actors.ToList())
			{
				if (harvHoldArmedTick.TryGetValue(a.ActorID, out var last) && now - last < HarvRebuyHoldArmTicks)
					continue;

				if (!HarvRebuyHoldDue(a))
					continue;

				harvHoldArmedTick[a.ActorID] = now;
				HarvRebuyHoldArm(bot, a);
			}
		}

		// The per-truck decision. An idle loaded truck is ForceDocked (the order path leaves an idle truck alone otherwise). A working truck is re-armed only
		// while it harvests or finds ore (FindAndDeliverResources, HarvestResource): a new ForceDock or Move on a truck already on its way to the dock
		// (MoveToDock, GenericDockSequence, Move) would cancel that dock sequence. A loaded truck that is already delivering is left alone.
		bool HarvRebuyHoldDue(Actor a)
		{
			var harvester = a.TraitOrDefault<Harvester>();
			if (harvester == null)
				return false;

			if (a.IsIdle)
				return !harvester.IsEmpty;

			var activity = a.CurrentActivity;
			if (!harvester.IsEmpty)
				return activity is HarvestResource;

			return activity is FindAndDeliverResources or HarvestResource;
		}

		// A loaded truck unloads first (RetreatToDock's rule: ForceDock); an empty one is moved beside its refinery. Re-armed each interval, because the
		// engine re-queues FindAndDeliverResources after every dock.
		void HarvRebuyHoldArm(IBot bot, Actor self)
		{
			if (self.IsDead || !self.IsInWorld || self.Info.HasTraitInfo<BaseSpawnerSlaveInfo>())
				return;

			var harvester = self.TraitOrDefault<Harvester>();
			var dockClientManager = self.TraitOrDefault<DockClientManager>();
			if (harvester == null || dockClientManager == null || !HarvestOrderMayIssue(self))
				return;

			if (!harvester.IsEmpty)
			{
				var dock = dockClientManager.ClosestDock(null, forceEnter: true, ignoreOccupancy: true);
				if (dock != null)
					bot.QueueOrder(new Order("ForceDock", self, Target.FromActor(dock.Value.Actor), false));
				return;
			}

			HarvRebuyHoldMove(bot, self);
		}

		void HarvRebuyHoldMove(IBot bot, Actor self)
		{
			if (self.IsDead || !self.IsInWorld || self.Info.HasTraitInfo<BaseSpawnerSlaveInfo>())
				return;

			var mobile = self.TraitOrDefault<Mobile>();
			var harvester = self.TraitOrDefault<Harvester>();
			var dockClientManager = self.TraitOrDefault<DockClientManager>();
			if (mobile == null || harvester == null || dockClientManager == null)
				return;

			var dock = dockClientManager.ClosestDock(null, forceEnter: true, ignoreOccupancy: true);
			if (dock == null)
				return;

			// The retreat cell beside the refinery: the same predicate RetreatToDock uses (never the dock cell itself).
			var deliveryLoc = world.Map.CellContaining(dock.Value.Trait.DockPosition);
			var preferredLoc = deliveryLoc + harvester.Info.UnblockCell;
			bool IsValidLoc(CPos loc) =>
				loc != deliveryLoc
				&& mobile.CanEnterCell(loc, check: BlockedByActor.Immovable)
				&& mobile.CanStayInCell(loc)
				&& mobile.PathFinder.PathMightExistForLocomotorBlockedByImmovable(mobile.Locomotor, self.Location, loc);

			var loc = mobile.NearestCell(preferredLoc, IsValidLoc, 1, 5);
			if (!IsValidLoc(loc))
				return;

			if (HarvestOrderMayIssue(self))
				bot.QueueOrder(new Order("Move", self, Target.FromCell(world, loc), false));
		}

		// The hold ended: the moved trucks go back through the order path (HarvestIfAble: an idle truck gets its Harvest order or waits).
		void ReleaseHeldTrucks()
		{
			foreach (var a in harvestersIndex.Actors.Where(a => harvHoldArmedTick.ContainsKey(a.ActorID)).ToList())
			{
				var wrapper = harvesters.TryGetValue(a, out var existing) ? existing : new HarvesterTraitWrapper(a);
				wrapper.NoResourcesCooldown = 0; // the hold, not a dry field, is why it is waiting: it is not held back by the no-resources cooldown
				harvestersNeedingOrders.Push(wrapper);
			}

			harvHoldArmedTick.Clear();
		}

		// HARV-LOSS-01: the field threat flag, read by defence and protection: the field at this cell was stamped within the danger window.
		public bool FieldThreatenedAt(CPos cell)
		{
			var indice = resourceMapModule?.FindClosestIndiceFromCPos(cell);
			return indice != null && harvDangerUntil.TryGetValue(indice.IndiceIndex, out var danger) && danger.Until > world.WorldTick;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HarvSafeRefusal(Actor self, string reason)
		{
#if CAMEO_DEV_LOGGING
			if (decisionHub?.Decisions.Enabled != true)
				return;

			var row = BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "harv_safe")
				.Str("event", "retreat_refused")
				.Str("reason", reason)
				.Str("actor", self.Info.Name);
			if (HarvSafeReturnAOn)
				row = row.Long("actor_id", self.ActorID);
			decisionHub.Decisions.Commit(row);
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HarvRebuyRow(string what, int live)
		{
#if CAMEO_DEV_LOGGING
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "harv_rebuy_hold")
				.Str("event", what)
				.Int("live", live)
				.Int("until", harvRebuyHoldUntil));
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HarvSafeRow(string what, int2 key, int cost, int evacuated, Actor self = null, Actor killer = null)
		{
#if CAMEO_DEV_LOGGING
			if (decisionHub?.Decisions.Enabled != true)
				return;

			var row = BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "harv_safe")
				.Str("event", what)
				.Int("indice_x", key.X)
				.Int("indice_y", key.Y)
				.Int("lost_cost", cost)
				.Int("evacuated", evacuated)
				.Long("field_loss", DecayedLossAt(key, world.WorldTick, HarvDangerTicks()))
				.Int("danger_ticks", HarvDangerTicks());
			if (self != null && HarvSafeReturnAOn)
				row = row.Long("actor_id", self.ActorID).Int("x", self.Location.X).Int("y", self.Location.Y)
					.Str("killer", killer?.Info.Name ?? "unknown").Str("killer_owner", killer?.Owner.InternalName ?? "unknown");
			decisionHub.Decisions.Commit(row);
#endif
		}
	}
}
