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
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;
using CAAIUtils = OpenRA.Mods.CA.AIUtils;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// GC-1 (AI_ARCHITECTURE §12.19): the garrison contest. The A/B finding was that genericbot never fought for
	// neutral garrisonables - LoadGarrisonerBotModuleCA only drafts units that are IsIdle *and* unsquad-owned,
	// and on the new stack squads absorb every infantryman first, so the civilian bunkers went to the classic
	// bot by default and then shot the assaults apart. This module is the genericbot answer, in two passes:
	//
	//  - Contest: lease a small infantry contingent (BotLeasePurpose.Garrison, the §19.6 contract, so squads
	//    cannot re-draft the walkers mid-trip) and send it into the best reachable neutral garrisonable in the
	//    explored frontier - capacity-weighted nearest-first, early enough to beat the enemy to it. Targets are
	//    gated on what the seat has seen (live) or remembers (last-known frozen record), so the bot only claims what it has actually scouted.
	//  - Clear: enemy-occupied garrisonables (enemy-owned via ChangeOwnerOnGarrisoner, or remembered as
	//    garrisonable defences through IBotRememberedDefenceProvider - both fog-honest) are published as Raid
	//    missions on the IBotMissionProvider seam. Squads stay the execution authority: the assault goes through
	//    SiegeEvaluator's stand-off / artillery-first verdicts, so a garrison is bombarded down before infantry
	//    are committed instead of fed in one by one. Mission Id `raid:garrison_<cell>:r<zone>` keeps the
	//    attempt lineage per building.
	//
	// Denial is emergent: an enemy engineer/infantry column walking at a garrison we want produces the same
	// contest claim; once the building flips enemy it becomes a published Raid target, so it does not stay
	// enemy property for free.
	//
	// Owns its slice alone per the one-owner rule: when this module is armed, `LoadGarrisonerBotModuleCA@Infantry`
	// is disarmed for genericbot in ai.yaml (the classic stack keeps it untouched), exactly like
	// EngineerBotModule yields RepairBridge to BridgeRepairBotModule under cn3_bridge_repair.
	[TraitLocation(SystemActors.Player)]
	[Desc("Contests neutral garrisonable buildings with leased infantry and publishes Raid missions against enemy-occupied garrisons.")]
	public partial class GarrisonContestBotModuleInfo : ConditionalTraitInfo
	{
		[Desc("Ticks between contest/clear scans.")]
		public readonly int ScanInterval = 100;

		[Desc("How far (cells) from the frontier anchor a neutral garrisonable may be before it is ignored.")]
		public readonly int ContestRadiusCells = 80;

		[Desc("Idle infantry beyond this floor are contest-eligible - squad formation is never starved to man bunkers.")]
		public readonly int MinimumSpareInfantry = 2;

		[Desc("Occupied weight to aim for per claimed garrison (<= the building's own MaxWeight).")]
		public readonly int DesiredOccupancyWeight = 4;

		[Desc("Cap on distinct garrisons with walkers en route at once.")]
		public readonly int MaxConcurrentClaims = 4;

		[Desc("Cap on total infantry leased for contest claims at once.")]
		public readonly int MaxLeasedWalkers = 12;

		[Desc("Publish Raid missions against enemy-occupied garrisonables on the IBotMissionProvider seam.")]
		public readonly bool PublishClearRaids = true;

		[Desc("Mission Priority for garrison-clear raids (MasterAi raids derive 0-100 from economy share).")]
		public readonly int ClearRaidPriority = 55;

		[Desc("RequiredValue = remembered garrison value times this percent / 100 (rule-4 commit ratio convention).")]
		public readonly int ClearRaidForcePercent = 150;

		[Desc("Ticks a taken clear raid stays reserved before it may be republished.")]
		public readonly int MissionReservationTicks = 2500;

		[Desc("Value priced per remembered garrison seat when the fog memory carries none (dormant-arm default).")]
		public readonly int GarrisonSeatValue = 120;

		[Desc("TC-2e (AI_ARCHITECTURE §12.17): yield a contest target an outranking allied bot already claims",
			"(published on the team blackboard - lower ClientIndex wins), and stand an in-flight claim down",
			"when an outranking ally's claim lands on its cell. Inert in 1v1 - no allied broadcasts exist.")]
		public readonly bool UseTeamCaptureClaims = false;

		[Desc("BF-2 (AI_ARCHITECTURE §12.26): prefer contest targets in the caller's deterministic",
			"shard (hash of the target cell mod team size) - two allies picking the same garrison",
			"inside one snapshot interval can't be arbitrated by an unpublished claim. Orders, never",
			"filters: out-of-shard targets stay eligible once the own tier is exhausted.")]
		public readonly bool PreferShardCaptureTargets = false;

		[Desc("Ticks a contest claim may run with no walker inside before it stands down (DORMANT stuck).",
			"A wedged but living walker renews its lease forever - the claim would otherwise never close.")]
		public readonly int ClaimTimeoutTicks = 7500;

		[Desc("Base tick backoff per consecutive lost_units/x_contest_lost close on the same building;",
			"the wait scales with the failure streak and clears when a claim lands. Feeding walkers into",
			"a defended approach is the suicide this module exists to avoid.")]
		public readonly int ContestRetryCooldownTicks = 2500;

		[Desc("CIVIL-GARRISON-01: when a contestable garrison is known but too few spare garrison-capable infantry stand idle, ask the unit builder for the missing ones",
			"(the cheapest buildable infantry that can fight from a garrison). Off = the contest only uses what the squads left over.")]
		public readonly bool RequestGarrisonInfantry = false;

		[Desc("CIVIL-GARRISON-01: most infantry one pass may ask for (a safety bound).")]
		public readonly int GarrisonDemandCap = 4;

		[Desc("GARRISON-FIT-01: fill each garrison with the nearest walker that fits the capacity left, instead of stopping at the nearest walker when that one does not fit.",
			"Off = the old fill (a walker that does not fit ends the fill for that garrison). Row gc_garrison_fit ablates it (DEV).")]
		public readonly bool GarrisonFitNearest = false;

		public override object Create(ActorInitializer init) { return new GarrisonContestBotModule(init.Self, this); }
	}

	public partial class GarrisonContestBotModule : ConditionalTrait<GarrisonContestBotModuleInfo>, IBotTick, IBotMissionProvider,
		IBotCaptureClaimSource, ITransportOrderRefusal
	{
		void ITransportOrderRefusal.TransportOrderRefused(Actor unit)
		{
			foreach (var walkers in claimWalkers.Values)
				if (walkers.Remove(unit))
					return;
		}

		const string LeaseOwner = nameof(GarrisonContestBotModule);

		readonly World world;
		readonly OpenRA.Player player;

		AblationLatch ablateGarrisonContest; // CIVIL-GARRISON-01 row gc_garrison_contest (DEV provider only; release = on)
		AblationLatch ablateTeamCaptureClaims; // TEAM-HIVEMIND-01 slice 5 hook bf_team_capture_claims (DEV provider only; release = on)
		AblationLatch ablateTeamCaptureShard; // TEAM-HIVEMIND-01 slice 5 hook bf_capture_shard (DEV provider only; release = on)
		AblationLatch ablateGarrisonFit; // GARRISON-FIT-01 row gc_garrison_fit (DEV provider only; release = on)

		// Building ActorID -> walkers en route. Released on arrival, death, or the building leaving neutral hands.
		readonly Dictionary<uint, List<Actor>> claimWalkers = new();
		HashSet<Actor> strictActiveWalkers;

		// TC-2e: the claimed garrison's cell per ActorID - buildings do not move, so it is written once at claim
		// time and dropped with the claim. This is what CaptureClaimPositions publishes to the blackboard.
		readonly Dictionary<uint, CPos> claimCells = new();

		// Tick each claim was issued - a claim whose walkers never arrive (wedged but alive renews the lease
		// forever) must still terminalize, or its card hangs open for the rest of the match.
		readonly Dictionary<uint, int> claimStartTicks = new();

		// Consecutive bleeding closes per building and the resulting re-contest block - escalating backoff on
		// lost_units/x_contest_lost, cleared when a claim lands.
		readonly Dictionary<uint, int> contestFailures = new();
		readonly Dictionary<uint, BotCooldown> contestCooldowns = new();
		readonly Dictionary<string, int> raidReservations = new();
		List<BotMission> missions = [];
		IBotZoneTopology zoneTopology;
		IBotRememberedDefenceProvider[] defenceProviders;
		bool providersSearched;
		BotPeriod scanTicks; // STAGGER-06 F1
		IBotRequestUnitProduction[] requestUnitProduction;

#if CAMEO_DEV_LOGGING
		public CameoLogHub JoinHub { private get; set; }
#endif
		public GarrisonContestBotModule(Actor self, GarrisonContestBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
			scanTicks = BotPeriod.F1(player.World.WorldTick, BotRng.For(player, nameof(GarrisonContestBotModule)).Next(Info.ScanInterval), Info.ScanInterval);
		}

		protected override void TraitDisabled(Actor self)
		{
			var leases = BotUnitLeases.Of(player);
			foreach (var walkers in claimWalkers.Values)
				foreach (var walker in walkers)
					BotMissionLease.EndExact(leases, walker, LeaseOwner, BotLeasePurpose.Garrison);

			claimWalkers.Clear();
			claimCells.Clear();
			claimStartTicks.Clear();
			flankClaims.Clear();
			scoutCells.Clear();
			contestFailures.Clear();
			contestCooldowns.Clear();
		}

		void IBotTick.BotTick(IBot bot)
		{
			if (!scanTicks.TryFire(BotVisitClock.Of(bot)))
				return;

			if (ablateGarrisonContest.Off(player, AblationIds.GarrisonContest))
				return;

			if (!providersSearched)
			{
				providersSearched = true;
				zoneTopology = player.PlayerActor.TraitsImplementing<IBotZoneTopology>().FirstEnabledTraitOrDefault();
				defenceProviders = player.PlayerActor.TraitsImplementing<IBotRememberedDefenceProvider>().ToArray();
			}

			var leases = BotUnitLeases.Of(player);
			TickContests(bot, leases);
			if (Info.PublishClearRaids)
				TickClearMissions();
		}

		static bool IsInside(Actor a) =>
			a.TraitOrDefault<Garrisoner>()?.Transport != null || a.TraitOrDefault<Passenger>()?.Transport != null;

		static bool CanFightFromGarrison(Actor actor) => CanFightFromGarrison(actor.Info);

		static bool CanFightFromGarrison(ActorInfo info)
		{
			return info.TraitInfoOrDefault<GarrisonerInfo>() != null &&
				info.TraitInfos<ArmamentInfo>()
					.Any(a => string.Equals(a.Name, "garrisoned", StringComparison.OrdinalIgnoreCase));
		}

		// CIVIL-GARRISON-01 FIX (fog memory): one contest candidate. A building in view is read live; an unseen one exists only as the seat's last-known
		// (frozen) record. Candidates are built from those two sources, so a building destroyed while unseen stays a candidate until the seat looks again
		// (enumerating live actors made it vanish exactly when it died, which leaked the unseen destruction). See GarrisonContestRules.ObserveGarrison.
		sealed class ContestCandidate
		{
			public uint Id;
			public CPos Cell;
			public WPos Center;
			public string Name;
			public int MaxWeight;
			public Actor Live;
			public FrozenActor Frozen;
			public long FlankScore; // GARRISON-FLANK-01: 0 with the row off or no crawl axis
			public long AllValue; // GARRISON-ALL: the learned-weight value, 0 with the row off
			public int PmFlank, PmMiddle, PmTech, PmCover; // GARRISON-ALL: the four permille parts of the value
		}

		// CIVIL-GARRISON-01: the cheapest infantry the seat can build that fights from a garrison (null = none buildable now).
		// T7: read from the shared production census (the units of the building-hosted queues in a hybrid game), cheapest then ordinal name; null on Resume / Defer (no request is made from partial or missing data).
		IBotProductionCensus census;
		bool censusResolved;
		readonly List<CensusCandidate> censusScratch = new();

		IBotProductionCensus Census
		{
			get
			{
				if (!censusResolved)
				{
					censusResolved = true;
					census = player.PlayerActor.TraitOrDefault<IBotProductionCensus>();
				}

				return census;
			}
		}

		ActorInfo PickGarrisonInfantry() =>
			ProductionCensusPick.Cheapest(Census, ai => CanFightFromGarrison(ai), ai => ai.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? int.MaxValue, censusScratch).Item;

		// SHARED-INDEX-02 slice 2: the own buildings from the shared own-asset index when it is armed (same actors, same id order; a garrisoned house joins it
		// with the owner change), else every Building of the world as before. The three callers keep their own owner and life tests.
		OwnAssetsReader ownAssetsReader;

		IEnumerable<Actor> OwnBuildingsOrWalk()
		{
			ownAssetsReader ??= new OwnAssetsReader(player);
			return (IEnumerable<Actor>)ownAssetsReader.OfOrNull(OwnAssetClass.Building) ?? world.ActorsHavingTrait<Building>();
		}

		// The contested-buildings frontier anchor: centroid of our own buildings; null until the yard deploys.
		CPos? FrontierAnchor()
		{
			// Trait-indexed (CM FIX R_CIVIL_GARRISON_01_F1FA7D80_01): walks the Building trait list, not every actor of the world.
			var buildings = OwnBuildingsOrWalk()
				.Where(a => a.Owner == player && a.IsInWorld && !a.IsDead)
				.ToArray();
			if (buildings.Length == 0)
				return null;

			return new CPos(
				(int)buildings.Average(b => (long)b.Location.X),
				(int)buildings.Average(b => (long)b.Location.Y));
		}

		void TickContests(IBot bot, IBotUnitLeases leases)
		{
			// TC-2e (§12.17): the cells outranking allied bots already claim, off the team blackboard —
			// one read per pass. Flag off or 1v1 leaves null and every gate below is the no-op it is today.
			HashSet<WPos> claimsAhead = null;
			if (Info.UseTeamCaptureClaims && !ablateTeamCaptureClaims.Off(player, AblationIds.TeamCaptureClaims))
				claimsAhead = TeamBlackboard.ClaimsAheadOf(TeamBlackboard.CollectBroadcasts(player), player.InternalName);

			// BF-2 (§12.26): the deterministic shard tier — in-shard targets sort first,
			// out-of-shard stays eligible after them. Size 1 makes every tier 0, the no-op.
			var shardSize = 1;
			var shardRank = 0;
			if (Info.PreferShardCaptureTargets && !ablateTeamCaptureShard.Off(player, AblationIds.TeamCaptureShard))
				(shardRank, shardSize) = TeamBlackboard.ClaimRank(player);

			int ShardTier(ContestCandidate garrison) =>
				CaptureRules.CaptureShardTier(shardRank, shardSize, TeamBlackboard.CaptureShard(garrison.Cell, shardSize));

			// Housekeeping first: drop walkers that arrived, died, lost their lease, or whose target stopped being neutral.
			var strictTransport = leases is BotUnitLeaseRegistry { StrictTransportOrdersOn: true };
			var prune = new List<(uint Building, bool AnyInside, bool Superseded, bool TimedOut, bool WalkersLost)>();
			foreach (var (building, walkers) in claimWalkers)
			{
				var anyInside = false;
				var walkersLost = false;
				var superseded = false;
				var timedOut = false;

				// Standing down a claim is the same shape whoever asks: leases released, the walkers that are
				// still outside get a Stop or a queued EnterGarrison would capture the building anyway.
				void StandDownWalkers()
				{
					// Order before release: a Stop issued while the lease is still held reads as the claim's
					// own last act at the order gate; releasing first would leave the Stop unattributed and
					// the next module's order inside the window counts as crossed, not a hand-off.
					foreach (var w in walkers)
					{
						var stop = !w.IsDead && w.IsInWorld && w.Owner == player && !IsInside(w) ? new Order("Stop", w, false) : null;
#if CAMEO_DEV_LOGGING
						var standDownTrace = JoinHub?.Join;
						var priorId = standDownTrace?.GarrisonId ?? -1L;
						if (standDownTrace != null)
							standDownTrace.GarrisonId = building;
						try
						{
#endif
							if (stop != null && leases != null && leases.TransportPartingLeaseOn)
								BotMissionLease.OrderThenPart(bot.QueueOrder, leases, w, LeaseOwner, stop, BotLeasePurpose.Garrison, 25);
							else if (BotMissionLease.PartingHelperOn(leases))
								BotMissionLease.OrderThenRelease(bot.QueueOrder, leases, w, LeaseOwner, stop, BotLeasePurpose.Garrison);
							else
							{
								if (stop != null)
									bot.QueueOrder(stop);

								BotMissionLease.EndExact(leases, w, LeaseOwner, BotLeasePurpose.Garrison);
							}
#if CAMEO_DEV_LOGGING
						}
						finally
						{
							if (standDownTrace != null)
								standDownTrace.GarrisonId = priorId;
						}
#endif
					}

					walkers.Clear();
				}

				// TC-2e: the claim lost arbitration to a lower-index ally. The walkers stand down through the
				// stale-claim path — released, the entry pruned.
				if (GarrisonContestRules.SupersedesClaim(claimsAhead != null,
					claimCells.TryGetValue(building, out var claimedCell),
					() => claimsAhead.Contains(world.Map.CenterOfCell(claimedCell))))
				{
					superseded = true;
					// IsInside calls TraitOrDefault on destroyed actors, so the guards run inside the predicate.
					anyInside = walkers.Any(w => !w.IsDead && w.IsInWorld && w.Owner == player && IsInside(w));
					StandDownWalkers();
				}
				else if (GarrisonContestRules.ClaimTimedOut(claimStartTicks.TryGetValue(building, out var started),
					world.WorldTick - started, Info.ClaimTimeoutTicks))
				{
					// The walkers never arrived and never died - wedged on a dead-end path but still alive, so
					// the lease heartbeat renews forever. Stand them down and close the card honestly.
					timedOut = true;
					StandDownWalkers();
				}
				else
				{
					// Before this window an idle walker may still have the approach or entry in the order FIFO.
					var idleGraceElapsed = strictTransport && claimStartTicks.TryGetValue(building, out var claimStarted) &&
						GarrisonContestRules.IdleGraceElapsed((long)world.WorldTick - claimStarted, LeaseHeartbeatTicks());
					var retiredIdle = false;
					walkers.RemoveAll(w =>
					{
						// IsInside calls TraitOrDefault - destroyed actors throw, so the guards must run first.
						var valid = !w.IsDead && w.IsInWorld && w.Owner == player;
						var inside = valid && IsInside(w);
						var idleOutside = idleGraceElapsed && valid && w.IsIdle && !inside;
						var done = GarrisonContestRules.WalkerDone(inside, w.IsDead, w.IsInWorld, w.Owner == player,
							idleOutside,
							() => leases == null || !leases.TryClaim(w, LeaseOwner, BotLeasePurpose.Garrison, LeaseHeartbeatTicks()));
						if (done)
						{
							anyInside |= inside;
							walkersLost |= w.IsDead || !w.IsInWorld; // own unit lost on the way: own-unit knowledge, the same whatever the hidden state of the building
							retiredIdle |= idleOutside;
							BotMissionLease.EndExact(leases, w, LeaseOwner, BotLeasePurpose.Garrison);
						}

						return done;
					});

					// Even an unseen house with an Unknown result must not immediately take the same walker again.
					if (retiredIdle && (!contestCooldowns.TryGetValue(building, out var retry) || retry.Ready(world.WorldTick)))
					{
						retry.Start(world.WorldTick, Info.ContestRetryCooldownTicks);
						contestCooldowns[building] = retry;
					}
				}


				if (walkers.Count == 0)
					prune.Add((building, anyInside, superseded, timedOut, walkersLost));
			}

			foreach (var (id, anyInside, superseded, timedOut, walkersLost) in prune)
			{
				claimWalkers.Remove(id);
				CPos? claimCell = claimCells.TryGetValue(id, out var closedCell) ? closedCell : null;
				claimCells.Remove(id);
				claimStartTicks.Remove(id);
				flankClaims.Remove(id);
				WriteClaimClosed(id, claimCell, anyInside, walkersLost, superseded, timedOut);
			}

			ResetScanCounters();
			RefreshScoutCells();
			if (GarrisonContestRules.ClaimsFull(claimWalkers.Count, MaxClaims()))
			{
				GarrisonRow("claims_full");
				return;
			}

			var anchor = FrontierAnchor();
			if (anchor == null)
			{
				GarrisonRow("no_anchor");
				return;
			}

			var radiusSq = (long)Info.ContestRadiusCells * Info.ContestRadiusCells;

			// Neutral-owned only: ChangeOwnerOnGarrisoner flips occupied buildings to the garrisoner's owner,
			// so a neutral-owned garrisonable is enterable; an enemy one is a clear-mission target instead.
			// Fog-honest (CIVIL-GARRISON-01): explored is NOT seen. A building in view is read live; an unseen one only by its last-known (frozen)
			// record; one never seen is unknown, so the contest can only claim what the seat has actually looked at.
			var anchorCell = anchor.Value;
			bool Contestable(ContestCandidate c, (bool Known, bool Alive, bool Neutral, bool HasSpace) o)
			{
				var ok = GarrisonContestRules.IsContestable(o.Alive, o.Neutral, o.HasSpace,
					claimWalkers.ContainsKey(c.Id),
					contestCooldowns.TryGetValue(c.Id, out var cooldown) && !cooldown.Ready(world.WorldTick),
					claimsAhead != null && claimsAhead.Contains(world.Map.CenterOfCell(c.Cell)),
					o.Known,
					(c.Cell - anchorCell).LengthSquared <= radiusSq);
				if (!ok)
					CountRejection(o.Alive, o.Neutral, o.HasSpace, (c.Cell - anchorCell).LengthSquared <= radiusSq);

				return ok;
			}

			var listed = new HashSet<uint>();
			var contestable = new List<ContestCandidate>();

			// Source 1: buildings in view right now, read live (the same fog check the rest of the stack uses).
			foreach (var a in world.ActorsHavingTrait<Garrisonable>())
			{
				if (!a.CanBeViewedByPlayer(player))
					continue;

				scanLiveSeen++;
				var maxW = a.Info.TraitInfoOrDefault<GarrisonableInfo>()?.MaxWeight ?? 0;
				var seenCandidate = new ContestCandidate
				{
					Id = a.ActorID,
					Cell = a.Location,
					Center = a.CenterPosition,
					Name = a.Info.Name,
					MaxWeight = maxW,
					Live = a
				};
				var seen = GarrisonContestRules.ObserveGarrison(true, a.IsInWorld && !a.IsDead,
					a.Owner.RelationshipWith(player) == PlayerRelationship.Neutral, a.Trait<Garrisonable>().HasSpace(1), false, false, maxW);
				if (Contestable(seenCandidate, (seen.Known, seen.Alive, seen.Neutral, seen.HasSpace)) && listed.Add(seenCandidate.Id))
					contestable.Add(seenCandidate);
			}

			// Source 2: buildings under fog, from the last-known records only (Visible = the actor is under fog and the record is what the seat knows).
			// A building destroyed while unseen keeps its record, so it stays a candidate until a walker looks again: the live actor list is never consulted for it.
			var frozenLayer = player.FrozenActorLayer;
			if (frozenLayer != null)
			{
				foreach (var fa in frozenLayer.FrozenActorsInCircle(world, world.Map.CenterOfCell(anchorCell), WDist.FromCells(Info.ContestRadiusCells), false))
				{
					if (!fa.Visible || listed.Contains(fa.ID))
						continue;

					var garrisonInfo = fa.Info.TraitInfoOrDefault<GarrisonableInfo>();
					if (garrisonInfo == null)
						continue;

					scanFrozenSeen++;
					var rememberedCandidate = new ContestCandidate
					{
						Id = fa.ID,
						Cell = new CPos(fa.Footprint.Min(p => p.U), fa.Footprint.Min(p => p.V)),
						Center = fa.CenterPosition,
						Name = fa.Info.Name,
						MaxWeight = garrisonInfo.MaxWeight,
						Frozen = fa
					};
					var remembered = GarrisonContestRules.ObserveGarrison(false, false, false, false, true,
						fa.Owner.RelationshipWith(player) == PlayerRelationship.Neutral, garrisonInfo.MaxWeight);
					if (Contestable(rememberedCandidate, (remembered.Known, remembered.Alive, remembered.Neutral, remembered.HasSpace)) && listed.Add(rememberedCandidate.Id))
						contestable.Add(rememberedCandidate);
				}
			}

			// GARRISON-FLANK-01: with the row on and a crawl axis, houses ahead of and beside the axis come first (score descending), the rest keep the old order.
			var flankActive = ScoreCandidates(contestable);
			// GARRISON-ALL: with that row on, the one learned value (flank + middle + tech + coverage) replaces the flank score as the sort key; nothing is removed.
			var allActive = ScoreAll(contestable, anchorCell);
			var ranked = contestable.OrderBy(ShardTier);
			if (allActive)
				ranked = ranked.ThenByDescending(c => c.AllValue);
			else if (flankActive)
				ranked = ranked.ThenByDescending(c => c.FlankScore);

			var candidates = ranked
				.ThenBy(c => GarrisonContestRules.ContestRankKey((c.Cell - anchorCell).LengthSquared, c.MaxWeight))
				.ToList();
			if (candidates.Count == 0)
			{
				GarrisonRow("no_candidate");
				return;
			}

			// The spare-infantry buffer: only what exceeds the floor may walk, and only walkers that can
			// actually fight from a garrison - a rifleman that cannot shoot through a port is wasted weight.
			HashSet<Actor> alreadyWalking = null;
			if (strictTransport)
			{
				alreadyWalking = strictActiveWalkers ??= new();
				foreach (var walkers in claimWalkers.Values)
					foreach (var walker in walkers)
						alreadyWalking.Add(walker);
			}

			// Trait-indexed: only actors that carry the Garrisoner trait (CanFightFromGarrison needs GarrisonerInfo), not every actor of the world.
			var capable = world.ActorsHavingTrait<Garrisoner>()
				.Where(a => a.Owner == player
					&& !TransportOrderAdmission.AlreadyWalking(alreadyWalking, a)
					&& GarrisonContestRules.IsContestWalker(a.IsInWorld && !a.IsDead, a.IsIdle,
						CanFightFromGarrison(a), BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner)))
				.OrderBy(a => a.ActorID)
				.ToList();
			alreadyWalking?.Clear();
			var pool = capable.Skip(SpareFloor()).ToList();
			scanCapable = capable.Count;
			scanPool = pool.Count;

			// CIVIL-GARRISON-01: a known contestable garrison and too few spare infantry that exist: ask the unit builder (posted before the pool check below,
			// or a seat with no spare infantry would never get any). Requested and in-production units only reduce the ask; only idle ones standing here count as ready.
			if (Info.RequestGarrisonInfantry)
				RequestGarrisonInfantry(bot, DemandWalkers(candidates, flankActive), capable.Count, DemandCap());

			if (pool.Count == 0)
			{
				GarrisonRow(capable.Count > 0 ? "below_floor" : "no_capable", candidates.Count, NearestCells(candidates, anchorCell));
				return;
			}

			var leased = claimWalkers.Values.Sum(w => w.Count);
			var flankMax = flankActive ? FlankMaxHouses() : 0;
			var flankWalkers = flankActive ? FlankWalkers() : 0;
			foreach (var garrison in candidates)
			{
				if (GarrisonContestRules.CapacityReached(claimWalkers.Count, MaxClaims(), leased, Info.MaxLeasedWalkers, pool.Count))
					break;

				// GARRISON-FLANK-01: a house that scores on the crawl axis takes the learned few walkers (the USER sent one), up to the learned house count; the rest as before.
				// Past the learned house count a flank-scored house is left alone (it would otherwise take the larger ordinary claim); houses off the axis go on as before.
				if (flankActive && garrison.FlankScore > 0 && flankClaims.Count >= flankMax)
					continue;

				var flankPick = flankActive && garrison.FlankScore > 0;
				var desired = flankPick
					? Math.Min(garrison.MaxWeight, flankWalkers)
					: GarrisonContestRules.DesiredWalkers(garrison.MaxWeight, Info.DesiredOccupancyWeight);
				var walkers = new List<Actor>();
				// A building in view is read live; Garrisonable.HasSpace already adds the occupants and the reserved weight, so only the walkers picked here are passed in.
				// An unseen garrison is read by its last-known record (empty: a neutral-owned building holds nobody), never by its live occupancy.
				var garrisonable = garrison.Live?.Trait<Garrisonable>();
				var maxWeight = garrison.MaxWeight;
				bool Fits(int used, int extra) => garrisonable != null
					? garrisonable.HasSpace(used + extra)
					: GarrisonContestRules.RememberedFits(maxWeight, used, extra);
				// GARRISON-FIT-01 (switch GarrisonFitNearest, row gc_garrison_fit): the pool is sorted once per garrison (distance, then ActorID) and the nearest
				// walker that fits the capacity left is taken. A walker that does not fit is skipped, so a smaller unit further away still goes in. Off = the old fill below.
				var fitNearest = Info.GarrisonFitNearest && !ablateGarrisonFit.Off(player, AblationIds.GarrisonFit);
				var byDistance = fitNearest
					? pool.OrderBy(p => (p.CenterPosition - garrison.Center).HorizontalLengthSquared).ThenBy(p => p.ActorID).ToList()
					: null;
				for (var weight = 0; GarrisonContestRules.FitsOneMore(weight, desired, pool.Count, leased, Info.MaxLeasedWalkers, Fits(weight, 1));)
				{
					Actor pick = null;
					var w = 0;
					if (fitNearest)
					{
						foreach (var candidate in byDistance)
						{
							var candidateWeight = candidate.Info.TraitInfoOrDefault<GarrisonerInfo>().Weight;
							if (Fits(weight, candidateWeight))
							{
								pick = candidate;
								w = candidateWeight;
								break;
							}
						}

						if (pick == null)
							break;

						byDistance.Remove(pick);
					}
					else
					{
						pick = pool
							.OrderBy(p => (p.CenterPosition - garrison.Center).HorizontalLengthSquared)
							.First();
						w = pick.Info.TraitInfoOrDefault<GarrisonerInfo>().Weight;
						if (!Fits(weight, w))
							break;
					}

					pool.Remove(pick);
					weight += w;
					leased++;
					walkers.Add(pick);
				}

				if (walkers.Count == 0)
					continue;

				// The claimed set is leased before the orders go out, so a squad pass in the same tick
				// cannot draft a walker mid-decision. AttackMove carries them through incidental contact;
				// the queued EnterGarrison finishes the job - same shape as LoadGarrisonerBotModuleCA.
				var claimed = new List<Actor>();
				foreach (var walker in walkers)
					if (leases == null || leases.TryClaim(walker, LeaseOwner, BotLeasePurpose.Garrison, LeaseHeartbeatTicks()))
						claimed.Add(walker);

				if (claimed.Count == 0)
					continue;

				claimWalkers[garrison.Id] = claimed;
				claimCells[garrison.Id] = garrison.Cell;
				claimStartTicks[garrison.Id] = world.WorldTick;
				if (flankPick)
					flankClaims.Add(garrison.Id);

				scanIssued++;
				GarrisonRow("ordered", candidates.Count, NearestCells(candidates, anchorCell), garrison.Id, garrison.Name, garrison.FlankScore, garrison);
#if CAMEO_DEV_LOGGING
				var claimTrace = JoinHub?.Join;
				var priorId = claimTrace?.GarrisonId ?? -1L;
				if (claimTrace != null)
					claimTrace.GarrisonId = garrison.Id;
				try
				{
#endif
					bot.QueueOrder(new Order("AttackMove", null, Target.FromCell(world, garrison.Cell), false, groupedActors: claimed.ToArray()));
					bot.QueueOrder(new Order("EnterGarrison", null, garrison.Live != null ? Target.FromActor(garrison.Live) : Target.FromFrozenActor(garrison.Frozen), true, groupedActors: claimed.ToArray()));
#if CAMEO_DEV_LOGGING
				}
				finally
				{
					if (claimTrace != null)
						claimTrace.GarrisonId = priorId;
				}
#endif

#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				{
					var line = $"AI ({player.ClientIndex}): GC-1 contest claim on {garrison.Name} {garrison.Id} at {garrison.Cell} - {claimed.Count} walkers leased, at tick {world.WorldTick}";
					Log.Write("debug", line);
					CAAIUtils.BotDebug(line);
				}
#endif
				BotMissionLog.Write(new BotMissionRecord
				{
					Player = player,
					MissionId = $"garrison_contest:a{garrison.Id}",
					Event = BotMissionEvent.Published,
					Executor = nameof(GarrisonContestBotModule),
					MissionType = "garrison_contest",
					TargetCell = garrison.Cell,
					Units = claimed.Count,
					Tick = world.WorldTick
				});
			}

			if (scanIssued == 0)
				GarrisonRow("no_walkers", candidates.Count, NearestCells(candidates, anchorCell));
		}

		void RequestGarrisonInfantry(IBot bot, int desired, int readyCapable, int cap)
		{
			var requesters = requestUnitProduction ??= player.PlayerActor.TraitsImplementing<IBotRequestUnitProduction>().ToArray();
			var requester = requesters.FirstOrDefault();
			if (requester == null)
				return;

			var shortfall = GarrisonContestRules.GarrisonDemand(SpareFloor(), desired, readyCapable, 0, cap);
			if (shortfall == 0)
				return;

			var pick = PickGarrisonInfantry();
			if (pick == null)
				return;

			var inFlight = requester.RequestedProductionCount(bot, pick.Name)
				+ (Census?.InFlight(pick.Name) ?? 0);
			var demand = GarrisonContestRules.GarrisonDemand(SpareFloor(), desired, readyCapable, inFlight, cap);
			for (var i = 0; i < demand; i++)
				requester.RequestUnitProduction(bot, pick.Name);
		}

		// Every resolved contest claim writes a terminal card line - occupied, lost to the enemy, target
		// destroyed, or the walkers died in transit. Without it the archive holds open claims forever.
		void WriteClaimClosed(uint building, CPos? claimCell, bool anyInside, bool walkersLost, bool superseded = false, bool timedOut = false)
		{
			// FOG FIX (terminal): the outcome comes from own units and from what the seat can SEE or remember, never from the live state of an unseen building.
			// The live actor is read only inside the in-view branch of the rule (lazy readers); an unseen outcome is Unknown and neutral.
			var actor = world.GetActorById(building);
			// Own building: an owner always sees its own building, so this read cannot differ between hidden worlds (the one eager read, kept for that reason).
			var ownedByUs = actor != null && !actor.IsDead && actor.Owner == player;
			var inView = claimCell != null && player.Shroud.IsVisible(claimCell.Value);
			var memory = player.FrozenActorLayer?.FromID(building);
			var hasMemory = memory != null && memory.IsValid;
			var memoryEnemy = hasMemory && memory.Owner.RelationshipWith(player) == PlayerRelationship.Enemy;

			var outcome = GarrisonContestRules.ClaimTerminal(superseded, timedOut, anyInside, ownedByUs, walkersLost, inView,
				() => actor == null || actor.IsDead,
				() => actor.Owner.RelationshipWith(player) == PlayerRelationship.Enemy,
				hasMemory, memoryEnemy);

			string reason;
			switch (outcome)
			{
				case GarrisonContestRules.ClaimOutcome.Superseded: reason = BotMissionReasons.Superseded; break;   // TC-2e: outranked ally holds the claim - nothing was lost
				case GarrisonContestRules.ClaimOutcome.Stuck: reason = BotMissionReasons.Stuck; break;             // walkers wedged en route - never arrived, never died
				case GarrisonContestRules.ClaimOutcome.Done: reason = BotMissionReasons.Done; break;
				case GarrisonContestRules.ClaimOutcome.TargetGone: reason = BotMissionReasons.TargetGone; break;
				case GarrisonContestRules.ClaimOutcome.ContestLost: reason = "x_contest_lost"; break;
				case GarrisonContestRules.ClaimOutcome.LostUnits: reason = BotMissionReasons.LostUnits; break;
				default: reason = BotMissionReasons.Dropped; break;                                                // unseen: no result either way
			}

			// Bleeding memory: a consecutive lost_units/x_contest_lost/stuck streak backs off re-contests on
			// the same building; a landed claim clears it. Stuck counts - a wedged path is topological, so a
			// re-claim sends the next walkers into the same dead end. Superseded and Unknown are neutral - nothing bled, or nothing seen.
			if (outcome == GarrisonContestRules.ClaimOutcome.Done)
			{
				contestFailures.Remove(building);
				contestCooldowns.Remove(building);
			}
			else if (GarrisonContestRules.BleedsContest(outcome))
			{
				var streak = contestFailures.TryGetValue(building, out var f) ? f + 1 : 1;
				contestFailures[building] = streak;
				var cooldown = new BotCooldown();
				cooldown.Start(world.WorldTick, Info.ContestRetryCooldownTicks * streak);
				contestCooldowns[building] = cooldown;
			}

			// GARRISON-ALL F3 receipt: the terminal row names the building (the claim's id) and the outcome; never deduped (one row per closed claim).
			GarrisonRow("claim_closed_" + reason, 0, -1, building);

			BotMissionLog.Write(new BotMissionRecord
			{
				Player = player,
				MissionId = $"garrison_contest:a{building}",
				Event = BotMissionEvent.Dormant,
				Reason = reason,
				Executor = nameof(GarrisonContestBotModule),
				MissionType = "garrison_contest",
				TargetCell = claimCell,
				Tick = world.WorldTick
			});
		}

		void TickClearMissions()
		{
			raidReservations.Keys
				.Where(k => raidReservations[k] <= world.WorldTick)
				.ToList()
				.ForEach(k => raidReservations.Remove(k));

			var seen = new HashSet<long>();
			var next = new List<BotMission>();

			void Publish(CPos cell, OpenRA.Player enemy, int rememberedValue)
			{
				var key = ((long)cell.X << 20) | (uint)cell.Y;
				if (!seen.Add(key))
					return;

				var region = zoneTopology?.NearestRegionId(cell) ?? 0;
				var missionId = $"raid:garrison_{cell.X}_{cell.Y}:r{region}";
				if (raidReservations.ContainsKey(missionId))
					return;

				var value = rememberedValue > 0 ? rememberedValue : Info.GarrisonSeatValue * 6;
				next.Add(new BotMission
				{
					Type = BotMissionType.Raid,
					Location = cell,
					TargetPlayer = enemy,
					RegionIndex = region,
					RequiredValue = (int)Math.Clamp((long)value * Info.ClearRaidForcePercent / 100, 0, int.MaxValue),
					Priority = Info.ClearRaidPriority,
					MissionId = missionId
				});
			}

			// Live, verifiable occupation: a building whose owner flipped to an enemy is garrisoned
			// (ChangeOwnerOnGarrisoner). CanBeViewedByPlayer is the same fog check the rest of the stack uses.
			foreach (var actor in world.ActorsHavingTrait<Garrisonable>())
			{
				if (!actor.IsInWorld || actor.IsDead || !actor.CanBeViewedByPlayer(player)
					|| actor.Owner.RelationshipWith(player) != PlayerRelationship.Enemy)
					continue;

				Publish(actor.Location, actor.Owner, 0);
			}

			// Fogged occupation: the remembered-defence feed already prices garrisonable buildings by
			// capacity (§12.12), so a remembered GarrisonableInfo defence IS a known enemy garrison.
			foreach (var provider in defenceProviders ?? Array.Empty<IBotRememberedDefenceProvider>())
				foreach (var defence in provider.RememberedDefences())
					if (defence.Observed.TraitInfoOrDefault<GarrisonableInfo>() != null)
						Publish(defence.Cell, defence.Enemy, defence.Value);

			next.Sort((a, b) => b.Priority.CompareTo(a.Priority));
			var previous = new HashSet<string>(missions.Select(m => m.MissionId));
			foreach (var mission in next)
			{
				if (previous.Contains(mission.MissionId))
					continue;

				BotMissionLog.Write(new BotMissionRecord
				{
					Player = player,
					MissionId = mission.MissionId,
					Event = BotMissionEvent.Published,
					Executor = nameof(GarrisonContestBotModule),
					MissionType = "raid",
					RegionIndex = mission.RegionIndex,
					TargetCell = mission.Location,
					Value = mission.RequiredValue,
					Tick = world.WorldTick
				});
			}

			// A card that vanished from the scan while not reserved resolved itself - the garrison was
			// destroyed or captured - so shelf it; reserved cards are live attempts owned by the executor.
			foreach (var retired in previous.Except(next.Select(m => m.MissionId)).Where(id => !raidReservations.ContainsKey(id)))
				BotMissionLog.Write(new BotMissionRecord
				{
					Player = player,
					MissionId = retired,
					Event = BotMissionEvent.Dormant,
					Reason = BotMissionReasons.TargetGone,
					Executor = nameof(GarrisonContestBotModule),
					MissionType = "raid",
					Tick = world.WorldTick
				});

			missions = next;
		}

		public IReadOnlyList<BotMission> Missions => IsTraitDisabled ? Array.Empty<BotMission>() : missions;

		// TC-2e (AI_ARCHITECTURE §12.17): the live contest claims' cell centres, for the team blackboard.
		public IReadOnlyList<WPos> CaptureClaimPositions =>
			claimCells.Count == 0
				? Array.Empty<WPos>()
				: claimCells.Values.Select(c => world.Map.CenterOfCell(c)).ToList();

		public void MissionTaken(BotMission mission)
		{
			if (mission?.MissionId != null)
				raidReservations[mission.MissionId] = world.WorldTick + Info.MissionReservationTicks;
		}

		// M2-c step 2 (proof 04 R1, R3): the building lane is GarrisonContest's. GarrisonDefense requests a building Unload here and this module
		// dispatches it on a grant; a refusal queues nothing. A ChangeOwnerOnGarrisoner building is refused (the interim guard, kept until the
		// dispatch-safe parting design is implemented and its strict on/off tests pass). A Mobile actor is the transport lane (LoadCargo), not ours.
		public bool TryGrantBuildingUnload(IBot bot, Actor building)
		{
			if (IsTraitDisabled || building == null || building.IsDead || !building.IsInWorld || building.Owner != player)
				return false;

			if (building.Info.HasTraitInfo<MobileInfo>() || !building.Info.HasTraitInfo<GarrisonableInfo>())
				return false;

			if (building.Info.HasTraitInfo<OpenRA.Mods.AS.Traits.ChangeOwnerOnGarrisonerInfo>())
				return false;

			if (building.Trait<Garrisonable>().IsEmpty())
				return false;

			// Defense calls this from its own tick, so the order would charge to Defense. The grant is GC's order: charge it to GC's own identity.
			using (BotIssuer.IssueAs(BotIssuer.Of(this, player.PlayerActor)))
			{
				bot.QueueOrder(new Order("Unload", building, false));
			}

			return true;
		}

		int LeaseHeartbeatTicks() => Math.Max(200, Info.ScanInterval * 4);
	}
}
