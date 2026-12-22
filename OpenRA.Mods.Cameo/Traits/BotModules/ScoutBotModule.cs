#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using BotRng = OpenRA.Mods.CA.BotRng;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using CAAIUtils = OpenRA.Mods.CA.AIUtils;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	[Desc("Keeps cheap scout units cycling through stale map regions so the fogged " +
		"observation layer (phase 6a) has fresh sightings. Claims units out of the squad " +
		"manager's idle pool, never from squads. See docs/design/AI_FRANSBOT_RESEARCH.md 6b.")]
	public class ScoutBotModuleInfo : ConditionalTraitInfo
	{
		[Desc("Actor types usable as scouts (cheap, fast units; empty disables claiming).")]
		public readonly HashSet<string> ScoutUnitTypes = new();

		[Desc("Maximum scouts held at once.")]
		public readonly int MaxScouts = 2;

		[Desc("Minimum ticks between two scout production requests (AI_ARCHITECTURE §12.12). A request is built ahead of",
			"the unit builder's queue rotation and cash check, so unrationed replacements for scouts that die or get",
			"drafted into squads took over the vehicle factory. 0 = request on every scan, as before.")]
		public readonly int ScoutRebuildCooldownTicks = 0;

		[Desc("Ticks between claim/retarget evaluations.")]
		public readonly int ScanInterval = 50;

		[Desc("Ticks a scout keeps its assigned region before being re-evaluated.")]
		public readonly int RetargetTicks = 750;

		[Desc("Ticks until an unexplored region reaches full staleness interest.")]
		public readonly int StaleAfterTicks = 2500;

		[Desc("Ticks a recorded attacker value keeps counting against a region.")]
		public readonly int DangerDecayTicks = 7500;

		[Desc("Bonus interest added to regions containing a resource cluster.")]
		public readonly int ResourceSiteBonus = 3000;

		[Desc("Maximum scout interest for an old team-remembered ore field; 0 disables.")]
		public readonly int OreAgeInterestWeight = 1000;

		[Desc("Enable the scout ore-age interest capability.")]
		public readonly bool ScoutOreAgeEnabled = false;

		[Desc("Bonus interest per unit of remembered enemy value in a region.")]
		public readonly int RememberedValueWeight = 1;

		[Desc("Bonus interest for regions holding a multiplayer spawn other than this bot's own (public map data, as",
			"every human sees in the lobby): scouts keep checking where the enemy base probably is. The bot saw only",
			"1-18% of the enemy army without it (AI_DEEP_RESEARCH.md §2.3). 0 disables it.")]
		public readonly int EnemySpawnBonus = 0;

		[Desc("BOT-WORLD-MODEL-01 step 7 table 3 (row bwm_spawn_points): take the map's spawn cells from the world table (read once at load) instead of reading the map's actor definitions at the first interest query. The region mapping stays per bot. Off, no table or EnemySpawnBonus 0 = the old read.")]
		public readonly bool UseSharedSpawnCells = false;

		/// <summary>True when this scout reads the spawn cells at all (the bonus is on) and may take the world table.</summary>
		public bool UsesSharedSpawnCells => UseSharedSpawnCells && EnemySpawnBonus > 0;

		[Desc("CA-6: keep fresh eyes on the current main target's remembered footprint. Regions where the target",
			"enemy was last seen gain this much interest, so scouting refreshes the intel that target choice and",
			"raid bidding consume (AI_ARCHITECTURE §12.9) instead of wandering stale regions uniformly.")]
		public readonly bool UseTargetIntelBias = false;

		[Desc("Interest added to a region remembered as occupied by the current main target.")]
		public readonly int TargetIntelBonus = 2000;

		[Desc("CRAWL-SAFETY (S3): interest added to a region an IBotScoutInterestProvider published a cell in",
			"(e.g. an unexplored crawl aim). Publishing grants no vision — a scout still has to fly there.")]
		public readonly int ProviderInterestBonus = 4000;

		[Desc("RM-01 SCOUT-FRONTIER-01 (ablation row scout_frontier): the target pick adds a frontier-gain term (stale value in the",
			"scout's vision reach that no other scout covers), a heading bias, a revisit guard and a per-sector cap. Off = the",
			"original pick, bit-identical.")]
		public readonly bool ScoutFrontierEnabled = false;

		[Desc("SCOUT-FOG-FIX-01 (ablation row scout_fog_guard): a scout-loss mark names the attacker's region and value only while the",
			"attacker is visible to the bot. In fog it marks only the scout's own location and loss. Off = the original mark, bit-identical.")]
		public readonly bool ScoutFogGuardEnabled = false;

		[Desc("M3-b (BWM step 6): take this scout's danger marks from the team's danger feed (drained before every read and membership change) instead of its own attack response.",
			"Needs DangerFeed01 on the owner's ModularBot (the writer). False = the attack response path.")]
		public readonly bool DangerFeedScout = false;

		[Desc("RM-01: permille of the reach gain added to a region's base value.")]
		public readonly int FrontierWeightPermille = 500;

		[Desc("RM-01: neighbour hops walked for the vision reach (1-2).")]
		public readonly int FrontierReachHops = 1;

		[Desc("RM-01: heading multiplier (permille) when the move continues / reverses the scout's heading.")]
		public readonly int FrontierHeadingForward = 1250;

		public readonly int FrontierHeadingBack = 750;

		[Desc("RM-01: a region whose last visit gave no sight has its positive score divided by this until it is seen.")]
		public readonly int FrontierRevisitDivisor = 2;

		[Desc("RM-01: ticks an unroutable target (scout idle sooner than this after the order, no new sight) is skipped.")]
		public readonly int FrontierUnroutableRetryTicks = 100;

		[Desc("RM-01: grid-backed index space only: regions within this many hops of another scout's target are skipped.")]
		public readonly int FrontierSectorCapRadius = 1;

		[Desc("RM-01: the gain is evaluated only for this many best regions by the base score (bounded cost per pick).")]
		public readonly int FrontierPrefilter = 32;

		[Desc("RM-01: vision radius in cells used when a scout has no RevealsShroud.")]
		public readonly int FrontierDefaultVisionCells = 6;

		[Desc("OBSERVATION-GAP P0 (ablation row scout_region_cooloff; DELTA_02 K3, DELTA_03 N2/N3): a scout target region is SERVED once the fog memory holds a building in it",
			"seen live after the assignment or first seen after it, within the scout's own vision reach. It is judged at the retarget (RetargetTicks still applies): a served region",
			"cools for RetargetTicks, a region not served for the learned scout.region_cooloff_ticks, and the pick skips cooling regions; when every stale region cools, the soonest-ending",
			"one that passes the normal pick's filters is picked. Off = the original pick, bit-identical.")]
		public readonly bool RegionCooloffEnabled = false;

		[Desc("OBSERVATION-GAP P0: the prior of the learned knob scout.region_cooloff_ticks (bounds 750..9000), read through the learned-knob seam; without a provider the prior stands.")]
		public readonly int RegionCooloffTicks = 3000;

		[Desc("OBSERVATION-GAP P0 D2(e) (ablation row scout_look_unit; DELTA_01 C3, DELTA_02 K2, DELTA_03 N1 option (b)): while a scout-interest provider publishes a",
			"cell the bot does not see and no scout is held, ONE cheap idle combat unit from the squad manager's idle pool is borrowed for a single look under a Scout",
			"lease (its own heartbeat). The claim takes only the lease; the squad manager's pool sweep owns the unit's return and every release is EndHeld. Off = no look-unit.")]
		public readonly bool LookUnitEnabled = false;

		[Desc("OBSERVATION-GAP P0 D2(e) (R_OBS_GAP_01 C1): a look that ended gone (unit lost) or aborted (stopped short) cools its cell for this many ticks, so the next",
			"pool unit is not sent to the same cell. Read only while LookUnitEnabled is on.")]
		public readonly int LookCellCooloffTicks = 3000;

		[Desc("PL-2 (§12.14): extra scout cap added while the guerrilla lead trails, scaled by the",
			"deficit — behind on map control means leaning on scouts, the lead's driver. Inert unless",
			"UsePersonalityLeads is armed and the running personality is guerrilla.")]
		public readonly int GuerrillaLeadExtraScouts = 2;

		public override object Create(ActorInitializer init) { return new ScoutBotModule(init.Self, this); }
	}

	public partial class ScoutBotModule : ConditionalTrait<ScoutBotModuleInfo>, IBotTick, IBotEnabled,
		IBotNotifyIdleBaseUnits, IBotRespondToAttack, IBotRegionThreatProvider, IBotScoutCellProvider
	{
		readonly World world;
		readonly OpenRA.Player player;
		readonly Predicate<Actor> unitCannotBeOrdered;

		readonly List<UnitWposWrapper> scouts = new();
		readonly Dictionary<Actor, (int Region, int AssignedTick)> scoutTargets = new();

		// Killer-attributed hostile value per region, fed by attacks on our scouts.
		// Exposed read-only for the 6c risk gate; keys are RegionMemory region indices.
		readonly Dictionary<int, (int Value, int Tick)> dangerByRegion = new();

		// M3-b S3b (BWM step 6): with DangerFeedScout on and the owner's writer armed, the marks come from the team's danger feed (K2, K3).
		IBotDangerFeed feed;
		bool feedResolved;
		int dangerCursor;
		int dangerDropped;
		readonly List<BotDangerEvent> dangerBuffer = new();

		// M3-b parity (DEV verify only): the feed's shadow of the danger marks. A live region-cache clear is queued here at the feed position it happened
		// at, and the shadow applies it before the first hit from that position on, so the two copies clear at the same point in the hit order.
		readonly Dictionary<int, (int Value, int Tick)> shadowDangerByRegion = new();
		readonly List<int> shadowClears = new();
		bool applyingShadow;
		bool deliveryClear;
		int parityMismatches;

		// DEV parity: N2 (the legacy path marked a disposed attacker, which the feed drops) and F2 (the check deferred while the region index space
		// had moved) are reported counters, not mismatches. n2Noted is set by the legacy path and consumed by the next drain.
		bool n2Noted;
		int expectedN2;
		int deferredChecks;

		// ZG-c: scoutTargets, dangerByRegion and enemySpawnRegions all key Situation.Regions'
		// index space — grid cells, or zone ids when zone-backed. A zone re-cut or a backing
		// switch re-shuffles every id, so those caches drop on the (ZoneBacked, Generation)
		// change rather than alias onto different ground.
		bool lastRegionsZoned;
		int lastRegionsGeneration = -1;

		ResourceMapBotModule resourceMap;
		IBotTeamMemory teamMemory; // slice 8c (row fog_resource_view): the remembered ore of a site; null or a declining seam = the live count
		IBotMainTargetProvider mainTargetProvider;
		IBotRequestUnitProduction[] unitBuilders;
		IBotPersonalityLeadProvider[] leadProviders;
		IBotScoutInterestProvider[] interestProviders;
		int lastScoutRequestTick = -1;
		// Null until the squad manager supplies its shared idle-unit pool.
		List<UnitWposWrapper> idlePool;
		BotPeriod scanTicks; // STAGGER-06 F1

		public ScoutBotModule(Actor self, ScoutBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
#if CAMEO_DEV_LOGGING
			if (info.RegionCooloffEnabled)
				cooloffCredit = new ScoutCooloffCredit();
#endif
			unitCannotBeOrdered = a => a == null || a.IsDead || !a.IsInWorld || a.Owner != player;
		}

		public IReadOnlyDictionary<int, (int Value, int Tick)> DangerByRegion
		{
			get
			{
				DrainDangerFeed();
				return dangerByRegion;
			}
		}

		protected override void TraitEnabled(Actor self)
		{
			resourceMap = self.TraitsImplementing<ResourceMapBotModule>().FirstOrDefault(t => t.IsTraitEnabled());
			teamMemory = self.Owner.PlayerActor.TraitsImplementing<IBotTeamMemory>().FirstOrDefault();
			mainTargetProvider = self.TraitsImplementing<IBotMainTargetProvider>().FirstOrDefault();
			unitBuilders = self.TraitsImplementing<IBotRequestUnitProduction>().ToArray();
			leadProviders = self.Owner.PlayerActor.TraitsImplementing<IBotPersonalityLeadProvider>().ToArray();
			interestProviders = self.TraitsImplementing<IBotScoutInterestProvider>().ToArray();
			scanTicks = BotPeriod.F1(player.World.WorldTick, BotRng.For(player, nameof(ScoutBotModule)).Next(0, Info.ScanInterval), Info.ScanInterval);
		}

		void IBotEnabled.BotEnabled(IBot bot) { }

		void IBotNotifyIdleBaseUnits.UpdatedIdleBaseUnits(List<UnitWposWrapper> unitsHangingAroundTheBase)
		{
			idlePool = unitsHangingAroundTheBase;
		}

		void IBotTick.BotTick(IBot bot)
		{
			if (!scanTicks.TryFire(BotVisitClock.Of(bot)))
				return;

			// M3-b S3b: the drain sits before every membership change and region reset of this tick (K3).
			DrainDangerFeed();
			scouts.RemoveAll(u => unitCannotBeOrdered(u.Actor));
			foreach (var dead in scoutTargets.Keys.Where(a => unitCannotBeOrdered(a)).ToArray())
				scoutTargets.Remove(dead);

			// L2-S-a: fetched before the squad-owned drop, so the drop can release the lease it hands over.
			var leases = BotUnitLeases.Of(player);

			// A scout that went idle between scans re-enters the squad manager's
			// idle pool and can be claimed by a squad while we still hold it —
			// yielding duelling orders (DAWN's edge). Release ownership instead.
			if (scouts.Count != 0)
			{
				var squadOwned = player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>()
					.Where(m => !m.IsTraitDisabled)
					.SelectMany(m => m.Squads)
					.SelectMany(s => s.Units)
					.Select(u => u.Actor)
					.ToHashSet();

				foreach (var scout in scouts.Where(u => squadOwned.Contains(u.Actor)).ToArray())
				{
					scoutTargets.Remove(scout.Actor);
					scouts.Remove(scout);

					// L2-S-a: the squad has the unit; our lease must not outlive the hand-over (owner-gated: a Squad lease is untouched).
					BotMissionLease.EndHeld(leases, scout.Actor, LeaseOwner);
				}
			}

			// LC1 heartbeat: renew every held scout each scan; a scout dropped by any path above or below simply stops
			// being renewed and its lease expires, so no release call can be forgotten. A scout another module holds
			// goes back to the pool (it was claimed out from under us between scans).
			if (leases != null)
				foreach (var scout in scouts.ToArray())
					if (!leases.TryClaim(scout.Actor, LeaseOwner, BotLeasePurpose.Scout, ScoutLeaseTicks))
						ReturnScoutToIdlePool(scout, scouts, scoutTargets, idlePool, leases);

			// OBSERVATION-GAP P0 D2(e) (row scout_look_unit; DELTA_02 K2): the look-unit's own heartbeat, or its EndHeld release.
			MaintainLookUnit(leases, world.WorldTick);

			var regions = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.Regions;
			if (regions == null)
				return;

			var tick = world.WorldTick;
			if (RegionSpaceChanged(regions))
				DropRegionCaches();

			var hasStaleRegion = AnyStaleRegion(regions, tick);
			if (ReleaseScoutsIfNoStaleRegions(hasStaleRegion, scouts, scoutTargets, idlePool, leases))
				return;

			var taken = new HashSet<int>(scoutTargets.Values.Select(t => t.Region));
			ClaimScouts(bot, leases);
			UpdateLookUnit(bot, leases, tick);

			var frontierOn = ScoutFrontierOn;
			if (frontierOn)
				PruneFrontierState();

			// OBSERVATION-GAP P0 (row scout_region_cooloff; DELTA_02 K3, DELTA_03 N2/N3, R_OBS_GAP_01 C2): at the retarget (never earlier) the target is judged served
			// or not; a served region cools for RetargetTicks, an unserved one for the learned cool-off.
			var cooloffOn = RegionCooloffOn;
#if CAMEO_DEV_LOGGING
			cooloffCredit?.ObserveGate(cooloffOn);
#endif
			foreach (var scout in scouts.ToArray())
			{
				var actor = scout.Actor;
				var hasTarget = scoutTargets.TryGetValue(actor, out var target);
				if (hasTarget && !ScoutRegionCooloff.RetargetDue(actor.IsIdle, target.AssignedTick, Info.RetargetTicks, tick))
					continue;

				if (hasTarget && cooloffOn)
				{
					var served = RegionServed(regions, actor, target.Region, target.AssignedTick, out var downFirstSeen);
					EndRegionLook(target.Region, target.AssignedTick, served, downFirstSeen, tick);
				}

				if (frontierOn)
					NoteFrontierVisit(regions, actor, tick);

				var region = ChooseScoutTarget(regions, actor, tick, taken);
				if (region < 0)
				{
					// No unassigned stale region: return ownership to the shared pool.
					ReturnScoutToIdlePool(scout, scouts, scoutTargets, idlePool, leases);
					continue;
				}

				if (frontierOn)
					NoteFrontierAssignment(regions, actor, region, tick);

				taken.Add(region);
#if CAMEO_DEV_LOGGING
				if (cooloffOn && cooloffCredit != null)
				{
					regionCooloff.TryGet(region, out var priorWindow);
					cooloffCredit.Assign(region, tick, (long)tick + System.Math.Max(0, Info.RetargetTicks) + System.Math.Max(1, Info.ScanInterval), priorWindow);
				}
#endif
				scoutTargets[actor] = (region, tick);
				bot.QueueOrder(new Order("Move", actor, Target.FromCell(world, regions.CenterOf(region)), false));
			}
		}

		internal static bool ReleaseScoutsIfNoStaleRegions(bool hasStaleRegion,
			List<UnitWposWrapper> scouts, Dictionary<Actor, (int Region, int AssignedTick)> scoutTargets,
			List<UnitWposWrapper> idlePool, IBotUnitLeases leases = null)
		{
			if (hasStaleRegion)
				return false;

			if (idlePool != null)
				while (scouts.Count > 0)
					ReturnScoutToIdlePool(scouts[0], scouts, scoutTargets, idlePool, leases);

			return true;
		}

		static void ReturnScoutToIdlePool(UnitWposWrapper scout, List<UnitWposWrapper> scouts,
			Dictionary<Actor, (int Region, int AssignedTick)> scoutTargets, List<UnitWposWrapper> idlePool,
			IBotUnitLeases leases = null)
		{
			// K1 (Fable M2-a review): the scout leaves this module's list even with no pool yet; only the pool add needs the pool.
			// Otherwise the renewal-refused path keeps a scout with no lease in `scouts` and it gets a Move the strict gate refuses.
			scoutTargets.Remove(scout.Actor);
			scouts.Remove(scout);

			// L2-S-a: back in the pool = free for the squad door now, not after the lease runs out. Owner-gated: on the
			// renewal-refused path (another module holds the unit) this changes nothing.
			BotMissionLease.EndHeld(leases, scout.Actor, LeaseOwner);
			if (idlePool != null && !IdlePoolContainsActor(idlePool, scout.Actor))
				idlePool.Add(scout);
		}

		static bool IdlePoolContainsActor(List<UnitWposWrapper> idlePool, Actor actor)
		{
			foreach (var unit in idlePool)
				if (unit.Actor == actor)
					return true;

			return false;
		}

		const string LeaseOwner = nameof(ScoutBotModule);

		// LC1: three scans — survives the order latency, frees a dropped scout within seconds.
		int ScoutLeaseTicks => 3 * System.Math.Max(1, Info.ScanInterval);

		// PL-2 (§12.14): behind on the guerrilla lead grows the cap toward base + extra,
		// linear in the deficit. lean >= 1 keeps the configured cap bit-identical.
		internal static int EffectiveMaxScouts(int baseMax, double lean, int extra) =>
			baseMax + (lean >= 1 ? 0 : (int)Math.Round((1 - Math.Max(0, lean)) * extra));

		void ClaimScouts(IBot bot, IBotUnitLeases leases)
		{
			var maxScouts = EffectiveMaxScouts(Info.MaxScouts,
				BotPersonalityLeads.Lean(leadProviders, "guerrilla"), Info.GuerrillaLeadExtraScouts);
			if (Info.ScoutUnitTypes.Count == 0 || scouts.Count >= maxScouts)
				return;

			var claimedAny = false;
			if (idlePool != null)
			{
				foreach (var candidate in idlePool.ToArray())
				{
					if (scouts.Count >= maxScouts)
						break;

					var actor = candidate.Actor;
					if (unitCannotBeOrdered(actor) || !Info.ScoutUnitTypes.Contains(actor.Info.Name))
						continue;

					if (scouts.Any(u => u.Actor == actor))
						continue;

					// LC1: never claim a unit another module holds (a crate run, a capture, a beacon response).
					if (!BotUnitLeases.TryClaim(leases, actor, LeaseOwner, BotLeasePurpose.Scout, ScoutLeaseTicks))
						continue;

					scouts.Add(candidate);
					idlePool.Remove(candidate);
					claimedAny = true;
					OpenRA.Mods.CA.AIUtils.BotDebug("AI ({0}): claimed scout {1}", player.ClientIndex, actor);
				}
			}

			if (!claimedAny && scouts.Count < maxScouts && MayRequest(world.WorldTick, lastScoutRequestTick, Info.ScoutRebuildCooldownTicks)
					&& RequestScout(bot))
				lastScoutRequestTick = world.WorldTick;
		}

		internal static bool MayRequest(int tick, int lastRequestTick, int cooldownTicks)
		{
			if (cooldownTicks <= 0 || lastRequestTick < 0)
				return true;

			var cooldown = new BotCooldown();
			cooldown.Start(lastRequestTick, cooldownTicks);
			return cooldown.Ready(tick);
		}

		bool RequestScout(IBot bot)
		{
			if (unitBuilders == null || unitBuilders.Length == 0)
				return false;

			foreach (var name in Info.ScoutUnitTypes.OrderBy(n => n, StringComparer.Ordinal))
			{
				// Unloaded ContentPacks leave their actor names out of Rules.Actors;
				// indexing a missing key throws, so TryGetValue is load-bearing.
				if (!world.Map.Rules.Actors.TryGetValue(name, out var actorInfo))
					continue;

				// R16-12: an enabled builder proven to serve the item (a disabled module never serves its requests).
				var builder = unitBuilders.FirstOrDefault(b => UnitBuilderPick.Serves(b, actorInfo) && b.RequestedProductionCount(bot, name) == 0);
				if (builder == null)
					continue;

				var buildable = actorInfo?.TraitInfoOrDefault<BuildableInfo>();
				if (buildable == null)
					continue;

				if (!buildable.Queue.Any(q => CAAIUtils.FindQueues(player, q).Any(pq => pq.BuildableItems().Any(b => b.Name == name))))
					continue;

				builder.RequestUnitProduction(bot, name);
				return true;
			}

			return false;
		}

		// OBSERVATION-GAP P0 (row scout_region_cooloff): the original pick (ChooseScoutTargetCore) with the cooling regions excluded, and the soonest-ending
		// cool-off that the same pick accepts when nothing else is left (N3; R_OBS_GAP_01 47cb4f3a C3: the fallback runs through the normal pick's filters, at most
		// FrontierPrefilter candidates). The frontier cover stays the scouts' own targets, never the cooling regions. Row off = the original pick on the scouts' taken set.
		int ChooseScoutTarget(RegionMemory regions, Actor scout, int tick, HashSet<int> taken)
		{
			if (!RegionCooloffOn)
				return ChooseScoutTargetCore(regions, scout, tick, taken);

			return ScoutRegionCooloff.Pick(excluded => ChooseScoutTargetCore(regions, scout, tick, excluded, taken), taken, regionCooloff, tick,
				i => StaleOf(regions, i, tick) > 0, cooloffExcluded, Math.Max(1, Info.FrontierPrefilter));
		}

		// `taken` = the regions the pick may not return; `cover` = the other scouts' targets whose vision reach the frontier gain treats as covered (null = taken, the
		// original call).
		int ChooseScoutTargetCore(RegionMemory regions, Actor scout, int tick, HashSet<int> taken, HashSet<int> cover = null)
		{
			var from = scout.Location;
			// IM-1 (AI_DEEP_RESEARCH §3.3): when the master snapshot publishes the influence
			// layers, they are the interest/danger/staleness source — threat_ground answers
			// the danger callback — instead of re-deriving per-index values from ByEnemy.
			// The score formula and the ByEnemy derivation below stay the fallback.
			// CRAWL-SAFETY: provider-published cells (an unexplored crawl aim) ride on top of either
			// interest source — the boost only moves scouts; it grants no vision.
			var interestRegions = ProviderInterestRegions(regions);
			var oreAgeInterest = OreAgeInterest(regions);

			var influence = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.Influence;
			if (LayersMatch(regions, influence))
			{
				if (ScoutFrontierOn)
					return PickFrontier(regions, scout, from, tick, taken, cover ?? taken,
						i => influence.Staleness[i], i => influence.Interest[i] + ProviderInterest(interestRegions, i) + OreAgeBonus(oreAgeInterest, i), i => influence.ThreatGround[i]);

				return PickScoutRegion(regions, from, taken,
					i => influence.Staleness[i], i => influence.Interest[i] + ProviderInterest(interestRegions, i) + OreAgeBonus(oreAgeInterest, i), i => influence.ThreatGround[i]);
			}

			if (ScoutFrontierOn)
				return PickFrontier(regions, scout, from, tick, taken, cover ?? taken,
					i => Staleness(regions, i, tick), i => Interest(regions, i) + ProviderInterest(interestRegions, i) + OreAgeBonus(oreAgeInterest, i), DangerAt);

			return PickScoutRegion(regions, from, taken,
				i => Staleness(regions, i, tick), i => Interest(regions, i) + ProviderInterest(interestRegions, i) + OreAgeBonus(oreAgeInterest, i), DangerAt);
		}

		// ---- RM-01 SCOUT-FRONTIER-01 (design d33605f3) ----
		// Fog: every input is the bot's own knowledge (published staleness/interest/danger, region geometry, its own scouts' targets,
		// headings and RevealsShroud range). No enemy actor, player trait, WinState or order stream is read here.
		AblationLatch ablateScoutFrontier;
		bool ScoutFrontierOn => Info.ScoutFrontierEnabled && !ablateScoutFrontier.Off(player, AblationIds.ScoutFrontier);
		AblationLatch ablateScoutFogGuard;
		bool ScoutFogGuardOn => Info.ScoutFogGuardEnabled && !ablateScoutFogGuard.Off(player, AblationIds.ScoutFogGuard);

		readonly ScoutFrontierGain frontier = new();
		readonly ScoutFrontierMemory frontierMemory = new();
		readonly FrontierField frontierField = new();
		readonly Dictionary<Actor, FrontierScoutState> frontierState = new();

		readonly struct FrontierScoutState
		{
			public readonly int Region;
			public readonly long StaleAtAssign;
			public readonly int AssignedTick;
			public readonly CVec Heading;

			public FrontierScoutState(int region, long staleAtAssign, int assignedTick, CVec heading)
			{
				Region = region;
				StaleAtAssign = staleAtAssign;
				AssignedTick = assignedTick;
				Heading = heading;
			}
		}

		sealed class FrontierField : IScoutFrontierField
		{
			public RegionMemory Regions;
			public Func<int, int> StaleFn;
			public Func<int, int> InterestFn;
			public Func<int, int> DangerFn;

			public int Count => Regions.CellCount;
			public bool GridBacked => !Regions.ZoneBacked;
			public long Stale(int i) => StaleFn(i);

			public long Value(int i)
			{
				var stale = StaleFn(i);
				return stale <= 0 ? 0 : (long)stale * (1000 + InterestFn(i));
			}

			public long Danger(int i) => DangerFn(i);
			public IReadOnlyList<int> Neighbors(int i) => Regions.NeighborsOf(i);
			public CPos Center(int i) => Regions.CenterOf(i);
		}

		ScoutFrontierGain.Tunables FrontierTunables(Actor scout) => new(
			Info.FrontierWeightPermille, Math.Clamp(Info.FrontierReachHops, 1, 2), VisionCells(scout),
			Info.FrontierHeadingForward, Info.FrontierHeadingBack, Info.FrontierRevisitDivisor,
			Info.FrontierSectorCapRadius, Info.FrontierPrefilter);

		// The scout's own vision radius in whole cells (own RevealsShroud trait; the widest enabled one).
		int VisionCells(Actor scout)
		{
			var range = 0;
			foreach (var reveals in scout.TraitsImplementing<RevealsShroud>())
				if (!reveals.IsTraitDisabled)
					range = Math.Max(range, reveals.Range.Length);

			return range > 0 ? Math.Max(1, range / 1024) : Math.Max(1, Info.FrontierDefaultVisionCells);
		}

		int PickFrontier(RegionMemory regions, Actor scout, CPos from, int tick, HashSet<int> taken, HashSet<int> cover,
			Func<int, int> staleness, Func<int, int> interest, Func<int, int> danger)
		{
			frontierField.Regions = regions;
			frontierField.StaleFn = staleness;
			frontierField.InterestFn = interest;
			frontierField.DangerFn = danger;

			var tunables = FrontierTunables(scout);
			frontier.BeginCover(regions.CellCount, tunables.Prefilter);
			foreach (var other in cover)
				frontier.Cover(frontierField, other, tunables);

			var hasHeading = frontierState.TryGetValue(scout, out var state) && state.Heading != CVec.Zero;
			var region = frontier.Pick(frontierField, from, hasHeading, hasHeading ? state.Heading : CVec.Zero, taken, frontierMemory, tick, tunables);

#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): scout_frontier scout={scout.ActorID} region={region} gain={frontier.LastGain} heading_permille={frontier.LastHeading} revisit_halved={frontier.LastHalved} candidates={frontier.LastScanned} memory={frontierMemory.Count} tick={tick}");
#endif
			frontierField.StaleFn = frontierField.InterestFn = frontierField.DangerFn = null;
			frontierField.Regions = null;
			return region;
		}

		long StaleOf(RegionMemory regions, int index, int tick)
		{
			var influence = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.Influence;
			return LayersMatch(regions, influence) ? influence.Staleness[index] : Staleness(regions, index, tick);
		}

		// The scout is idle or due a retarget: did the last visit give sight of its target? (revisit guard + unroutable cooldown)
		void NoteFrontierVisit(RegionMemory regions, Actor scout, int tick)
		{
			if (!frontierState.TryGetValue(scout, out var state) || state.Region < 0 || state.Region >= regions.CellCount)
				return;

			frontierMemory.RecordVisit(state.Region, state.StaleAtAssign, StaleOf(regions, state.Region, tick),
				tick - state.AssignedTick, tick, Info.FrontierUnroutableRetryTicks);
		}

		void NoteFrontierAssignment(RegionMemory regions, Actor scout, int region, int tick)
		{
			frontierState[scout] = new FrontierScoutState(region, StaleOf(regions, region, tick), tick, regions.CenterOf(region) - scout.Location);
		}

		void PruneFrontierState()
		{
			if (frontierState.Count == 0)
				return;

			List<Actor> gone = null;
			foreach (var scout in frontierState.Keys)
				if (!scoutTargets.ContainsKey(scout))
					(gone ??= new List<Actor>()).Add(scout);

			if (gone != null)
				foreach (var scout in gone)
					frontierState.Remove(scout);
		}

		/// <summary>
		/// CRAWL-SAFETY: the region indices a scout-interest provider currently publishes — recomputed
		/// per target pick so a moving aim drags scout attention with it.
		/// </summary>
		HashSet<int> ProviderInterestRegions(RegionMemory regions)
		{
			HashSet<int> set = null;
			if (interestProviders != null)
				foreach (var provider in interestProviders)
				{
					if (!provider.IsTraitEnabled())
						continue;

					var cells = provider.ScoutInterestCells;
					if (cells == null)
						continue;

					foreach (var cell in cells)
					{
						var index = regions.IndexOf(cell);
						if (index >= 0)
							(set ??= new HashSet<int>()).Add(index);
					}
				}

			return set;
		}

		int ProviderInterest(HashSet<int> interestRegions, int index) =>
			interestRegions != null && interestRegions.Contains(index) ? Info.ProviderInterestBonus : 0;

		// IM-1: the published layers answer in the same index space as this Regions only when
		// the (ZoneBacked, Generation, CellCount) triples agree — they are built in the same
		// snapshot, but a consumer must never read ids across a zone re-cut or backing switch.
		static bool LayersMatch(RegionMemory regions, IBotInfluenceMap influence)
		{
			return influence != null && influence.MatchesIndexSpace(regions);
		}

		// STALEMATE-SCOUT-01 (row ss_scout_push): the stale regions of the tactical map, best first, for a push that is ready with no known target. Same scoring as the scouts
		// (staleness, interest, danger, distance); only the bot's own region memory is read. The caller decides which centre it can walk to.
		bool IBotScoutCellProvider.TryPickScoutCell(CPos from, int maxChecks, Func<CPos, bool> acceptable, out CPos cell, out int checks, out bool exhausted)
		{
			DrainDangerFeed();
			cell = default;
			checks = 0;
			exhausted = false;
			var regions = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.Regions;
			if (regions == null)
				return false;

			if (RegionSpaceChanged(regions))
				DropRegionCaches();

			var tick = world.WorldTick;
			var interestRegions = ProviderInterestRegions(regions);
			var oreAgeInterest = OreAgeInterest(regions);
			var influence = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.Influence;
			if (LayersMatch(regions, influence))
				return PickScoutCell(regions, from, maxChecks, acceptable, i => influence.Staleness[i], i => influence.Interest[i] + ProviderInterest(interestRegions, i) + OreAgeBonus(oreAgeInterest, i), i => influence.ThreatGround[i], out cell, out checks, out exhausted);

			return PickScoutCell(regions, from, maxChecks, acceptable, i => Staleness(regions, i, tick), i => Interest(regions, i) + ProviderInterest(interestRegions, i) + OreAgeBonus(oreAgeInterest, i), DangerAt, out cell, out checks, out exhausted);
		}

		/// <summary>The stale regions in score order, each centre offered to <paramref name="acceptable"/> until one is taken or maxChecks centres were offered. Fully seen regions are never offered.
		/// <paramref name="exhausted"/>: the stale regions ran out (every one was offered and refused); false when the cap stopped the scan with regions left.</summary>
		internal static bool PickScoutCell(RegionMemory regions, CPos from, int maxChecks, Func<CPos, bool> acceptable,
			Func<int, int> staleness, Func<int, int> interest, Func<int, int> danger, out CPos cell, out int checks, out bool exhausted)
		{
			cell = default;
			checks = 0;
			exhausted = false;
			var offered = new HashSet<int>();
			while (true)
			{
				var region = PickScoutRegion(regions, from, offered, staleness, interest, danger);
				if (region < 0)
				{
					exhausted = true;
					return false;
				}

				if (checks >= maxChecks)
					return false;

				offered.Add(region);
				checks++;
				var center = regions.CenterOf(region);
				if (acceptable(center))
				{
					cell = center;
					return true;
				}
			}
		}

		internal static int PickScoutRegion(RegionMemory regions, CPos from, IReadOnlySet<int> taken,
			Func<int, int> staleness, Func<int, int> interest, Func<int, int> danger)
		{
			var best = -1;
			var bestScore = long.MinValue;
			var cellCount = regions.CellCount;

			for (var i = 0; i < cellCount; i++)
			{
				if (taken.Contains(i))
					continue;

				var stale = staleness(i);
				if (stale <= 0)
					continue;

				var score = (long)stale * (1000 + interest(i)) - danger(i) - DistancePenalty(regions, from, i);
				if (score > bestScore || (score == bestScore && best >= 0 && i < best))
				{
					best = i;
					bestScore = score;
				}
			}

			return best;
		}

		bool AnyStaleRegion(RegionMemory regions, int tick)
		{
			var influence = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.Influence;
			var layered = LayersMatch(regions, influence);
			for (var i = 0; i < regions.CellCount; i++)
			{
				if ((layered ? influence.Staleness[i] : Staleness(regions, i, tick)) > 0)
					return true;
			}

			return false;
		}

		// True when the memory's region index space moved (backing switch or zone re-cut)
		// since the last check — every id-keyed cache this module holds goes stale at once.
		bool RegionSpaceChanged(RegionMemory regions)
		{
			// DEV parity: the shadow pass never moves the live region index space (it has its own clears, see ShadowClearsDue).
			if (applyingShadow)
				return false;

			var zoned = regions.ZoneBacked;
			var generation = regions.Generation;
			if (zoned == lastRegionsZoned && generation == lastRegionsGeneration)
				return false;

			lastRegionsZoned = zoned;
			lastRegionsGeneration = generation;
			return true;
		}

		void DropRegionCaches()
		{
			// DEV parity: queue the same clear for the shadow at the feed position it happens at (deliveryClear: the hit being delivered is not yet applied).
			if (DangerFeedParity.Verify && DangerFeedArmed)
				shadowClears.Add(feed.Sequence - (deliveryClear ? 1 : 0));

			dangerByRegion.Clear();
			enemySpawnRegions = null;
			scoutTargets.Clear();
			frontierState.Clear();
			frontierMemory.Clear();
			regionCooloff.Clear();
#if CAMEO_DEV_LOGGING
			cooloffCredit?.ResetPending();
#endif
		}

		int Staleness(RegionMemory regions, int index, int tick)
		{
			var stalest = 0;
			foreach (var enemyRegions in regions.ByEnemy.Values)
			{
				var region = index < enemyRegions.Length ? enemyRegions[index] : null;
				var seenTick = region?.LastSeenTick ?? 0;
				var everSeen = region?.EverSeen ?? false;
				stalest = Math.Max(stalest, everSeen ? tick - seenTick : tick + Info.StaleAfterTicks);
			}

			if (regions.ByEnemy.Count == 0)
				stalest = tick + Info.StaleAfterTicks;

			return stalest;
		}

		HashSet<int> enemySpawnRegions;

		// Region indices of the map's mpspawn cells, minus the one this bot starts on. Read from the map's actor
		// definitions (as CheckPlayers does) — public, identical for every player, no world scan.
		// Recomputed whenever the index space moves (DropRegionCaches nulls the cache).
		HashSet<int> EnemySpawnRegions(RegionMemory regions)
		{
			if (enemySpawnRegions != null)
				return enemySpawnRegions;

			var own = regions.IndexOf(player.HomeLocation);

			// BOT-WORLD-MODEL-01 step 7 table 3 (row bwm_spawn_points): the cells come from the world table; the region mapping is this bot's own. No table = the read below.
			var shared = Info.UsesSharedSpawnCells ? world.WorldActor.TraitsImplementing<IBotMapModel>().FirstOrDefault()?.SpawnPoints : null;
			if (shared != null && shared.Ready)
			{
				enemySpawnRegions = SpawnRegionRules.RegionsOf(shared.Cells, regions.IndexOf, own);
#if CAMEO_DEV_LOGGING
				var old = OldEnemySpawnRegions(regions, own);
				if (!old.SetEquals(enemySpawnRegions))
				{
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"SPAWN-REGIONS MISMATCH player={player.PlayerName} table=[{string.Join(",", enemySpawnRegions.OrderBy(i => i))}] walk=[{string.Join(",", old.OrderBy(i => i))}]");
				}
				else if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"SPAWN-REGIONS parity player={player.PlayerName} regions={old.Count} cells={shared.Cells.Count}");
#endif
				return enemySpawnRegions;
			}

			enemySpawnRegions = OldEnemySpawnRegions(regions, own);
			return enemySpawnRegions;
		}

		// The per-bot read of the map's actor definitions (the code that ran before the table).
		HashSet<int> OldEnemySpawnRegions(RegionMemory regions, int own)
		{
			return world.Map.ActorDefinitions
				.Where(d => d.Value.Value == "mpspawn")
				.Select(d => new ActorReference(d.Value.Value, d.Value).Get<LocationInit>().Value)
				.Select(regions.IndexOf)
				.Where(i => i >= 0 && i != own)
				.ToHashSet();
		}

		int Interest(RegionMemory regions, int index)
		{
			var interest = 0;
			if (Info.EnemySpawnBonus > 0 && EnemySpawnRegions(regions).Contains(index))
				interest += Info.EnemySpawnBonus;

			if (Info.UseTargetIntelBias && mainTargetProvider != null)
			{
				var target = mainTargetProvider.MainTarget;
				if (target != null
					&& regions.ByEnemy.TryGetValue(target, out var targetRegions)
					&& index < targetRegions.Length && targetRegions[index] != null)
					interest += Info.TargetIntelBonus;
			}

			foreach (var enemyRegions in regions.ByEnemy.Values)
			{
				var region = index < enemyRegions.Length ? enemyRegions[index] : null;
				if (region != null)
					interest += (region.ArmyValue + region.DefenceValue + region.EconomyValue) * Info.RememberedValueWeight;
			}

			if (resourceMap != null && IsResourceSite(regions, index))
				interest += Info.ResourceSiteBonus;

			return interest;
		}

		const string OreAgeKnob = "scout.ore_age_interest_weight";
		int oreAgeKnobTick = int.MinValue;
		int oreAgeWeight;
		AblationLatch ablateScoutOreAge;
		readonly Dictionary<int, int> oreAgeBonuses = new();
		RegionMemory oreAgeRegions;
		int oreAgeMemoTick = int.MinValue;

		// The team view includes known empty cells; age is as of the last region refresh. No live amount is read.
		Dictionary<int, int> OreAgeInterest(RegionMemory regions)
		{
			if (!Info.ScoutOreAgeEnabled || ablateScoutOreAge.Off(player, AblationIds.ScoutOreAge) || resourceMap == null || teamMemory == null)
				return null;

			var tick = world.WorldTick;
			if (oreAgeMemoTick == tick && ReferenceEquals(oreAgeRegions, regions))
				return oreAgeBonuses;

			oreAgeMemoTick = tick;
			oreAgeRegions = regions;
			oreAgeBonuses.Clear();
			if (oreAgeKnobTick == int.MinValue || tick < oreAgeKnobTick || tick - oreAgeKnobTick >= 250)
			{
				oreAgeKnobTick = tick;
				oreAgeWeight = RefineryLearn.Resolve(ScoutKnobs, OreAgeKnob, Math.Clamp(Info.OreAgeInterestWeight, 0, 3000), 0, 3000);
			}

			if (oreAgeWeight == 0)
				return null;

			var result = oreAgeBonuses;
			for (var i = 0; i < resourceMap.GetIndicesLength(); i++)
			{
				if (!teamMemory.TryResourceIndiceView(resourceMap, i, out var view))
					continue; // The seam does not distinguish an absent indice from a global decline.
				if (view.EverCells <= 0 || view.OldestEverAgeTicks <= 0)
					continue;

				var region = regions.IndexOf(resourceMap.GetIndice(i).IndiceCenter);
				if (region < 0)
					continue;

				var bonus = OreAgeScore(oreAgeWeight, view.OldestEverAgeTicks);
				if (!result.TryGetValue(region, out var previous) || bonus > previous)
					result[region] = bonus;
			}

			return result;
		}

		internal static int OreAgeScore(int weight, int age) =>
			(int)((long)Math.Clamp(weight, 0, 3000) * Math.Clamp(age, 0, 2500) / 2500);

		static int OreAgeBonus(Dictionary<int, int> bonuses, int index) => bonuses != null && bonuses.TryGetValue(index, out var value) ? value : 0;

		bool IsResourceSite(RegionMemory regions, int index)
		{
			var count = resourceMap.GetIndicesLength();
			for (var i = 0; i < count; i++)
			{
				var indice = resourceMap.GetIndice(i);
				var cells = teamMemory != null && teamMemory.TryResourceIndiceView(resourceMap, i, out var believed) ? believed.Cells : indice.ResourceCellsCount;
				if (cells > 0 && regions.IndexOf(indice.IndiceCenter) == index)
					return true;
			}

			return false;
		}

		int DangerAt(int index)
		{
			if (!dangerByRegion.TryGetValue(index, out var mark))
				return 0;

			var age = world.WorldTick - mark.Tick;
			if (age > Info.DangerDecayTicks)
				return 0;

			return mark.Value;
		}

		static int DistancePenalty(RegionMemory regions, CPos from, int index)
		{
			return (regions.CenterOf(index) - from).Length / 64;
		}

		// M3-b S3b: the feed is armed for this owner: the owner's writer is on (DangerFeed01) and this module's switch is on. Resolved once.
		bool DangerFeedArmed
		{
			get
			{
				if (!Info.DangerFeedScout)
					return false;

				if (!feedResolved)
				{
					feedResolved = true;
					feed = TeamBrain.For(world, TeamBrain.TeamKey(world, player)).Board<DangerFeedBoard>();
				}

				return feed.ArmedFor(player);
			}
		}

		// K2, K3: applies the hits the team recorded since the last drain, in delivery order. Called before every read of the marks and before every
		// membership change or region reset in this module, so a hit is judged against the scout list and region index it had when it happened.
		void DrainDangerFeed()
		{
			if (!DangerFeedArmed)
				return;

			dangerBuffer.Clear();
			dangerCursor = feed.ReadSince(dangerCursor, dangerBuffer, out var dropped);
			dangerDropped += dropped;
			var first = dangerCursor - dangerBuffer.Count;
			applyingShadow = DangerFeedParity.Verify;
			for (var i = 0; i < dangerBuffer.Count; i++)
			{
				var ev = dangerBuffer[i];
				if (DangerFeedParity.Verify)
					ShadowClearsDue(first + i);

				if (ev.VictimOwner == player)
					ApplyAttack(ev, DangerFeedParity.Verify);
			}

			applyingShadow = false;
			if (DangerFeedParity.Verify)
			{
				ShadowClearsDue(dangerCursor);
				CheckMarksParity();
			}
		}

		// DEV parity and the drop check read this: a non-zero value means the ring overran this module (a parity failure).
		public int DangerFeedDropped => dangerDropped;

		// DEV parity: drains whose live and shadow danger marks differed (zero is the gate).
		public int DangerFeedMismatches => parityMismatches;

		// DEV parity: drains resynced after an expected N2, and drains deferred for F2. Reported, not mismatches.
		public int DangerFeedExpectedN2 => expectedN2;
		public int DangerFeedDeferred => deferredChecks;

		// DEV parity: applies the shadow clears queued at or before this feed position, in the order the live clears happened.
		void ShadowClearsDue(int position)
		{
			while (shadowClears.Count > 0 && shadowClears[0] <= position)
			{
				shadowClears.RemoveAt(0);
				shadowDangerByRegion.Clear();
			}
		}

		// DEV parity: the live marks (legacy path) and the shadow marks (feed path) must hold the same digest after every drain.
		// N2 (expected): the legacy path marked a disposed attacker, which the feed drops. The shadow resyncs to live, so the rest of the feed is still compared.
		// F2: while the region index space has moved since the last scan, the hits pending in the feed are keyed under the new ids and the live marks under
		// the old ones until the scan clears them. That check is deferred, not counted.
		void CheckMarksParity()
		{
			if (n2Noted)
			{
				n2Noted = false;
				expectedN2++;
				shadowDangerByRegion.Clear();
				foreach (var kv in dangerByRegion)
					shadowDangerByRegion[kv.Key] = kv.Value;

				return;
			}

			var regions = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.Regions;
			if (regions != null && (regions.ZoneBacked != lastRegionsZoned || regions.Generation != lastRegionsGeneration))
			{
				deferredChecks++;
				return;
			}

			if (!DangerFeedParity.Check("scout", world.WorldTick, MarksDigest(dangerByRegion), MarksDigest(shadowDangerByRegion)))
				parityMismatches++;
		}

		static string MarksDigest(Dictionary<int, (int Value, int Tick)> marks)
		{
			var text = new System.Text.StringBuilder();
			foreach (var kv in marks.OrderBy(kv => kv.Key))
				text.Append(kv.Key).Append('=').Append(kv.Value.Value).Append(',').Append(kv.Value.Tick).Append(';');

			return text.ToString();
		}

		// The attack response's danger mark, on the recorded facts (K4): the same gates and marks, at the event's own tick.
		void ApplyAttack(BotDangerEvent ev, bool shadow)
		{
			// DEV parity: with shadow set, the same body writes the shadow marks (the live name is taken by the local, so the body is unchanged).
			var dangerByRegion = shadow ? shadowDangerByRegion : this.dangerByRegion;

			if (!ev.AttackerAlive || !ev.AttackerInfo.HasTraitInfo<IOccupySpaceInfo>() || !scouts.Any(u => u.Actor.ActorID == ev.VictimId))
				return;

			var regions = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.Regions;
			if (regions == null)
				return;

			// Same index-space guard as the scan loop: a mark written under the new ids must not sit beside stale ones keyed under the old.
			if (RegionSpaceChanged(regions))
				DropRegionCaches();

			// SCOUT-FOG-FIX-01: an attacker in fog leaks nothing into the marks. Only the scout's own location and loss are marked.
			if (ScoutFogGuardOn && !ev.AttackerVisibleToVictimOwner)
			{
				if (!ev.VictimHasPosition)
					return;

				var ownValue = ev.VictimInfo.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				var ownIndex = regions.IndexOf(ev.VictimCell);
				dangerByRegion.TryGetValue(ownIndex, out var ownExisting);
				dangerByRegion[ownIndex] = (ownExisting.Value + Math.Max(1, ownValue), ev.Tick);
				return;
			}

			if (!ev.AttackerHasPosition)
				return;

			var value = ev.AttackerInfo.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			var index = regions.IndexOf(ev.AttackerLocation);
			dangerByRegion.TryGetValue(index, out var existing);
			dangerByRegion[index] = (existing.Value + Math.Max(1, value), ev.Tick);
		}

		void IBotRespondToAttack.RespondToAttack(IBot bot, Actor self, AttackInfo e)
		{
			// M3-b S3b: with the feed armed the mark is applied by DrainDangerFeed, never here.
			if (DangerFeedArmed && !DangerFeedParity.Verify)
				return;

			if (e.Attacker == null || !e.Attacker.Info.HasTraitInfo<IOccupySpaceInfo>() || !scouts.Any(u => u.Actor == self))
				return;

			var regions = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.Regions;
			if (regions == null)
				return;

			// Same index-space guard as the scan loop: a mark written under the new ids must
			// not sit beside stale ones keyed under the old.
			// DEV parity (N2): the feed drops a disposed attacker (AttackerAlive is false), so a mark this legacy path writes for one is the expected difference.
			if (DangerFeedParity.Verify && e.Attacker.Disposed)
				n2Noted = true;

			if (RegionSpaceChanged(regions))
			{
				deliveryClear = DangerFeedParity.Verify;
				DropRegionCaches();
				deliveryClear = false;
			}

			// SCOUT-FOG-FIX-01: an attacker in fog leaks nothing into the marks. Only the scout's own location and loss are marked.
			if (ScoutFogGuardOn && !e.Attacker.CanBeViewedByPlayer(player))
			{
				if (self.OccupiesSpace == null)
					return;

				var ownValue = self.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				var ownIndex = regions.IndexOf(self.Location);
				dangerByRegion.TryGetValue(ownIndex, out var ownExisting);
				dangerByRegion[ownIndex] = (ownExisting.Value + Math.Max(1, ownValue), world.WorldTick);
				return;
			}

			// ENGLOG-NRE-FIX: Location dereferences OccupiesSpace, null for an actor without IOccupySpace (no region to mark).
			if (e.Attacker.OccupiesSpace == null)
				return;

			var value = e.Attacker.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			var index = regions.IndexOf(e.Attacker.Location);
			dangerByRegion.TryGetValue(index, out var existing);
			dangerByRegion[index] = (existing.Value + Math.Max(1, value), world.WorldTick);
		}

		// E4 (addendum 03, Fable point 1): a mark stands for a killer the bot did not see and cannot be split into army and defence, so the army-only read
		// reports the whole mark (the mobile side of the fight quote). A defence the killer is later remembered as also counts in static until the mark ages out.
		int IBotRegionThreatProvider.RememberedArmyThreatAt(CPos cell)
		{
			var regions = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.Regions;
			return IsTraitDisabled || regions == null ? 0 : DangerAt(regions.IndexOf(cell));
		}

		// The 6c risk gate reads scout-loss marks through this CA-side interface;
		// a region that killed a scout counts its attacker's cost as threat.
		int IBotRegionThreatProvider.RememberedEnemyThreatAt(CPos cell)
		{
			DrainDangerFeed();
			var regions = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.Regions;
			return IsTraitDisabled || regions == null ? 0 : DangerAt(regions.IndexOf(cell));
		}

		// CRAWL FULL COMMIT S3 (ruling B1 b): a danger mark older than maxAgeTicks counts as unknown (the mark's own decay still applies).
		int IBotRegionThreatProvider.RememberedEnemyThreatAt(CPos cell, int maxAgeTicks)
		{
			DrainDangerFeed();
			var regions = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.Regions;
			if (IsTraitDisabled || regions == null)
				return 0;

			var index = regions.IndexOf(cell);
			return dangerByRegion.TryGetValue(index, out var mark) && world.WorldTick - mark.Tick <= maxAgeTicks ? DangerAt(index) : 0;
		}
	}
}
