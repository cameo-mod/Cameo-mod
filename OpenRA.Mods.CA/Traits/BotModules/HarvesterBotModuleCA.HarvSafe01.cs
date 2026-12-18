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
		readonly Dictionary<int2, int> harvDangerUntil = new();
		readonly Dictionary<int2, (long Loss, int Tick)> harvLoss = new();

		// Per own harvester: the tick of its last retreat order.
		readonly Dictionary<uint, int> harvRetreatTick = new();

		// The unsafe verdict per field, cached for one world tick (FindNextResource asks it per resource cell).
		readonly Dictionary<int2, bool> harvUnsafeCache = new();
		int harvUnsafeCacheTick = -1;

		// Load time: the mean value of a resource cell (density x the player's value of its type).
		int meanCellValue;

		bool HarvSafeOn => Info.HarvesterSafety && resourceMapModule != null && resourceMapModule.IsReady && !ablateHarvSafe.Off(player, AblationIds.HarvSafe01);

		int HarvDangerTicks()
		{
			if (!harvSafeKnobsResolved)
			{
				harvSafeKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				harvSafeKnobsResolved = true;
			}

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
			var attacked = harvDangerUntil.TryGetValue(indice.IndiceIndex, out var until) && until > now;
			threatProviders ??= player.PlayerActor.TraitsImplementing<IBotRegionThreatProvider>().ToArray();
			var center = indice.ResourceCellsCount > 0 ? indice.ResourceCellsCenter : indice.IndiceCenter;
			var threat = threatProviders.MergedThreatAt(center, window);
			var loss = DecayedLossAt(indice.IndiceIndex, now, window);
			var verdict = HarvSafeCA.Unsafe(attacked, threat, loss, HarvSafeCA.FieldValue(indice.ResourceCellsCount, meanCellValue));
			harvUnsafeCache[indice.IndiceIndex] = verdict;
			return verdict;
		}

		long DecayedLossAt(int2 key, int now, int window) =>
			harvLoss.TryGetValue(key, out var l) ? HarvSafeCA.DecayedLoss(l.Loss, now - l.Tick, window) : 0;

		// The low-effect scan: the rebuild cost in resource cells taken off a field's attraction.
		int HarvLossCells(ResourceIndice indice) =>
			HarvSafeCA.LossCells(DecayedLossAt(indice.IndiceIndex, world.WorldTick, HarvDangerTicks()), indice.ResourceCellsCount,
				HarvSafeCA.FieldValue(indice.ResourceCellsCount, meanCellValue));

		// FindNextResource: the target cells in safe fields; all of them when none is safe (never stranded).
		IEnumerable<CPos> HarvSafeTargets(IEnumerable<CPos> targets)
		{
			var safe = targets.Where(c => !IndiceUnsafe(resourceMapModule.FindClosestIndiceFromCPos(c))).ToList();
			return safe.Count > 0 ? safe : targets;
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
			var fresh = HarvSafeCA.FreshStamp(harvDangerUntil.TryGetValue(key, out var until), until, now);
			harvDangerUntil[key] = now + HarvDangerTicks();
			harvUnsafeCache.Remove(key);

			if (e.DamageState == DamageState.Dead)
			{
				// The rebuild cost of the lost harvester counts against the field (the decayed loss so far plus this one).
				var cost = self.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				harvLoss[key] = (DecayedLossAt(key, now, HarvDangerTicks()) + cost, now);
				harvRetreatTick.Remove(self.ActorID);
				HarvSafeRow("harvester_lost", key, cost, 0);
			}
			else
				HarvSafeRetreat(bot, self, now);

			if (!fresh)
				return;

			// A new stamp: every other own harvester working this field leaves it once (full ones dock, empty ones go to a safe field).
			var evacuated = 0;
			foreach (var a in harvestersIndex.Actors.ToList())
				if (a != self && !a.IsDead && a.IsInWorld && resourceMapModule.FindClosestIndiceFromCPos(a.Location)?.IndiceIndex == key && HarvSafeRetreat(bot, a, now))
					evacuated++;

			HarvSafeRow("field_stamped", key, 0, evacuated);
		}

		// One retreat order for an own harvester, at most once per RetreatCooldownTicks for that harvester. True = ordered.
		bool HarvSafeRetreat(IBot bot, Actor self, int now)
		{
			if (!HarvSafeCA.RetreatDue(harvRetreatTick.TryGetValue(self.ActorID, out var last), last, now))
				return false;

			// §B4: while another module holds the unit, the order is its own.
			if (Info.UseHarvesterLogistics && BotUnitLeases.IsClaimedByOther(BotUnitLeases.Of(player), self, nameof(HarvesterBotModuleCA)))
				return false;

			var parach = self.TraitOrDefault<Parachutable>();
			if (parach != null && parach.IsInAir)
				return false;

			var dockClientManager = self.TraitOrDefault<DockClientManager>();
			if (dockClientManager == null || dockClientManager.ReservedHostActor != null)
				return false;

			harvRetreatTick[self.ActorID] = now;
			if (harvRetreatTick.Count > 512)
				foreach (var id in harvRetreatTick.Where(kv => now - kv.Value >= HarvSafeCA.RetreatCooldownTicks).Select(kv => kv.Key).ToList())
					harvRetreatTick.Remove(id);

			RetreatToDock(bot, self, dockClientManager);
			return true;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HarvSafeRow(string what, int2 key, int cost, int evacuated)
		{
#if CAMEO_DEV_LOGGING
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "harv_safe")
				.Str("event", what)
				.Int("indice_x", key.X)
				.Int("indice_y", key.Y)
				.Int("lost_cost", cost)
				.Int("evacuated", evacuated)
				.Long("field_loss", DecayedLossAt(key, world.WorldTick, HarvDangerTicks()))
				.Int("danger_ticks", HarvDangerTicks()));
#endif
		}
	}
}
