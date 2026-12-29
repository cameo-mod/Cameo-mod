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
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.CA;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.AS.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	internal static class HarvesterLogisticsCooldown
	{
		public static BotCooldown Start(int tick, int duration)
		{
			var cooldown = new BotCooldown();
			cooldown.Start(tick, duration);
			return cooldown;
		}

		public static bool IsDue(BotCooldown cooldown, int tick) => cooldown.Ready(tick);
	}

	internal static class HarvesterScanCooldown
	{
		public static BotCooldown StartInitial(int tick, int initialDelay)
		{
			var cooldown = new BotCooldown();
			cooldown.Start(tick, Math.Max(1, initialDelay));
			return cooldown;
		}

		public static bool IsDue(BotCooldown cooldown, int tick) => cooldown.Ready(tick);

		public static void Reload(ref BotCooldown cooldown, int tick, int interval) => cooldown.Start(tick, interval);

		public static void Freeze(ref BotCooldown cooldown, int elapsed) => cooldown.Freeze(elapsed);
	}

	// What the idle-harvester branch does once the next field is known. The two "no order" cases differ: no field starts the
	// no-resources cool-off, a refused Harvest lease starts nothing (the unit is another module's for now and is asked again on
	// the next scan). The lease is asked only when there is a field, so "no field" never claims a unit.
	internal static class HarvesterIdleOrder
	{
		public enum Step { NoResource, Refused, Order }

		public static Step StepFor(bool hasField, Func<bool> mayIssue)
		{
			if (!hasField)
				return Step.NoResource;

			return mayIssue() ? Step.Order : Step.Refused;
		}
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("Put this on the Player actor. Manages bot harvesters to ensure they always continue harvesting as long as there are resources on the map.")]
	public class HarvesterBotModuleCAInfo : ConditionalTraitInfo, NotBefore<IResourceLayerInfo>, NotBefore<ResourceMapBotModuleInfo>
	{
		[Desc("Actor types that are considered harvesters. If harvester count drops below RefineryTypes count, a new harvester is built.",
			"Leave empty to disable harvester replacement. Currently only needed by harvester replacement system.")]
		public readonly HashSet<string> HarvesterTypes = new HashSet<string>();

		[Desc("Number of harvesters per refinery to maintain.")]
		public readonly int HarvestersPerRefinery = 2;

		[Desc("Maximum number of harvesters to build.")]
		public readonly int MaxHarvesters = 8;

		[Desc("Actor types that are counted as refineries. Currently only needed by harvester replacement system.")]
		public readonly HashSet<string> RefineryTypes = new HashSet<string>();

		[Desc("Interval (in ticks) between giving out orders to idle harvesters.")]
		public readonly int ScanForIdleHarvestersInterval = 50;

		[Desc("Interval (in ticks) between giving out orders to idle harvesters.")]
		public readonly int ScanForLowEffectHarvestersInterval = 433;

		[Desc("When an idle harvester cannot find resources, increase the wait to this many scan intervals.")]
		public readonly int ScanIntervalMultiplerWhenNoResources = 5;

		[Desc("Interval (in ticks) between checking whether to produce new harvesters.")]
		public readonly int ProduceHarvestersInterval = 375;

		[Desc("Additional harvesters to build.")]
		public readonly int AdditionalHarvesters = 0;

		[Desc("Avoid enemy actors nearby when searching for a new resource patch. Should be somewhere near the max weapon range.")]
		public readonly WDist HarvesterEnemyAvoidanceRadius = WDist.FromCells(8);

		[Desc("For each enemy within the threat radius, apply the following cost multiplier for every cell that needs to be moved through.")]
		public readonly int HarvesterEnemyAvoidanceCostMultipler = 20;

		[Desc("How many resource cells should a harvester response for.")]
		public readonly int ResourceCellsPerHarvester = 4;

		[Desc("Maximum harvesters allowed to work one resource map indice before it counts as saturated.",
			"A saturated indice stops attracting idle harvesters and its surplus (beyond this cap) is",
			"reassigned to lacking indices by the low-effect scan. 0 or negative disables the cap.")]
		public readonly int MaxHarvestersPerResourceIndice = 4;

		[Desc("HARV-INDICE-VALUE-01: use the learned one-refinery harvester value and asking harvester's price for the field limit, bounded by ore cells.")]
		public readonly bool HarvIndiceValue = false;

		[Desc("How many harvester should player owned at least.")]
		public readonly int InitialHarvesters = 4;

		[Desc("BU_harvester_logistics (SPEC_2026-10-05_econ_logistics Part B): per-refinery reservations sized to the",
			"served field, a shared pool re-routed only over threat-free corridors, and lease-aware evacuation.",
			"Default off; off = classic per-refinery counting + cap-push, bit-identical.")]
		public readonly bool UseHarvesterLogistics = false;

		[Desc("Ticks before the same harvester may be re-routed by the logistics pool again.")]
		public readonly int LogisticsReassignCooldownTicks = 750;

		[Desc("Integer percent by which a target field's resource cells must beat the current field's before the pool",
			"moves a harvester (25 = +25%); refinery reservation deficits bypass the margin.")]
		public readonly int LogisticsReassignMarginPercent = 25;

		[Desc("Cell stride between remembered-threat samples along a candidate re-route corridor.")]
		public readonly int LogisticsRouteSampleCells = 4;

		[Desc("Maximum candidate destinations probed (pathfind + threat check) per re-routed harvester per scan.")]
		public readonly int LogisticsRouteProbeMax = 4;

		[Desc("UBA-HARV-01 (switch HarvesterSingleOwner): every harvester order (Harvest, ForceDock, retreat) claims the unit's",
			"Harvest lease first and is skipped when another module holds it. Off = the orders are issued as before.")]
		public readonly bool HarvesterSingleOwner = false;

		[Desc("HARV-CAP-01 (switch HarvesterRefineryValueCap, row harv_refinery_value_cap): the harvester cap is a credit value,",
			"HarvesterValuePerRefinery x the refineries that stand. Every own Harvester-trait actor and every queued harvester counts at its build cost.",
			"On, it replaces the count limit and the fixed value limit. Off = as before.")]
		public readonly bool HarvesterRefineryValueCap = false;

		[Desc("HARV-CAP-01: the prior of the learned knob harv.value_per_refinery, in credits of harvester value per standing refinery.")]
		public readonly int HarvesterValuePerRefinery = 4000;

		[Desc("YURI-HARV-COUNT-01 (YURI_ECON_RCA_01; row yuri_harv_count_01): live harvesters are every own actor with the Harvester trait, whatever its buildability ",
			"except spawned slaves (free, never a buy demand: USER 12-18); a standing spawner refinery (a deployed miner) fills its refinery slot AND that refinery's ",
			"full harvester quota; a harvester request names only a listed harvester an own queue can build now (no foreign-faction fallback). ",
			"Derived from traits at load. Off = HarvesterTypes counts and the old request, as before.")]
		public readonly bool HarvesterCountByTrait = false;

		[Desc("HARV-VALUE-02 (HARV_VALUE_02_INCOME_EDGE_SIZING_01; row harv_income_edge_01; USER 12-14 income edge, USER 12-18 miner rule): the bot aims for slightly more ",
			"harvester income than the enemy it has OBSERVED. Normal factions: the unit builder's count target = margin x max(base target, observed enemy harvester value / ",
			"own value per harvester), capped by the count cap. Spawner economies (every own refinery spawning): one more spawner refinery is offered while own miners < ",
			"min(free seen reachable fields + own refineries, ceil(margin x max(planned refineries, enemy value / value per miner))). Needs HarvesterCountByTrait for the ",
			"spawner path. Off = the old target and refinery want.")]
		public readonly bool HarvIncomeEdge = false;

		[Desc("HARV-VALUE-02: the prior of the learned knob harv.income_edge_margin_permille (1000 = parity, the floor; 1200 = 20% more).")]
		public readonly int HarvIncomeEdgeMarginPermille = 1200;

		[Desc("HARV-VALUE-TARGET-01 (USER 12-23; row harv_value_target_01): harvesters are wanted by credit value, not by number: while the live value plus the queued value is ",
			"below harv.value_per_refinery x the plain refineries that stand (or the income edge above it). It replaces HarvestersPerRefinery, AdditionalHarvesters and the unit ",
			"builder's count target and count cap. A spawner refinery keeps its own quota. Needs HarvesterRefineryValueCap and HarvesterCountByTrait. Off = the counts, as before.")]
		public readonly bool HarvesterValueTarget = false;

		[Desc("HARV-SAFE-01 (PT1217_USER_VS_BOT_01 row 6; row harv_safe_01): harvesters avoid fields under threat, retreat when attacked, and a field's value ",
			"counts the rebuild cost of the harvesters lost there. A field is unsafe while an own harvester was attacked there within the danger window, while the ",
			"threat map remembers enemy strength at it, or while its decayed harvester losses are worth what it holds; idle and low-effect re-routing prefer safe ",
			"fields (all fields when none is safe); an attack evacuates the field's other harvesters once. Needs ResourceMapBotModule. Off = as before.")]
		public readonly bool HarvesterSafety = false;

		[Desc("Use team ore memory and own sight for harvester scans, targets, safety and income. Requires FogResourceView01.")]
		public readonly bool HarvesterKnownOre01 = false;

		[Desc("HARV-LOSS-01 (row harv_rebuy_hold_01): after a truck loss, while no field is safe and trucks live, no replacement truck is wanted beyond the live count, ",
			"and the trucks hold beside their refinery until the hold ends (the learned window harv.rebuy_hold_ticks, rank 406, prior 900). Needs HarvesterSafety. Off = as before.")]
		public readonly bool HarvRebuyHold01 = false;

		[Desc("HARV-DOCK-QUEUE-01 (row harv_dock_queue_retreat; CM_01 ruling 12-19): a reserved truck keeps the attack-retreat exemption only while it is at its dock ",
			"(docking, unloading, or next in line within HarvDockNearCells) and has held the reservation under fire for at most the learned harv.dock_patience_ticks ",
			"(rank 419, prior 300). A truck merely queued in a reservation retreats under fire like any other. Needs HarvesterSafety. Off = any reserved truck is exempt, as before.")]
		public readonly bool HarvDockQueueRetreat = false;

		[Desc("HARV-SAFE-RETURN-01A: leave a threatened reserved dock during patience when the existing local search finds a safe reachable clearing.")]
		public readonly bool HarvSafeReturnA = false;

		[Desc("HARV-SAFE-RETURN-01B: the generic bot closes unsafe resource regions and dispatches staggered recovery trips.")]
		public readonly bool HarvSafeReturnB = false;

		[Desc("Leave a recently breached own base when the remembered armed threat exceeds cover.")]
		public readonly bool HarvLeaveFallingBase = false;

		[Desc("HARV-HIT-FAR-GUARD-01 part A (row harv_hit_far_guard_01): a fleeing harvester takes a safe refinery, then cover by an own gun or the guard, ",
			"then a safe cell; a flight also starts when a seen raid heads for its field. Needs HarvesterSafety and a known-lethal reader. Off = as before.")]
		public readonly bool HarvHitFarGuard01 = false;

		[Desc("HARV-HIT-FAR-GUARD-01 search bounds in cells: how far a goal may lie, how far a safe cell is tried, the radius around a lost harvester, ",
			"and the waypoint spacing. STRUCTURAL.")]
		public readonly int HarvFleeSearchCells = 20;
		public readonly int HarvFleeAwayCells = 8;
		public readonly int HarvFleeLossCells = 3;
		public readonly int HarvFleeWaypointCells = 4;

		[Desc("HARV-HIT-FAR-GUARD-01: distinct cells one flight route search may read (budget). STRUCTURAL.")]
		public readonly int HarvFleeRouteCells = 900;

		[Desc("HARV-HIT-FAR-GUARD-01: an armed enemy this near a field counts at once; one within twice this counts when it closes in (as DefenceNeedRadius).")]
		public readonly int HarvFleeNearCells = 8;

		[Desc("HARV-HIT-FAR-GUARD-01: one enemy alone starts a flight only if it is worth this share (percent) of the harvester.")]
		public readonly int HarvFleeLoneScoutPct = 50;

		[Desc("Prior of harv.safe_return_wait_ticks: safe-route wait before a limited fallback trip.")]
		public readonly int HarvSafeReturnWaitTicks = 750;

		[Desc("HARV-DOCK-QUEUE-01: the 'at its dock' radius in cells (a truck docking or next in line). STRUCTURAL: a dock footprint threshold, not a learned knob.")]
		public readonly int HarvDockNearCells = 3;

		[Desc("HARV-SAFE-01: the prior of the learned knob harv.safe_danger_ticks: the danger window of an attacked field, the threat memory age read, and the ",
			"half-life of the lost rebuild value.")]
		public readonly int HarvSafeDangerTicks = 1500;

		[Desc("UBA-HARV-01: ticks a Harvest lease lasts without renewal; a harvester is re-claimed on each order.")]
		public readonly int HarvestLeaseTicks = 750;

		public override object Create(ActorInitializer init) { return new HarvesterBotModuleCA(init.Self, this); }
	}

	public partial class HarvesterBotModuleCA : ConditionalTrait<HarvesterBotModuleCAInfo>, IBotTick, INotifyActorDisposing, IWorldLoaded, IBotRespondToAttack, IBotUnitLeaseLost, IBotDecisionSource
	{
		class HarvesterTraitWrapper
		{
			public readonly Actor Actor;
			public readonly Harvester Harvester;
			public readonly DockClientManager DockClientManager;
			public readonly Parachutable Parachutable;
			public readonly Mobile Mobile;
			public int NoResourcesCooldown { get; set; }

			public HarvesterTraitWrapper(Actor actor)
			{
				Actor = actor;
				Harvester = actor.Trait<Harvester>();
				DockClientManager = actor.Trait<DockClientManager>();
				Parachutable = actor.TraitOrDefault<Parachutable>();
				Mobile = actor.Trait<Mobile>();
			}
		}

		readonly World world;
		readonly Player player;
		readonly Func<Actor, bool> unitCannotBeOrdered;
		readonly Dictionary<Actor, HarvesterTraitWrapper> harvesters = [];
		readonly Stack<HarvesterTraitWrapper> harvestersNeedingOrders = [];
		readonly ActorIndex.OwnerAndNamesAndTrait<BuildingInfo> refineries;
		readonly ActorIndex.OwnerAndNamesAndTrait<HarvesterInfo> harvestersIndex;
		readonly Dictionary<CPos, string> resourceTypesByCell = [];
		readonly CameoLogHub decisionHub; // BOT-DECISION-LOG-01: observation only; null sink in release.

		IResourceLayer resourceLayer;
		ResourceClaimLayer claimLayer;
		IBotRequestUnitProduction[] requestUnitProduction;
		IBotHarvesterCounts[] harvesterCounts;
		ResourceMapBotModule resourceMapModule;

		BotCooldown scanForLowEffectHarvestersCooldown;
		BotCooldown scanForEnoughHarvestersCooldown;
		int harvSupplyRevision;
		BotCooldown scanForIdleHarvestersCooldown;
		int respondToAttackCooldown = 40; // prevent too many responses to the same wave of attacks
		bool firstTick = true;

		// BOT-WORLD-MODEL-01 step 5 slice 5 (row bwm_harvester_counts): the ONE door for the enemy counts per resource-map indice. When the bot's team memory serves a view (row on) the counts are the
		// remembered ones (the engine's friendly counts still subtracted); otherwise they are the engine's live counts exactly as before. No other line of this module reads the engine enemy counts.
		IBotTeamMemory teamMemory;
		bool teamMemoryResolved;
		IndiceEnemyView enemyView;

		void RefreshEnemyView()
		{
			enemyView = null;
			if (!teamMemoryResolved)
			{
				teamMemory = player.PlayerActor.TraitsImplementing<IBotTeamMemory>().FirstOrDefault();
				teamMemoryResolved = true;
			}

			if (teamMemory != null)
				teamMemory.TryEnemyIndiceView(resourceMapModule, out enemyView);
		}

		AblationLatch ablateKnownOre;
		SortedSet<CPos> visibleOre;

		// The team sweep is paged. Track the owner's visible positives immediately, including newly
		// revealed growth that has no board record yet. Hidden layer changes never add a candidate.
		void OreSightChanged(PPos projected)
		{
			foreach (var uv in world.Map.Unproject(projected))
			{
				var cell = uv.ToCPos(world.Map);
				if (!resourceTypesByCell.ContainsKey(cell))
					continue;

				if (player.Shroud.IsVisible(cell))
					visibleOre.Add(cell);
				else
					visibleOre.Remove(cell);
			}
		}

		IKnownHarvesterOre KnownOre()
		{
			if (visibleOre == null)
				return null;

			ResolveTeamMemory();
			return teamMemory?.HarvesterOre();
		}

		bool ResourceScanEmpty()
		{
			if (resourceLayer == null)
				return true;

			var known = KnownOre();
			return known == null ? resourceLayer.IsEmpty : !known.HasKnownOre && visibleOre.Count == 0;
		}

		IEnumerable<KeyValuePair<CPos, string>> HarvestCells(IKnownHarvesterOre known)
		{
			foreach (var cell in visibleOre)
				if (player.Shroud.IsVisible(cell) && resourceTypesByCell.TryGetValue(cell, out var type))
					yield return new KeyValuePair<CPos, string>(cell, type);

			foreach (var pair in known.PositiveCells())
				if (!player.Shroud.IsVisible(pair.Key))
					yield return pair;
		}

		// BWM step 5 slice 8a (row fog_resource_view): the ONE door for a field's ore cells and centre. With the row on (the team memory serves a view) they are what the team remembers; otherwise the engine's live
		// resource-map values exactly as before. No other line of the indice scans below reads ResourceCellsCount / ResourceCellsCenter.
		void ResolveTeamMemory()
		{
			if (!teamMemoryResolved)
			{
				teamMemory = player.PlayerActor.TraitsImplementing<IBotTeamMemory>().FirstOrDefault();
				teamMemoryResolved = true;
			}
		}

		// BWM step 5 slice 8a: with the row on, an ore cell is a harvest target only where the team remembers ore (the authored start ore is known; a regrown cell no one has seen is not). Row off: every cell, as before.
		bool CellOreKnown(CPos cell) =>
			teamMemory == null || !teamMemory.TryResourceAt(cell, out _, out var amount, out _) || amount > 0;

		// BWM step 5 slice 8a: the annulus reads of a field's cells. Row on: a valuable cell is one the team remembers valuable ore on; row off (or the view not serving): the live layer, as before.
		bool ValuableOreCell(CPos cell)
		{
			ResolveTeamMemory();
			if (teamMemory != null && teamMemory.TryResourceAt(cell, out var type, out var amount, out _))
				return amount > 0 && type != null && resourceMapModule.Info.ValuableResourceTypes.Contains(type);

			return resourceMapModule.Info.ValuableResourceTypes.Contains(resourceLayer.GetResource(cell).Type);
		}

		void FieldOre(ResourceIndice indice, out int cells, out CPos centre)
		{
			ResolveTeamMemory();
			if (teamMemory != null
				&& teamMemory.TryResourceIndiceView(resourceMapModule, indice.IndiceIndex.Y * resourceMapModule.GetIndiceColumnCount() + indice.IndiceIndex.X, out var view))
			{
				cells = view.Cells;
				centre = view.Centre;
				return;
			}

			cells = indice.ResourceCellsCount;
			centre = indice.ResourceCellsCenter;
		}

		int FieldCells(ResourceIndice indice)
		{
			FieldOre(indice, out var cells, out _);
			return cells;
		}

		// The own-indice test: raw enemy counts above 0 (no friendly subtraction), as the engine's.
		bool IndiceHasEnemy(ResourceIndice indice, int index) =>
			enemyView != null ? enemyView.OwnEnemyPresent(index) : indice.EnemyBaseCount > 0 || indice.EnemyUnitCount > 0;

		// The neighbour read: the engine's GetNearbyIndicesThreat (one floor at 0 on each sum), on remembered counts when a view serves.
		(int EnemyUnit, int EnemyBase) NearbyEnemyThreat(int index)
		{
			if (enemyView != null)
			{
				enemyView.Nearby(index, out var unit, out var enemyBase);
				return (unit, enemyBase);
			}

			var (_, engineUnit, engineBase) = resourceMapModule.GetNearbyIndicesThreat(index);
			return (engineUnit, engineBase);
		}
		bool limitsRechecked;

		BotLimits botLimits;
		int harvesterLimit;
		int harvesterValueLimit; // HVCAP-01: cached with harvesterLimit (0 = off)
		IBotScaleTargets[] scaleTargets;

		// BU_harvester_logistics state (unused while the switch is off).
		IBotRegionThreatProvider[] threatProviders;
		readonly Dictionary<Actor, BotCooldown> lastReassignCooldown = [];
		readonly HashSet<Actor> evacuatedHarvesters = [];
		int logisticsShortfall;
		bool logisticsScanned;

		public HarvesterBotModuleCA(Actor self, HarvesterBotModuleCAInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
			unitCannotBeOrdered = a => a.Owner != self.Owner || a.IsDead || !a.IsInWorld || a.Info.HasTraitInfo<BaseSpawnerSlaveInfo>();
			refineries = new ActorIndex.OwnerAndNamesAndTrait<BuildingInfo>(world, info.RefineryTypes, player);
			harvestersIndex = new ActorIndex.OwnerAndNamesAndTrait<HarvesterInfo>(world, info.HarvesterTypes, player);
			YuriHarvCountInit(info); // YURI-HARV-COUNT-01: the producer set, derived once per ruleset at load
			IncomeEdgeInit(info); // HARV-VALUE-02: the per-type values (after YuriHarvCountInit: it reads the spawner refinery set)
			decisionHub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			decisionHub?.RegisterDecisionSource(this, player);
		}

		protected override void Created(Actor self)
		{
			requestUnitProduction = self.Owner.PlayerActor.TraitsImplementing<IBotRequestUnitProduction>().ToArray();
			harvesterCounts = self.Owner.PlayerActor.TraitsImplementing<IBotHarvesterCounts>().ToArray();
		}

		protected override void TraitEnabled(Actor self)
		{
			resourceLayer = world.WorldActor.TraitOrDefault<IResourceLayer>();
			claimLayer = world.WorldActor.TraitOrDefault<ResourceClaimLayer>();

			botLimits = self.TraitsImplementing<BotLimits>().FirstEnabledTraitOrDefault();
			if (botLimits != null)
			{
				harvesterLimit = botLimits.Info.HarvesterLimit;
				harvesterValueLimit = botLimits.Info.HarvesterValueLimit;
			}

			limitsRechecked = false;

			// Avoid all AIs scanning for idle harvesters on the same tick, randomize their initial scan delay.
			var idleDelay = BotRng.For(player, nameof(HarvesterBotModuleCA)).Next(Info.ScanForIdleHarvestersInterval, Info.ScanForIdleHarvestersInterval * 2);
			var lowEffectDelay = BotRng.For(player, nameof(HarvesterBotModuleCA)).Next(Info.ScanForLowEffectHarvestersInterval);
			var tick = world.WorldTick;
			scanForIdleHarvestersCooldown = HarvesterScanCooldown.StartInitial(tick, idleDelay);
			scanForLowEffectHarvestersCooldown = HarvesterScanCooldown.StartInitial(tick, lowEffectDelay);
			scanForEnoughHarvestersCooldown = HarvesterScanCooldown.StartInitial(tick, Info.ProduceHarvestersInterval);
		}

		public void WorldLoaded(World w, WorldRenderer wr)
		{
			if (resourceLayer != null)
			{
				foreach (var cell in w.Map.AllCells)
				{
					var resource = resourceLayer.GetResource(cell);
					if (resource.Type != null)
						resourceTypesByCell.Add(cell, resource.Type);
				}

				if (Info.HarvesterKnownOre01 && !ablateKnownOre.Off(player, AblationIds.HarvesterKnownOre01))
				{
					visibleOre = new SortedSet<CPos>(Comparer<CPos>.Create((a, b) => a.Bits.CompareTo(b.Bits)));
					foreach (var cell in resourceTypesByCell.Keys)
						if (player.Shroud.IsVisible(cell))
							visibleOre.Add(cell);

					player.Shroud.OnShroudChanged += OreSightChanged;
				}

				resourceLayer.CellChanged += ResourceCellChanged;
			}

			IncomeEdgeWorldLoaded(w); // HARV-VALUE-02: the fields and the miner locomotor, at load
			HarvSafeWorldLoaded(); // HARV-SAFE-01: the mean cell value, at load
		}

		void ResourceCellChanged(CPos cell, string resourceType)
		{
			if (resourceType == null)
				resourceTypesByCell.Remove(cell);
			else
				resourceTypesByCell[cell] = resourceType;

			if (visibleOre != null && player.Shroud.IsVisible(cell))
			{
				if (resourceType == null)
					visibleOre.Remove(cell);
				else
					visibleOre.Add(cell);
			}
		}

		void IBotTick.BotTick(IBot bot)
		{
			respondToAttackCooldown--;
			var tick = BotVisitClock.Of(bot).VisitTick;

			// LC4: the BotLimits cached in TraitEnabled can predate the tier condition (BotLimitsResolver).
			if (!limitsRechecked)
			{
				botLimits = BotLimitsResolver.Recheck(player, botLimits, nameof(HarvesterBotModuleCA));
				harvesterLimit = botLimits?.Info.HarvesterLimit ?? 0;
				harvesterValueLimit = botLimits?.Info.HarvesterValueLimit ?? 0;
				limitsRechecked = true;
			}

			if (ResourceScanEmpty())
			{
				var elapsed = BotVisitClock.Of(bot).Elapsed;
				HarvesterScanCooldown.Freeze(ref scanForIdleHarvestersCooldown, elapsed);
				HarvesterScanCooldown.Freeze(ref scanForLowEffectHarvestersCooldown, elapsed);
				HarvesterScanCooldown.Freeze(ref scanForEnoughHarvestersCooldown, elapsed);
				return;
			}

			if (firstTick)
			{
				resourceMapModule = bot.Player.PlayerActor.TraitsImplementing<ResourceMapBotModule>().FirstOrDefault(t => t.IsTraitEnabled());
				firstTick = false;
			}

#if CAMEO_DEV_LOGGING
			SpawnerEconomyRow(world.WorldTick); // YURI-HARV-COUNT-01, DEV only
#endif

			// HARV-LOSS-01: the rebuy hold's dock-side moves (one per truck per hold) and its release, before the idle scan.
			HarvRebuyHoldTick(bot);

			// HARV-HIT-FAR-GUARD-01: a flight may start when a raid is seen heading for a field.
			HarvFleeLook(bot);

			// Find idle harvesters and give them orders:
			// PERF: FindNextResource is expensive, so only perform one search per tick.
			var searchedForResources = false;
			while (!searchedForResources && harvestersNeedingOrders.TryPop(out var hno))
				searchedForResources = HarvestIfAble(bot, hno);

			if (HarvesterScanCooldown.IsDue(scanForIdleHarvestersCooldown, tick))
			{
				FindIdleHarvester();
				HarvesterScanCooldown.Reload(ref scanForIdleHarvestersCooldown, tick, Info.ScanForIdleHarvestersInterval);
			}

			if (HarvesterScanCooldown.IsDue(scanForLowEffectHarvestersCooldown, tick))
			{
				HarvesterScanCooldown.Reload(ref scanForLowEffectHarvestersCooldown, tick, Info.ScanForLowEffectHarvestersInterval);
				if (resourceMapModule != null)
				{
					if (Info.UseHarvesterLogistics)
						RebalanceHarvesterPool(bot);
					else
						FindAndOrderLowEffectHarvesterOnResourceMap(bot);
				}
			}

			HarvReturnTick(bot, searchedForResources);

			var supplyChanged = false;
			if (requestUnitProduction.FirstEnabledTraitOrDefault() is UnitBuilderBotModuleCA supply && supply.HarvRequestEventOn)
			{
				var revision = supply.HarvSupplyRevision;
				supplyChanged = harvSupplyRevision != revision;
				harvSupplyRevision = revision;
			}

			if (HarvesterScanCooldown.IsDue(scanForEnoughHarvestersCooldown, tick) || supplyChanged)
			{
				ProduceHarvesters(bot);
				HarvesterScanCooldown.Reload(ref scanForEnoughHarvestersCooldown, tick, Info.ProduceHarvestersInterval);
			}
		}

		void FindIdleHarvester()
		{
			var toRemove = harvesters.Keys.Where(unitCannotBeOrdered).ToList();
			foreach (var a in toRemove)
				harvesters.Remove(a);

			// Find new harvesters
			// TODO: Look for a more performance-friendly way to update this list
			var newHarvesters = world.ActorsHavingTrait<Harvester>().Where(a => !unitCannotBeOrdered(a) && !harvesters.ContainsKey(a));
			foreach (var a in newHarvesters)
				harvesters[a] = new HarvesterTraitWrapper(a);

			harvestersNeedingOrders.Clear();
			foreach (var h in harvesters)
				harvestersNeedingOrders.Push(h.Value);
		}

#if CAMEO_DEV_LOGGING
		readonly HarvesterStream harvesterStream = new();
#endif

		// CONSOLIDATE-03 P9 (a), DEV only: the equivalence hash of the module's harvester-need decision (HV-PLAN-STREAM, site 1).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HarvesterObserved(int live, int queued, int refineries, int need, HarvesterVerdict verdict)
		{
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				harvesterStream.Observe(world.WorldTick, player.ClientIndex, HarvesterPlan.SiteModule, live, queued, refineries, need, (int)verdict);
#endif
		}

		public string ModuleId => "harvester";

		// Every record carries the seat: the player's index in world.Players, the index the header seat record writes.
		int Seat => Array.IndexOf(world.Players, player);

		public void DescribeSwitches(IBotDecisionSink sink, int tick)
		{
			if (!sink.Enabled)
				return;

			WriteSwitch(sink, tick, "UseHarvesterLogistics", Info.UseHarvesterLogistics ? "on" : "off");
			WriteSwitch(sink, tick, "HarvesterRefineryValueCap", HarvRefineryCapOn ? "on" : "off");
			WriteSwitch(sink, tick, "HarvesterCountByTrait", HarvCountByTraitOn ? "on" : "off");
			WriteSwitch(sink, tick, "HarvIncomeEdge", IncomeEdgeOn ? "on" : "off");
			WriteSwitch(sink, tick, "HarvesterValueTarget", ValueTargetOn ? "on" : "off");
			WriteSwitch(sink, tick, "HarvesterSafety", HarvSafeOn ? "on" : "off");
			WriteSwitch(sink, tick, "HarvestersPerRefinery", Info.HarvestersPerRefinery.ToString(CultureInfo.InvariantCulture));
			WriteSwitch(sink, tick, "MaxHarvesters", Info.MaxHarvesters.ToString(CultureInfo.InvariantCulture));
			WriteSwitch(sink, tick, "AdditionalHarvesters", Info.AdditionalHarvesters.ToString(CultureInfo.InvariantCulture));
		}

		public void DescribeState(IBotDecisionSink sink, int tick)
		{
			if (!sink.Enabled)
				return;

			sink.Commit(BotDecisionLine.Begin("state", tick, ModuleId)
				.Int("seat", Seat)
				.Int("tracked_harvesters", harvesters.Count)
				.Int("harvester_limit", harvesterLimit)
				.Int("value_limit", harvesterValueLimit)
				.Int("logistics_shortfall", logisticsShortfall)
				.Bool("logistics_scanned", logisticsScanned));
		}

		// BOT-DECISION-LOG-01: the last state verdict logged (cap hold or skipped request). A repeat of it is not logged again;
		// a harvester request resets it, so the next hold is logged as a change.
		string lastHarvesterVerdict;

#if CAMEO_DEV_LOGGING
		/// <summary>CRAWL-FIX-E X5 (crawl_refinery_follow, DEV only, read by the planner's follow row): the latest harvester verdict row is a value-cap hold.</summary>
		public bool CapHoldLatest => lastHarvesterVerdict == "harvester_cap_hold";
#endif
		AblationLatch ablateHarvesterSingleOwner; // UBA-HARV-01 row harvester_single_owner (no provider = switch active)
#if CAMEO_DEV_LOGGING
		bool harvestAblationIgnoredLogged; // L1: one line per game when the row is ablated on a migrated lane
#endif

		// HARV-CAP-01: the cap by standing refineries. The four values of the last evaluation go on every harvester decision line while the row is on.
		AblationLatch ablateHarvRefineryCap;
		IBotLearnedKnobs harvCapKnobs;
		bool harvCapKnobsResolved;
		bool harvCapEvaluated;
		int harvCapLast, harvCapValueLast, harvCapStandingLast, harvCapPerRefineryLast;
		bool HarvRefineryCapOn => Info.HarvesterRefineryValueCap && !ablateHarvRefineryCap.Off(player, AblationIds.HarvRefineryCap);

		// The learned value per standing refinery (HARV-CAP-01 and HARV-VALUE-TARGET-01 read the same knob here).
		int HarvesterValuePerRefineryNow()
		{
			if (!harvCapKnobsResolved)
			{
				harvCapKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				harvCapKnobsResolved = true;
			}

			return RefineryLearn.Resolve(harvCapKnobs, HarvesterRefineryCap.Knob, Info.HarvesterValuePerRefinery,
				HarvesterRefineryCap.MinPerRefinery, HarvesterRefineryCap.MaxPerRefinery);
		}

		// True = one more harvester may be requested. The hold is recorded here (change only, like the other holds); a request is recorded by RequestNeeded.
		bool RefineryValueCapAdmits(int numHarvesters, int limit)
		{
			var perRefinery = HarvesterValuePerRefineryNow();
			var standing = refineries.Actors.Count(a => !a.IsDead && a.IsInWorld);
			var cap = HarvesterRefineryCap.Cap(perRefinery, standing);

			// Every own actor with the Harvester trait counts, whatever its name, at its build cost.
			// ActorsHavingTrait walks the Harvester trait list only (all players), not the world, and this runs once per ProduceHarvesters interval; no own-and-trait
			// index exists (ActorIndex is name-keyed), so the read stays as it is (Haiku nit on 6ede287e, noted).
			// YURI-HARV-COUNT-01 (USER 12-18): with the row on a spawned slave is free (never counted), and a standing spawner refinery fills its own slot at
			// the full value per refinery, so only the other refineries leave room for bought harvesters.
			var countByTrait = HarvCountByTraitOn;
			var live = 0;
			var liveValue = 0;
			foreach (var a in world.ActorsHavingTrait<Harvester>())
			{
				if (a.Owner != player || a.IsDead || (countByTrait && a.Info.HasTraitInfo<BaseSpawnerSlaveInfo>()))
					continue;

				live++;
				liveValue += a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			}

			if (countByTrait)
			{
				var spawnerRefineries = OwnSpawnerRefineries();
				live += spawnerRefineries;
				liveValue = (int)Math.Min(int.MaxValue, liveValue + (long)spawnerRefineries * perRefinery);
			}

			var nextInfo = countByTrait ? BuildableHarvesterProduct() : AIUtils.GetBuildableInfoByCommonName(Info.HarvesterTypes, player); // YURI-HARV-COUNT-01 F3
			var nextCost = nextInfo?.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

			// Queued harvesters count when the unit builder reports them (row hv_module_counts_queued); no answer = 0.
			var queued = 0;
			foreach (var counts in harvesterCounts)
			{
				if (counts.TryGetQueued(out var q))
				{
					queued = Math.Max(0, q);
					break;
				}
			}

			harvCapEvaluated = true;
			harvCapLast = cap;
			harvCapValueLast = liveValue + queued * nextCost;
			harvCapStandingLast = standing;
			harvCapPerRefineryLast = perRefinery;

			var verdict = HarvesterRefineryCap.Verdict(live, queued, cap, liveValue, queued * nextCost, nextCost);
			if (HarvesterRefineryCap.Admits(verdict))
				return true;

			RecordHarvesterChange("harvester_cap_hold", verdict, numHarvesters, limit);
			return false;
		}

		void RecordHarvesterChange(string decision, string reason, int live, int limit)
		{
			if (lastHarvesterVerdict == decision)
				return;

			lastHarvesterVerdict = decision;
			RecordHarvesterDecision(decision, reason, live, limit);
		}

		// BOT-DECISION-LOG-01: the value-cap verdict of ProduceHarvesters, with the same answer as HarvesterValueCap.MayProduce.
		bool MayProduceRecorded(int numHarvesters, int limit, int maxHarvesters, int valueLimit, int valueNow, int nextCost)
		{
			if (HarvesterValueCap.MayProduce(numHarvesters, limit, maxHarvesters, valueLimit, valueNow, nextCost))
				return true;

			RecordHarvesterChange("harvester_cap_hold", "limit_or_value_cap", numHarvesters, limit);
			return false;
		}

		// BOT-DECISION-LOG-01: whether the harvester request goes out now (the old unit-builder check), recorded either way.
		bool RequestNeeded(IBotRequestUnitProduction unitBuilder, IBot bot, string item, int numHarvesters, int limit)
		{
			if (unitBuilder.RequestedProductionCount(bot, item) == 0)
			{
				lastHarvesterVerdict = null;
				RecordHarvesterDecision("harvester_request", "count_below_need", numHarvesters, limit);
#if CAMEO_DEV_LOGGING
				RecordHarvesterRequestDetail(item);
#endif
				return true;
			}

			RecordHarvesterChange("harvester_request_skipped", "already_requested", numHarvesters, limit);
			return false;
		}

#if CAMEO_DEV_LOGGING
		// TODO(N1, review follow-up): the counts below hard-code the Yuri actor names
		// (yuri_slaveminer, yuri_slaveminer_deployed, yrslav). Replace them with a trait-based
		// classification (Harvester/Mobile/Transforms) in a follow-up row; the field names
		// stay as they are so the diagnostics test keeps pinning the same output.
		void RecordHarvesterRequestDetail(string item)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			var mobile = 0;
			var deployed = 0;
			foreach (var actor in world.ActorsHavingTrait<Transforms>())
			{
				if (actor.Owner != player || actor.IsDead || !actor.IsInWorld)
					continue;

				if (actor.Info.Name == "yuri_slaveminer")
					mobile++;
				else if (actor.Info.Name == "yuri_slaveminer_deployed")
					deployed++;
			}

			var workers = world.ActorsHavingTrait<Harvester>()
				.Count(a => a.Owner == player && !a.IsDead && a.IsInWorld && a.Info.Name == "yrslav");
			var candidates = world.ActorsWithTrait<ProductionQueue>()
				.Where(a => a.Actor.Owner == player && a.Trait.Enabled)
				.SelectMany(a => a.Trait.BuildableItems())
				.Where(a => Info.HarvesterTypes.Contains(a.Name))
				.Select(a => a.Name).Distinct().OrderBy(a => a, StringComparer.Ordinal);
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat).Str("decision", "harvester_request_detail")
				.Str("selected", item).Str("candidates", string.Join(",", candidates))
				.Int("yuri_mobile", mobile).Int("yuri_deployed", deployed).Int("yuri_workers", workers));
		}
#endif

		void RecordHarvesterDecision(string decision, string reason, int live, int limit)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			var line = BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", decision)
				.Str("reason", reason)
				.Int("live", live)
				.Int("limit", limit)
				.Int("value_limit", harvesterValueLimit);

			// HARV-CAP-01: what the cap by standing refineries saw at its last evaluation.
			if (harvCapEvaluated && HarvRefineryCapOn)
				line.Int("refinery_cap", harvCapLast)
					.Int("harvester_value", harvCapValueLast)
					.Int("standing_refineries", harvCapStandingLast)
					.Int("value_per_refinery", harvCapPerRefineryLast);

			decisionHub.Decisions.Commit(line);
		}

		void WriteSwitch(IBotDecisionSink sink, int tick, string name, string value)
		{
			sink.Commit(BotDecisionLine.Begin("switch", tick, "harvester")
				.Int("seat", Seat)
				.Str("name", name)
				.Str("value", value));
		}

		protected void ProduceHarvesters(IBot bot)
		{
			// Less harvesters than refineries - build a new harvester
			var unitBuilder = requestUnitProduction.FirstEnabledTraitOrDefault();
			if (unitBuilder != null && Info.HarvesterTypes.Count > 0)
			{
				var numHarvesters = AIUtils.CountActorByCommonName(harvestersIndex);

				// YURI-HARV-COUNT-01 F1 (USER 12-18): every own Harvester-trait actor counts whatever its buildability, except spawned slaves; a standing spawner
				// refinery fills its own quota (a miner is a refinery and its harvesters in one unit; a lost slave is no shortfall).
				var countByTrait = HarvCountByTraitOn;
				if (countByTrait)
					numHarvesters = CountOwnHarvesters(Info.HarvestersPerRefinery);

				// Scale targets (DESIGN 19.10): an enabled provider's harvester target replaces BotLimits.HarvesterLimit and
				// the module's fixed MaxHarvesters; without one both apply unchanged.
				var limit = harvesterLimit;
				var maxHarvesters = Info.MaxHarvesters;
				scaleTargets ??= player.PlayerActor.TraitsImplementing<IBotScaleTargets>().ToArray();
				if (scaleTargets.TryTarget("harvester", out var scaledLimit))
				{
					limit = scaledLimit;
					maxHarvesters = int.MaxValue;
				}

				// HVCAP-01: value cap, evaluated after the ScaleTargets branch above so a provider target cannot bypass it.
				// Off (0) computes nothing extra. On: refuse when live harvester cost + the next harvester's cost exceeds the cap.
				var valueNow = 0;
				var nextCost = 0;
				if (!HarvRefineryCapOn && HarvesterValueCap.Active(harvesterValueLimit))
				{
					valueNow = HarvesterValueCap.Sum(harvestersIndex.Actors.Where(a => !a.IsDead)
						.Select(a => a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0));
					var nextInfo = AIUtils.GetBuildableInfoByCommonName(Info.HarvesterTypes, player);
					nextCost = nextInfo?.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				}

				// HARV-CAP-01: with the row on, the cap by standing refineries is the one production gate. USER rule (2026-11-08, confirmed 2026-12-06): harvesters are
				// limited by VALUE, never by count. So `limit` (BotLimits.HarvesterLimit, or the ScaleTargets "harvester" target when a provider answers) and MaxHarvesters
				// do NOT gate here, exactly as under HarvesterValueLimit (HarvesterValueCap.MayProduce). They are still passed on for the decision log.
				// HARV-VALUE-TARGET-01: with the row on and a plain refinery standing the demanded value is the one test, for the cap and for the need.
				var byValue = TryValueDemand(out var valueDemand);
				if (byValue)
				{
					if (!ValueDemandAdmits(valueDemand, numHarvesters, limit))
						return;
				}
				else if (HarvRefineryCapOn)
				{
					if (!RefineryValueCapAdmits(numHarvesters, limit))
						return;
				}
				else if (!MayProduceRecorded(numHarvesters, limit, maxHarvesters, harvesterValueLimit, valueNow, nextCost))
					return;

				bool harvCountTooLow;
				if (Info.UseHarvesterLogistics)
				{
					// SPEC Part B §6: produce only when the pool provably cannot cover demand —
					// fewer harvesters than refineries (an unmet minimum before/without a scan) or the
					// last rebalance left deficit no safe-route pool unit could fill (safe-route
					// reachability included). Caps above are unchanged.
					harvCountTooLow = numHarvesters < AIUtils.CountActorByCommonName(refineries)
						|| (logisticsScanned && logisticsShortfall > 0);
				}
				else
				{
					// CONSOLIDATE-03 P9 (a): the ONE comparison (HarvesterPlan). (b) hv_module_counts_queued: the unit builder's queued harvesters count as present;
					// no answer (row off, no builder) = countQueued false = the old formula.
					var refineryCount = AIUtils.CountActorByCommonName(refineries);
					var queuedHarvesters = 0;
					var countQueued = false;
					foreach (var counts in harvesterCounts)
						if (counts.TryGetQueued(out queuedHarvesters))
						{
							countQueued = true;
							break;
						}

					harvCountTooLow = HarvesterPlan.ModuleTooLow(numHarvesters, queuedHarvesters, refineryCount, Info.HarvestersPerRefinery, Info.AdditionalHarvesters, countQueued);
					harvCountTooLow |= byValue;
					HarvesterObserved(numHarvesters, queuedHarvesters, refineryCount, HarvesterPlan.ModuleNeed(refineryCount, Info.HarvestersPerRefinery, Info.AdditionalHarvesters), HarvesterPlan.ModuleVerdict(harvCountTooLow));
				}

				if (harvCountTooLow)
				{
					// YURI-HARV-COUNT-01 F3: with the row on only a listed harvester an own queue can build now; none = no request (a miner is never bought here).
					var harvInfo = countByTrait ? BuildableHarvesterProduct() : AIUtils.GetBuildableInfoByCommonName(Info.HarvesterTypes, player);
					if (harvInfo == null && countByTrait)
						RecordHarvesterChange("harvester_request_skipped", "no_buildable_harvester", numHarvesters, limit);
					else if (harvInfo != null && RequestNeeded(unitBuilder, bot, harvInfo.Name, numHarvesters, limit))
						unitBuilder.RequestUnitProduction(bot, harvInfo.Name);
				}
			}
		}

		void FindAndOrderLowEffectHarvesterOnResourceMap(IBot bot)
		{
			RefreshEnemyView();
			CPos? worstEffectIndice = null;
			var worstEffectHarvesterCount = int.MaxValue;

			var valueCap = HarvIndiceValueOn;
			var norm = valueCap ? HarvesterValuePerRefineryNow() : 0;
			var areaRefineries = valueCap ? HarvIndiceRefineryCounts() : null;
			var occupants = valueCap ? HarvIndiceCheapestOccupants() : null;
			var lackHarvesterIndices = new List<(int Attraction, int LackHarvs, CPos ResoueceCenter, int HarvCount, int OreCells, int2 Region)>();

			/*
			 * indiceSideLengthSquare (which is equal to indiceSideLength * indiceSideLength) is used as the basic unit to calculate the attraction of a candidate,
			 * we compare the attraction on the same scale on different factors, such as ally refinery within range or threats nearby.
			 * Note: this function requires an enabled resourceMapModule.
			 */

			var indiceSideLengthSquare = resourceMapModule.GetIndiceSideLength() * resourceMapModule.GetIndiceSideLength();

			for (var i = 0; i < resourceMapModule.GetIndicesLength(); i++)
			{
				var baseIndice = resourceMapModule.GetIndice(i);
				FieldOre(baseIndice, out var fieldCells, out var fieldCentre);

				// Initial attraction is indiceSideLengthSquare >> 5
				var attraction = indiceSideLengthSquare >> 5;

				attraction += fieldCells - baseIndice.PlayerHarvetserCount * Info.ResourceCellsPerHarvester;

				var lackHarvs = attraction > 0 ? attraction / Info.ResourceCellsPerHarvester : (attraction == 0 && fieldCells > 0 ? 1 : -1);

				// Reduce the attraction of resource cells count
				attraction >>= 1;

				if (baseIndice.PlayerRefineryCount <= 0 && lackHarvs > 0)
					lackHarvs = 1;

				// If there is enemy in indice, reduce attraction by indiceSideLengthSquare << 4
				// If there is enemy in the nearby indices. reduce attraction by indiceSideLengthSquare >> 5 (equals to initial attraction)
				if (IndiceHasEnemy(baseIndice, i))
					attraction -= indiceSideLengthSquare << 4;
				else
				{
					var (nearbyEnemy, nearbyEnemyBase) = NearbyEnemyThreat(i);
					if (nearbyEnemyBase + nearbyEnemy > 0)
						attraction -= indiceSideLengthSquare >> 5;
				}

				if (baseIndice.PlayerRefineryCount > 0)
					attraction += indiceSideLengthSquare;

				// Cameo (field spread): an indice at/over MaxHarvestersPerResourceIndice is saturated —
				// it must not attract more harvesters even when its resource cells still "lack" some,
				// and a beyond-cap surplus counts toward worst-effect so the surplus is pushed out
				// to lacking indices below.
				var saturated = !valueCap && HarvesterFieldCap.Saturated(baseIndice.PlayerHarvetserCount, Info.MaxHarvestersPerResourceIndice);
				var surplusHarvs = valueCap
					? Math.Max(0, baseIndice.PlayerHarvetserCount - HarvesterFieldCap.ByValue(norm, areaRefineries.GetValueOrDefault(baseIndice.IndiceIndex), occupants.GetValueOrDefault(baseIndice.IndiceIndex, int.MaxValue), fieldCells))
					: HarvesterFieldCap.Surplus(baseIndice.PlayerHarvetserCount, Info.MaxHarvestersPerResourceIndice);

				// HARV-SAFE-01: the rebuild cost lost on a field comes off its attraction; an unsafe field takes no harvester and gives up its own.
				var unsafeField = false;
				if (HarvSafeOn)
				{
					attraction -= HarvLossCells(baseIndice);
					unsafeField = IndiceUnsafe(baseIndice);
				}

				if (!saturated && !unsafeField && fieldCells > 0 && attraction > 0 && lackHarvs > 0)
					lackHarvesterIndices.Add((attraction, lackHarvs, fieldCentre, baseIndice.PlayerHarvetserCount, fieldCells, baseIndice.IndiceIndex));

				var effectiveLack = surplusHarvs > 0 ? Math.Min(lackHarvs, -surplusHarvs) : lackHarvs;
				if (unsafeField)
					effectiveLack = HarvSafeCA.Lack(effectiveLack, baseIndice.PlayerHarvetserCount, true);
				if (effectiveLack < worstEffectHarvesterCount && effectiveLack < 0)
				{
					worstEffectHarvesterCount = effectiveLack;
					worstEffectIndice = baseIndice.IndiceCenter;
				}
			}

			if (worstEffectIndice == null)
				return;

			var harvestersCanAssign = -worstEffectHarvesterCount;

			// Try to find a new resource patch for the worst effect harvester
			var searchRadius = resourceMapModule.GetIndiceScanRadius();

			var harvesters = world.FindActorsInCircle(world.Map.CenterOfCell(worstEffectIndice.Value), WDist.FromCells(searchRadius))
				.Where(a => a.Owner == player && !a.IsDead && a.IsInWorld && resourceMapModule.Info.HarvesterTypes.Contains(a.Info.Name)).ToList();

			var pathDistanceSquareFactor = resourceMapModule.GetIndiceRowCount() * resourceMapModule.GetIndiceRowCount()
					+ resourceMapModule.GetIndiceColumnCount() * resourceMapModule.GetIndiceColumnCount();

			harvestersCanAssign = Math.Min(harvestersCanAssign, harvesters.Count - 1);
			if (harvestersCanAssign > 0)
			{
				foreach (var (_, lackHarvs, resourceCenter, harvCount, oreCells, region) in
					lackHarvesterIndices.OrderByDescending(d => d.Attraction - (harvesters[0].Location - d.ResoueceCenter).LengthSquared / pathDistanceSquareFactor))
				{
					if (harvestersCanAssign <= 0)
						break;

					// Cameo (field spread): a receiving indice only takes up to its own cap
					// headroom — the fix must not recreate the pile on the next field.
					var needHarvs = valueCap ? Math.Min(lackHarvs, Math.Max(0, oreCells - harvCount))
						: HarvesterFieldCap.Need(lackHarvs, harvCount, Info.MaxHarvestersPerResourceIndice);
					var assigned = 0;

					var nearbyResources = world.Map.FindTilesInAnnulus(resourceCenter, 0, resourceMapModule.GetIndiceScanRadius())
					.Where(c => ValuableOreCell(c)
					&& (!valueCap || resourceMapModule.FindClosestIndiceFromCPos(c)?.IndiceIndex == region)
					&& (harvesters[0].Location - resourceCenter).LengthSquared >= (c - harvesters[0].Location).LengthSquared).ToArray();

					if (nearbyResources.Length <= 0 || needHarvs <= 0)
						continue;

					var usedHarvs = new HashSet<Actor>();
					foreach (var harv in harvesters)
					{
						if (needHarvs <= 0 || harvestersCanAssign <= 0)
							break;

						if (valueCap && harvCount + assigned >= HarvesterFieldCap.ByValue(norm, areaRefineries.GetValueOrDefault(region), HarvesterValueOf(harv.Info.Name), oreCells))
							continue;

						var parach = harv.TraitOrDefault<Parachutable>();
						if (parach != null && parach.IsInAir)
						{
							harvestersCanAssign--;
							usedHarvs.Add(harv);
							continue;
						}

						var mobile = harv.TraitOrDefault<Mobile>();
						if (mobile != null)
						{
							var tcell = nearbyResources.Random(BotRng.For(player, nameof(HarvesterBotModuleCA)));
							if (mobile.PathFinder.PathMightExistForLocomotorBlockedByImmovable(mobile.Locomotor, harv.Location, tcell))
							{
								// Only a unit that was ordered counts as moved: a unit whose Harvest lease was refused is another module's for now, so the
								// scan takes the next harvester instead of ending one short.
								if (HarvestOrderMayIssue(harv))
								{
									bot.QueueOrder(new Order("Harvest", harv, Target.FromCell(world, tcell), false));
									assigned++;
									needHarvs--;
									harvestersCanAssign--;
									usedHarvs.Add(harv);
								}
							}
							else
							{
								if (needHarvs > 1)
									needHarvs = 1;
								else
									break;
							}
						}
						else
						{
							if (HarvestOrderMayIssue(harv))
							{
								bot.QueueOrder(new Order("Harvest", harv, Target.FromCell(world, nearbyResources.Random(BotRng.For(player, nameof(HarvesterBotModuleCA)))), false));
								assigned++;
								needHarvs--;
								harvestersCanAssign--;
								usedHarvs.Add(harv);
							}
						}
					}

					harvesters.RemoveAll(usedHarvs.Contains);
				}
			}
		}

		// BU_harvester_logistics (SPEC_2026-10-05_econ_logistics Part B). One owner, integer math, indice order then
		// lowest ActorID on every tie — deterministic and fog-honest (indices and remembered threat only).
		void RebalanceHarvesterPool(IBot bot)
		{
			var indexCount = resourceMapModule.GetIndicesLength();
			if (indexCount == 0)
				return;

			RefreshEnemyView();
			threatProviders ??= player.PlayerActor.TraitsImplementing<IBotRegionThreatProvider>().ToArray();
			var leases = BotUnitLeases.Of(player);
			var owner = nameof(HarvesterBotModuleCA);
			var now = world.WorldTick;

			var cellsPerHarvester = Math.Max(1, Info.ResourceCellsPerHarvester);
			var cap = Info.MaxHarvestersPerResourceIndice;
			var valueCap = HarvIndiceValueOn;
			var norm = valueCap ? HarvesterValuePerRefineryNow() : 0;
			var areaRefineries = valueCap ? HarvIndiceRefineryCounts() : null;
			var indiceSideLengthSquare = resourceMapModule.GetIndiceSideLength() * resourceMapModule.GetIndiceSideLength();
			var pathDistanceSquareFactor = resourceMapModule.GetIndiceRowCount() * resourceMapModule.GetIndiceRowCount()
				+ resourceMapModule.GetIndiceColumnCount() * resourceMapModule.GetIndiceColumnCount();

			// Reservations and demand (§B1/B2). A refinery-served field keeps a regrowth-sized minimum;
			// any field may still attract pool units by resource cells per harvester.
			var indiceLookup = new Dictionary<int2, int>(indexCount);
			var cellsCount = new int[indexCount];
			var centers = new CPos[indexCount];
			var reserved = new int[indexCount];
			var unmetReservation = new int[indexCount];
			var deficit = new int[indexCount];
			var candidates = new List<(int Index, int Attraction)>();

			for (var i = 0; i < indexCount; i++)
			{
				var indice = resourceMapModule.GetIndice(i);
				indiceLookup[indice.IndiceIndex] = i;
				FieldOre(indice, out var fieldCells, out var fieldCentre);
				cellsCount[i] = fieldCells;
				centers[i] = fieldCentre;
				reserved[i] = indice.PlayerRefineryCount > 0
					? HarvesterLogistics.Reservation(fieldCells, cellsPerHarvester, cap)
					: 0;
				unmetReservation[i] = Math.Max(0, reserved[i] - indice.PlayerHarvetserCount);

				// Same attraction arithmetic as the classic scan.
				var attraction = indiceSideLengthSquare >> 5;
				attraction += fieldCells - indice.PlayerHarvetserCount * cellsPerHarvester;
				var lack = attraction > 0 ? attraction / cellsPerHarvester : (attraction == 0 && fieldCells > 0 ? 1 : -1);
				attraction >>= 1;

				if (indice.PlayerRefineryCount <= 0 && lack > 0)
					lack = 1;

				if (IndiceHasEnemy(indice, i))
					attraction -= indiceSideLengthSquare << 4;
				else
				{
					var (nearbyEnemy, nearbyEnemyBase) = NearbyEnemyThreat(i);
					if (nearbyEnemyBase + nearbyEnemy > 0)
						attraction -= indiceSideLengthSquare >> 5;
				}

				if (indice.PlayerRefineryCount > 0)
					attraction += indiceSideLengthSquare;

				deficit[i] = Math.Max(unmetReservation[i], Math.Max(0, lack));
				if (fieldCells > 0 && deficit[i] > 0 && attraction > 0)
					candidates.Add((i, attraction));
			}

			// Pool: per indice, in indice order, the tracked harvesters beyond its reservation (lowest ActorID first).
			var unitsAt = new List<Actor>[indexCount];
			foreach (var (actor, wrapper) in harvesters)
			{
				if (actor.IsDead || !actor.IsInWorld || wrapper.Mobile == null)
					continue;

				var indice = resourceMapModule.FindClosestIndiceFromCPos(actor.Location);
				if (indice == null || !indiceLookup.TryGetValue(indice.IndiceIndex, out var idx))
					continue;

				(unitsAt[idx] ??= new List<Actor>()).Add(actor);
			}

			var pool = new List<(int Indice, Actor Actor, Mobile Mobile)>();
			for (var i = 0; i < indexCount; i++)
			{
				var here = unitsAt[i];
				if (here == null)
					continue;

				here.Sort((a, b) => a.ActorID.CompareTo(b.ActorID));
				for (var u = reserved[i]; u < here.Count; u++)
				{
					var actor = here[u];
					var wrapper = harvesters[actor];
					pool.Add((i, actor, wrapper.Mobile));
				}
			}

			// Drop bookkeeping for harvesters no longer tracked; evacuees re-enter the pool only when free again.
			foreach (var a in lastReassignCooldown.Keys.Where(a => !harvesters.ContainsKey(a)).ToList())
				lastReassignCooldown.Remove(a);

			evacuatedHarvesters.RemoveWhere(a =>
				a.IsDead || !a.IsInWorld || !BotUnitLeases.IsClaimedByOther(leases, a, owner));

			// Allocate the pool (§B2/B3/B5): highest attraction per distance first; only safe routes; a re-routed
			// harvester holds a Harvest lease until the cooldown, then the lease is allowed to expire.
			var remaining = (int[])deficit.Clone();
			var incoming = valueCap ? new int[indexCount] : null;
			var scanRadius = resourceMapModule.GetIndiceScanRadius();
			foreach (var (indice, actor, mobile) in pool)
			{
				if (evacuatedHarvesters.Contains(actor))
					continue;

				if (lastReassignCooldown.TryGetValue(actor, out var cooldown)
					&& !HarvesterLogisticsCooldown.IsDue(cooldown, now))
					continue;

				if (BotUnitLeases.IsClaimedByOther(leases, actor, owner))
					continue;

				var ordered = candidates
					.Where(c => remaining[c.Index] > 0 && c.Index != indice)
					.OrderByDescending(c => c.Attraction - (actor.Location - centers[c.Index]).LengthSquared / pathDistanceSquareFactor);

				var probes = 0;
				foreach (var (index, _) in ordered)
				{
					if (probes >= Info.LogisticsRouteProbeMax)
						break;

					if (valueCap && resourceMapModule.GetIndice(index).PlayerHarvetserCount + incoming[index]
						>= HarvesterFieldCap.ByValue(norm, areaRefineries.GetValueOrDefault(resourceMapModule.GetIndice(index).IndiceIndex), HarvesterValueOf(actor.Info.Name), cellsCount[index]))
						continue;

					// Reservation deficits are obligations (the refinery's spreader minimum) and bypass the
					// churn margin; attraction-driven moves must beat the current field by it (§B5).
					if (unmetReservation[index] <= 0
						&& !HarvesterLogistics.MarginPasses(cellsCount[indice], cellsCount[index], Info.LogisticsReassignMarginPercent))
						continue;

					var targetRegion = valueCap ? resourceMapModule.GetIndice(index).IndiceIndex : default;
					var cells = world.Map.FindTilesInAnnulus(centers[index], 0, scanRadius)
						.Where(c => ValuableOreCell(c) && (!valueCap || resourceMapModule.FindClosestIndiceFromCPos(c)?.IndiceIndex == targetRegion))
						.OrderBy(c => (c - actor.Location).LengthSquared)
						.ThenBy(c => c.X).ThenBy(c => c.Y)
						.ToList();

					if (cells.Count == 0)
						continue;

					probes++;
					if (!RouteIsSafe(actor, mobile, cells[0], indiceLookup))
						continue;

					// UBA-LEASE-MIGRATE (row lease_mission_callers): a re-route to another field is a new mission under the Harvest lease the unit may already hold.
					if (!BotMissionLease.Begin(leases, actor, owner, BotLeasePurpose.Harvest, Info.LogisticsReassignCooldownTicks))
						continue;

					bot.QueueOrder(new Order("Harvest", actor, Target.FromCell(world, cells[0]), false));
					HarvReturnDestination(actor, cells[0], "logistics");
					AIUtils.BotDebug($"AI: Harvester {actor} re-routed to field at {cells[0]} (reservation {reserved[index]}, cells {cellsCount[index]})");
					remaining[index]--;
					if (valueCap)
						incoming[index]++;
					lastReassignCooldown[actor] = HarvesterLogisticsCooldown.Start(now, Info.LogisticsReassignCooldownTicks);
					break;
				}
			}

			logisticsShortfall = 0;
			foreach (var r in remaining)
				logisticsShortfall += r;

			logisticsScanned = true;
		}

		// §B3: a corridor is safe only when every sampled path cell has zero remembered threat and crosses no
		// index with enemy units or bases (and none of its neighbour indices report any either).
		bool RouteIsSafe(Actor actor, Mobile mobile, CPos targetCell, Dictionary<int2, int> indiceLookup)
		{
			OpenRA.Mods.CA.Traits.SafeRouteCA.CountPlain(actor.Owner);
#if CAMEO_DEV_LOGGING
			var routeStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			var path = mobile.PathFinder.FindPathToTargetCells(actor, actor.Location, new[] { targetCell }, BlockedByActor.Stationary);
#if CAMEO_DEV_LOGGING
			OpenRA.Mods.CA.Traits.SafeRouteCA.RecordSince(actor.Owner, "harvester_cell", routeStart);
#endif
			if (path.Count == 0)
				return false;

			var stride = Math.Max(1, Info.LogisticsRouteSampleCells);
			for (var p = 0; p < path.Count; p += stride)
				if (!RouteCellSafe(path[p], indiceLookup))
					return false;

			var last = path[path.Count - 1];
			if ((path.Count - 1) % stride != 0 && !RouteCellSafe(last, indiceLookup))
				return false;

			return true;
		}

		bool RouteCellSafe(CPos cell, Dictionary<int2, int> indiceLookup)
		{
			if (threatProviders.MergedThreatAt(cell) != 0)
				return false;

			var indice = resourceMapModule.FindClosestIndiceFromCPos(cell);
			if (indice == null || !indiceLookup.TryGetValue(indice.IndiceIndex, out var i))
				return true;

			if (IndiceHasEnemy(indice, i))
				return false;

			var (nearbyEnemy, nearbyEnemyBase) = NearbyEnemyThreat(i);
			return nearbyEnemy + nearbyEnemyBase <= 0;
		}

		// Returns true if FindNextResource was called.
		bool HarvestIfAble(IBot bot, HarvesterTraitWrapper h)
		{
			if (h.Actor.IsDead || !h.Actor.IsInWorld || h.Mobile == null)
				return false;

			// §B4: one owner per unit — never re-task a harvester another module leased (defence mid-evacuation).
			if (Info.UseHarvesterLogistics
				&& BotUnitLeases.IsClaimedByOther(BotUnitLeases.Of(player), h.Actor, nameof(HarvesterBotModuleCA)))
				return false;

			if (!h.Actor.IsIdle)
			{
				// Ignore this actor if FindAndDeliverResources is working fine or it is performing a different activity
				if (h.Actor.CurrentActivity is not FindAndDeliverResources act || !act.LastSearchFailed)
					return false;
			}

			if (h.NoResourcesCooldown > 0)
			{
				h.NoResourcesCooldown--;
				return false;
			}

			if (h.Parachutable != null && h.Parachutable.IsInAir)
				return false;

			// Tell the idle harvester to quit slacking:
			var newSafeResourcePatch = FindNextResource(h.Actor, h);
			AIUtils.BotDebug($"AI: Harvester {h.Actor} is idle. Ordering to {newSafeResourcePatch} in search for new resources.");
			switch (HarvesterIdleOrder.StepFor(newSafeResourcePatch.Type != TargetType.Invalid, () => HarvestOrderMayIssue(h.Actor)))
			{
				case HarvesterIdleOrder.Step.Order:
					bot.QueueOrder(new Order("Harvest", h.Actor, newSafeResourcePatch, false));
					HarvReturnDestination(h.Actor, newSafeResourcePatch, "idle");
					break;
				case HarvesterIdleOrder.Step.NoResource:
					h.NoResourcesCooldown = Info.ScanIntervalMultiplerWhenNoResources;
					break;
			}

			return true;
		}

		Target FindNextResource(Actor actor, HarvesterTraitWrapper harv)
		{
			// Prefer resource nearby to the nearest drop off point, otherwise scan from the current location.
			var scanFromActor = harv.DockClientManager.ClosestDock(null, ignoreOccupancy: true)?.Actor ?? actor;
			Dictionary<CPos, int> valueFallback = null;

			ResolveTeamMemory();
			var known = KnownOre();
			var targets = known != null
				? HarvestCells(known)
					.Where(pair => harv.Harvester.Info.Resources.Contains(pair.Value) && claimLayer.CanClaimCell(actor, pair.Key))
					.Select(pair => pair.Key)
				: resourceTypesByCell
				.Where(kvp =>
					harv.Harvester.Info.Resources.Contains(kvp.Value) &&
					claimLayer.CanClaimCell(actor, kvp.Key) &&
					CellOreKnown(kvp.Key))
				.Select(kvp => kvp.Key);

			if (HarvSafeReturnBOn && harvReturnOrders is { HasClosures: true } && !actor.Info.HasTraitInfo<BaseSpawnerSlaveInfo>())
				targets = targets.Where(c => ((IHarvestRegionPolicy)harvReturnOrders).Allows(actor, c));

			// Cameo (field spread): steer idle harvesters away from resource indices already at
			// MaxHarvestersPerResourceIndice. Falls back to the unfiltered set so a harvester is
			// never stranded idle when every field is saturated (or not indexed yet).
			if (HarvIndiceValueOn && resourceMapModule != null && resourceMapModule.GetIndicesLength() > 0)
			{
				var norm = HarvesterValuePerRefineryNow();
				var areaRefineries = HarvIndiceRefineryCounts();
				var price = HarvesterValueOf(actor.Info.Name);
				var homeRegion = resourceMapModule.FindClosestIndiceFromCPos(actor.Location);
				var admitted = new Dictionary<int2, bool>();
				var loads = new Dictionary<CPos, int>();
				var open = new List<CPos>();
				foreach (var cell in targets)
				{
					var region = resourceMapModule.FindClosestIndiceFromCPos(cell);
					var load = region == null ? int.MaxValue : HarvesterFieldCap.Load(region.PlayerHarvetserCount, region == homeRegion);
					loads.Add(cell, load);
					if (region == null)
						continue;

					if (!admitted.TryGetValue(region.IndiceIndex, out var allows))
					{
						allows = load < HarvesterFieldCap.ByValue(norm, areaRefineries.GetValueOrDefault(region.IndiceIndex), price, FieldCells(region));
						admitted.Add(region.IndiceIndex, allows);
					}

					if (allows)
						open.Add(cell);
				}

				// Keep the full set for fallback, even if an open field has no usable path.
				valueFallback = loads;
				targets = open;
			}
			else if (Info.MaxHarvestersPerResourceIndice > 0 && resourceMapModule != null && resourceMapModule.GetIndicesLength() > 0)
			{
				var unsaturatedTargets = targets
					.Where(c => !HarvesterFieldCap.Saturated(resourceMapModule.FindClosestIndiceFromCPos(c).PlayerHarvetserCount, Info.MaxHarvestersPerResourceIndice))
					.ToList();

				if (unsaturatedTargets.Count > 0)
					targets = unsaturatedTargets;
			}

			// HARV-SAFE-01: the cells of safe fields first; every cell when no field is safe.
			if (HarvSafeOn)
				targets = HarvSafeTargets(targets);

			var avoidanceCostForBin = new Dictionary<int2, int>();
			RefreshEnemyView();
			var binView = enemyView;
			var cellRadius = Info.HarvesterEnemyAvoidanceRadius.Length / 1024;
			var minCellCost = harv.Mobile.Locomotor.Info.TerrainSpeeds.Values.Min(ti => ti.Cost);
			var cellCostMultiplier = Info.HarvesterEnemyAvoidanceCostMultipler;

			static int2 CellToBin(CPos cell, int cellRadius)
			{
				return new int2(
					cell.X / cellRadius,
					cell.Y / cellRadius);
			}

			static int CalculateAvoidanceCostForBin(World world, int2 bin, int cellRadius, Actor actor, int minCellCost, int cellCostMultipler, IndiceEnemyView view)
			{
				// Row bwm_harvester_counts: the enemies in the bin are the remembered ones (the box of half-side bin radius around the bin centre, as the engine's), not the live actor map.
				if (view != null)
				{
					view.CountInBox(new CPos(bin.X * cellRadius + cellRadius / 2, bin.Y * cellRadius + cellRadius / 2), cellRadius, out var rememberedBase, out var rememberedUnit);
					return (rememberedBase + rememberedUnit) * minCellCost * cellCostMultipler;
				}

				// Bins are overlapping, this allows actors to apply threat in both directions when they're at the edge.
				// If the bins didn't overlap, actors along the edge of a bin only affect that bin, and not the bin next to it,
				// despite the fact the are an equal risk to both.
				var r = WDist.FromCells(cellRadius);
				var vec = new WVec(r, r, WDist.Zero);
				var originCell = new CPos(bin.X * cellRadius + cellRadius / 2, bin.Y * cellRadius + cellRadius / 2);
				var origin = world.Map.CenterOfCell(originCell);
				var threatActors = world.ActorMap.ActorsInBox(origin - vec, origin + vec)
					.Where(u => !SquadManagerBotModuleCA.DisguiseFools(u, actor.Owner.PlayerActor))
					.Where(u => !u.IsDead && actor.Owner.RelationshipWith(u.Owner) == PlayerRelationship.Enemy);

				// For each actor in the threat radius, every cell we want to move is an extra cost than a threat-free area.
				return threatActors.Count() * minCellCost * cellCostMultipler;
			}

			int AvoidanceCost(CPos loc)
			{
				// Avoid areas with enemies.
				var bin = CellToBin(loc, cellRadius);
				if (avoidanceCostForBin.TryGetValue(bin, out var avoidanceCost))
					return avoidanceCost;

				// PERF: Calculate a "bin" for a threat area.
				// This allows future custom cost checks to reuse the result for that area,
				// rather than calculating it fresh for every cell explored for the path.
				avoidanceCost = CalculateAvoidanceCostForBin(world, bin, cellRadius, actor, minCellCost, cellCostMultiplier, binView);
				avoidanceCostForBin.Add(bin, avoidanceCost);
				return avoidanceCost;
			}

			List<CPos> FindResourcePath(CPos from, IEnumerable<CPos> cells)
			{
				OpenRA.Mods.CA.Traits.SafeRouteCA.CountPlain(actor.Owner);
#if CAMEO_DEV_LOGGING
				var routeStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
				var result = harv.Mobile.PathFinder.FindPathToTargetCells(actor, from, cells, BlockedByActor.Stationary, AvoidanceCost);
#if CAMEO_DEV_LOGGING
				OpenRA.Mods.CA.Traits.SafeRouteCA.RecordSince(actor.Owner, "harvester_resource", routeStart);
#endif
				return result;
			}

			var path = FindResourcePath(scanFromActor.Location, targets);
			if (path.Count == 0 && valueFallback != null)
			{
				List<CPos> FindLeastFilled(IEnumerable<CPos> cells)
				{
					foreach (var group in cells.GroupBy(cell => valueFallback[cell]).OrderBy(group => group.Key))
					{
						var result = FindResourcePath(actor.Location, group);
						if (result.Count > 0)
							return result;
					}

					return [];
				}

				var reachable = valueFallback.Keys.Where(cell =>
					harv.Mobile.PathFinder.PathMightExistForLocomotorBlockedByImmovable(harv.Mobile.Locomotor, actor.Location, cell)).ToArray();
				var preferred = HarvSafeOn ? HarvSafeTargets(reachable) : reachable;
				path = FindLeastFilled(preferred);
			}

			if (path.Count == 0)
				return Target.Invalid;

			return Target.FromCell(world, path[0]);
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			refineries.Dispose();
			harvestersIndex.Dispose();
			producerIndex?.Dispose();

			if (visibleOre != null)
				player.Shroud.OnShroudChanged -= OreSightChanged;

			if (resourceLayer != null)
				resourceLayer.CellChanged -= ResourceCellChanged;
		}

		// UBA-HARV-01 (switch HarvesterSingleOwner): every harvester order claims the unit's Harvest lease first and is skipped
		// when another module holds it. Off (the default) it always passes, so the orders are issued as before.
		bool HarvestOrderMayIssue(Actor actor)
		{
			if (HarvWithdrawRouting(actor))
				return false;

			// Switch off (classic): no lease is read, as before.
			if (!Info.HarvesterSingleOwner)
				return true;

			// L1: a migrated lane always claims. The registry is read only when the DEV row is ablated; with the row on this is the claim as before.
			var rowAblated = ablateHarvesterSingleOwner.Off(player, AblationIds.HarvesterSingleOwner);
			var leases = BotUnitLeases.Of(player);
			if (rowAblated)
			{
				if (!LaneClaim.MustClaim(true, true, BotUnitLeases.IsMigratedLane(leases, nameof(HarvesterBotModuleCA))))
					return true;

#if CAMEO_DEV_LOGGING
				if (!harvestAblationIgnoredLogged)
				{
					harvestAblationIgnoredLogged = true;
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): the ablation of {AblationIds.HarvesterSingleOwner} has no effect while the harvester lane is migrated; the lease is still claimed.");
				}
#endif
			}

			if (BotUnitLeases.TryClaim(leases, actor, nameof(HarvesterBotModuleCA), BotLeasePurpose.Harvest, Info.HarvestLeaseTicks))
				return true;

			if (decisionHub?.Decisions.Enabled == true)
				decisionHub.Decisions.Commit(BotDecisionLine.Begin("anomaly", world.WorldTick, ModuleId)
					.Int("seat", Seat)
					.Str("anomaly", "harvest_lease_refused")
					.Long("actor_id", actor.ActorID)
					.Str("actor", actor.Info.Name));

			return false;
		}

		void IBotUnitLeaseLost.LeaseLost(Actor actor, string newOwner, BotLeasePurpose purpose)
		{
			// §B4: an emergency pre-empted a unit we re-routed — no re-order this cycle; it re-enters the
			// pool on a later scan once the new owner's lease has expired and the unit is free again.
			if (Info.UseHarvesterLogistics)
				evacuatedHarvesters.Add(actor);
		}

		void IBotRespondToAttack.RespondToAttack(IBot bot, Actor self, AttackInfo e)
		{
			// HARV-SAFE-01 (row harv_safe_01): per-harvester response, field stamp, loss and evacuation. Off = the response below, as before.
			if (HarvSafeOn)
			{
				HarvSafeRespond(bot, self, e);
				return;
			}

			// §B4: while another module holds the unit (its emergency lease), evacuation order ownership
			// belongs to it — yield rather than issue a competing order.
			if (Info.UseHarvesterLogistics
				&& BotUnitLeases.IsClaimedByOther(BotUnitLeases.Of(player), self, nameof(HarvesterBotModuleCA)))
				return;

			if (respondToAttackCooldown > 0 || !Info.HarvesterTypes.Contains(self.Info.Name)
				|| e.Attacker == null || e.Attacker.IsDead || !e.Attacker.AppearsHostileTo(self))
				return;

			var parach = self.TraitOrDefault<Parachutable>();
			if (parach != null && parach.IsInAir)
				return;

			var dockClientManager = self.Trait<DockClientManager>();
			if (dockClientManager.ReservedHostActor != null)
				return;

			respondToAttackCooldown = 30;
			RetreatToDock(bot, self, dockClientManager);
		}

		// The retreat of an attacked harvester (the old response body, shared with HARV-SAFE-01): a loaded one docks at the closest refinery; an empty one
		// steps clear of the refinery entrance and resumes at the next resource FindNextResource picks.
		void RetreatToDock(IBot bot, Actor self, DockClientManager dockClientManager)
		{
			var dock = dockClientManager.ClosestDock(null, forceEnter: true, ignoreOccupancy: true);
			if (dock == null)
				return;

			var harvester = self.Trait<Harvester>();
			if (!harvester.IsEmpty)
			{
				if (HarvestOrderMayIssue(self))
					bot.QueueOrder(new Order("ForceDock", self, Target.FromActor(dock.Value.Actor), false));
				return;
			}

			// Empty harvesters have nothing to unload. Retreat clear of the refinery entrance,
			// then resume harvesting instead of attempting a dock that will be rejected.
			var mobile = self.Trait<Mobile>();
			var deliveryLoc = world.Map.CellContaining(dock.Value.Trait.DockPosition);
			var preferredRetreatLoc = deliveryLoc + harvester.Info.UnblockCell;
			bool IsValidRetreatLoc(CPos loc)
			{
				return loc != deliveryLoc &&
					mobile.CanEnterCell(loc, check: BlockedByActor.Immovable) &&
					mobile.CanStayInCell(loc) &&
					mobile.PathFinder.PathMightExistForLocomotorBlockedByImmovable(
						mobile.Locomotor, self.Location, loc);
			}

			var retreatLoc = mobile.NearestCell(preferredRetreatLoc, IsValidRetreatLoc, 1, 5);
			var hasRetreat = IsValidRetreatLoc(retreatLoc);
			if (hasRetreat)
				if (HarvestOrderMayIssue(self))
					bot.QueueOrder(new Order("Move", self, Target.FromCell(world, retreatLoc), false));

			var wrapper = harvesters.TryGetValue(self, out var existingWrapper)
				? existingWrapper
				: new HarvesterTraitWrapper(self);
			var resourceTarget = FindNextResource(self, wrapper);
			if (resourceTarget.Type != TargetType.Invalid)
				if (HarvestOrderMayIssue(self))
					bot.QueueOrder(new Order("Harvest", self, resourceTarget, hasRetreat));
		}
	}
}
