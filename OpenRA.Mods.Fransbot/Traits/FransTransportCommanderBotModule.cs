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
using System.Diagnostics;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Fransbot.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits
{
	public readonly record struct FransLandingCraftPoolDiagnostic(
		int PhysicalCount,
		int RequestedCount,
		int NativeQueuedCount,
		int AuthoritativeCount,
		string PhysicalCrafts,
		string RequestedProduction,
		string NativeQueues)
	{
		public string Signature =>
			$"physical={PhysicalCount}:{PhysicalCrafts}|requested={RequestedCount}:{RequestedProduction}|native={NativeQueuedCount}:{NativeQueues}|total={AuthoritativeCount}";

		public string Details =>
			$"pool physical={PhysicalCount} [{PhysicalCrafts}], UnitBuilder-requested={RequestedCount} [{RequestedProduction}], native-queued={NativeQueuedCount} [{NativeQueues}], authoritative-total={AuthoritativeCount}";
	}

	/// <summary>
	/// Small AirAI-only coordination surface used by FransSpecOps Commander and the
	/// amphibious MCV manager. It does not add or alter any actor rules.
	/// </summary>
	public interface IFransCaptureTransportService
	{
		bool IsHandlingPassenger(Actor passenger);
		bool IsHandlingPassenger(uint passengerActorId);
		bool IsCaptureTargetReserved(Actor target, Actor exceptPassenger);
		bool CanPotentiallyTransport(Actor passenger, Actor target, bool landPathAvailable);
		bool TryRequestCaptureTransport(IBot bot, Actor passenger, Actor target, bool landPathAvailable);
		bool TryConsumeCompletedCaptureTransport(Actor passenger, out Actor target);

		// Reusable SpecOps transport (currently Tanya): insertion keeps the exact physical transport
		// reserved near the drop area, then the specialist can request extraction back toward the
		// original pickup. This reuses the same bounded/cached route planning as capture transport.
		bool CanPotentiallyTransportReusable(Actor passenger, Actor target, bool landPathAvailable);
		bool TryRequestReusableTransport(IBot bot, Actor passenger, Actor target, bool landPathAvailable);
		bool TryConsumeCompletedReusableInsertion(Actor passenger, out Actor target);
		bool TryBeginReusableExtraction(IBot bot, Actor passenger);

		/// <summary>
		/// ENG-T run (maintainer 2026-09-30): ONE transport carries `passengers[i]` to `targets[i]`
		/// (same length, 1-5, targets in visiting order). Native Unload drops everyone at the first
		/// stop, so each passenger is then delivered for ITS OWN target — the caller orders the capture.
		/// False when no craft or route exists: the caller sends them on foot.
		/// </summary>
		bool TryRequestCaptureRun(IBot bot, IReadOnlyList<Actor> passengers, IReadOnlyList<Actor> targets);

		/// <summary>True exactly once after a run passenger was dropped; yields that passenger's own target.</summary>
		bool TryConsumeDelivered(Actor passenger, out Actor target);

		void CancelCaptureTransport(IBot bot, Actor passenger);
		void CancelCaptureTransport(IBot bot, uint passengerActorId);
		int CountTransportedPassengers(string actorType);

		bool IsTransportReserved(Actor transport);
		int MaximumLandingCraftPool { get; }
		int MaximumNonStrategicLandingCraftPool { get; }
		int CountLandingCraftPool(IBot bot);
		FransLandingCraftPoolDiagnostic GetLandingCraftPoolDiagnostic(IBot bot);
		bool CanStrategicExpansionClaimTransport(Actor transport);
		bool TryReserveStrategicExpansionTransport(Actor transport, Actor reservationOwner);
		bool TryReserveExternalTransport(Actor transport, Actor reservationOwner);
		void ReleaseExternalTransport(Actor transport, Actor reservationOwner);
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("AirAI-only transport coordinator. Moves real capture units in stock APC/LST/TRAN Cargo, " +
		"then hands the same passenger actor back to FransSpecOps Commander after unloading.")]
	public class FransTransportCommanderBotModuleInfo : ConditionalTraitInfo, Requires<PlayerResourcesInfo>
	{
		[Desc("BOT-WORLD-MODEL-01 step 3 (S3a, row transport_topology): a bot without a live Frans strategic map reads the shared world transport topology",
			"(IBotTransportTopology on the world actor) for ground and landing-craft planning. False or no such world trait = air transports only, as before.",
			"A bot with a live Frans strategic map always reads that map, whatever this value.")]
		public readonly bool UseSharedTransportTopology = false;

		[Desc("ENGINEER-TRANSPORT-COST-01 (row engineer_transport_cost_01): one capture-run request builds its transport index, its queue list, the buildable",
			"names per queue category and the live transport counts once and reads them again in its later steps. Same answers and same orders, less time.",
			"False = every step builds its own, as before.")]
		public readonly bool CaptureRequestScope = false;

		[Desc("ENGINEER-HANDOFF-FREE-STAMP-01 (row engineer_handoff_free_stamp_01): TransportAvailabilityVersion moves only when a transport of a configured type",
			"became free (empty, in no run, leased by no other module), not on every change of the owned carriers or of the running missions. A consumer that",
			"waits on a refusal is asked again when a craft became free or its own wait is over. False = the stamp follows carriers, missions and reservations.")]
		public readonly bool AvailabilityFreeCraft = false;

		[Desc("ENGINEER-HANDOFF-CRAFT-01 (row engineer_handoff_craft_01): a capture hand-off that is refused because no craft is free leaves a note.",
			"The craft then built (or the first free one of that type) is leased by this module and kept for the next hand-off; the note ends when the craft is lost,",
			"the engineer or the target is gone, the target changes owner, the kept craft finds no route, or the time is over. One note per bot. The production cap",
			"counts only craft this module can use, and at most one living craft is built this way. False = as before.")]
		public readonly bool HandoffCraft = false;

		[Desc("ENGINEER-HANDOFF-CRAFT-01: the longest wait, in ticks, for the requested craft to enter the world (prior; never above FransHandoffCraft.HardCapTicks).")]
		public readonly int HandoffCraftBuildTicks = 1500;

		[Desc("ENGINEER-HANDOFF-CRAFT-01: how long, in ticks, a craft that arrived is kept for the hand-off before it returns to normal use (prior; same hard cap).")]
		public readonly int HandoffCraftKeepTicks = 750;

		[ActorReference]
		[Desc("Passenger actor types this module may transport for SpecOps capture/C4 missions.")]
		public readonly FrozenSet<string> PassengerTypes = FrozenSet<string>.Empty;

		[ActorReference]
		[Desc("Air transports. Stock RA TRAN accepts Infantry and can land for Cargo loading/unloading.")]
		public readonly FrozenSet<string> AirTransportTypes = FrozenSet<string>.Empty;

		[ActorReference]
		[Desc("Ground transports used for long same-land capture missions.")]
		public readonly FrozenSet<string> GroundTransportTypes = FrozenSet<string>.Empty;

		[ActorReference]
		[Desc("Landing craft used when the passenger and target are separated by water.")]
		public readonly FrozenSet<string> LandingCraftTypes = FrozenSet<string>.Empty;

		[ActorReference]
		[Desc("Transport preference order when more than one type is usable.")]
		public readonly string[] PreferredTransportTypes = [];

		[ActorReference]
		[Desc("Preferred transport order for reusable SpecOps specialists. Remaining normal transport candidates are capability-checked as fallbacks by the same bounded target-owned planner.")]
		public readonly string[] ReusablePreferredTransportTypes = [];

		[Desc("World ticks a reusable SpecOps transport may wait reserved near the insertion point for extraction before releasing itself. Zero disables the timeout.")]
		public readonly int ReusableStandbyTimeout = 3000;

		[Desc("Maximum simultaneous capture-transport missions.")]
		public readonly int MaximumActiveMissions = 2;

		[Desc("Minimum cash plus stored resources before requesting a new transport.")]
		public readonly int MinimumCashForTransportProduction = 1200;

		[Desc("Minimum ticks between repeated production requests for one waiting mission.")]
		public readonly int ProductionRequestCooldown = 250;

		[Desc("Global hard physical+pending TRAN cap shared by reusable SpecOps and ordinary capture transport demand. Once this pool is full, new capture missions wait for an existing transport instead of crowding the Aircraft queue with more identical transports.")]
		public readonly int MaximumAirTransports = 3;

		[Desc("Stricter physical+pending TRAN cap for reusable SpecOps insertion/extraction demand inside the global pool.")]
		public readonly int MaximumReusableSpecOpsAirTransports = 2;

		[Desc("Maximum owned physical + pending ground transports of one capture transport type (Jeep/APC) that capture/SpecOps demand may tolerate before it stops producing more of that type. Existing combat-owned craft still count: capture waits for one to become available or tries another transport domain instead of flooding the Vehicle queue.")]
		public readonly int MaximumGroundTransportsPerType = 2;

		[Desc("Global physical + queued + requested LST pool cap shared by capture, GroundTransfer and strategic expansion. Busy/reserved landing craft still count toward the pool: logistics must reuse or wait instead of growing the fleet simply because existing craft are occupied.")]
		public readonly int MaximumLandingCraftPool = 3;

		[Desc("Distinct bounded LST route proofs that may fail for one passenger/target mission before LST is rejected for that mission. This prevents one impossible capture corridor from repeatedly manufacturing replacement landing craft.")]
		public readonly int LandingCraftFailureProofLimit = 2;

		[Desc("Distinct physical air transports that may fail the same reusable SpecOps passenger/target route proof before that transport type is treated as impossible for the current mission. A later mission may retry after normal pair cooldown/reconsideration.")]
		public readonly int ReusableSpecOpsAirTransportFailureProofLimit = 2;

		[Desc("Ticks between active mission state checks.")]
		public readonly int MissionUpdateInterval = 25;

		[Desc("Ticks a claimed transport's LC1 lease lasts before the mission heartbeat renews it.")]
		public readonly int TransportLeaseTicks = 250;

		[Desc("World ticks before a failed passenger/target/transport plan may be path-tested again if mission endpoint geometry has not materially changed. Equivalent LSTs and same-landmass Jeep/APC craft share the negative proof, so producing a new actor does not bypass the cooldown.")]
		public readonly int TransportPlanFailureRetryCooldown = 1500;

		[Desc("Cell movement beyond this distance invalidates a cached failed transport plan and permits one fresh bounded plan attempt.")]
		public readonly int TransportPlanCacheMovementTolerance = 2;

		[Desc("Abort a mission phase that makes no progress within this many world ticks. Set 0 to disable.")]
		public readonly int MissionTimeout = 3000;

		[Desc("World ticks allowed for a loaded transport RETREAT before a fresh local safe-drop plan may be forced.")]
		public readonly int RetreatTimeout = 750;

		[Desc("Radius around a loaded transport searched for a legal RETREAT unload cell.")]
		public readonly int RetreatSearchRadius = 18;

		[Desc("Minimum world ticks between RETREAT safe-drop replans when the transport is stalled.")]
		public readonly int RetreatReplanInterval = 250;

		[Desc("World ticks without changing cell before an assigned transport may have its current move reissued once. No expensive route search runs at this cadence.")]
		public readonly int TransportStallReplanTicks = 125;

		[Desc("Consecutive WAITING timeouts for the same engineer/target before the route is put on cooldown.")]
		public readonly int WaitingForTransportFailureLimit = 2;
		[Desc("World ticks to suppress the same engineer/target transport pair after repeated WAITING failures.")]
		public readonly int WaitingForTransportFailureCooldown = 10000;

		[Desc("World ticks to suppress the same engineer/target pair after a loaded capture transport RETREAT safely unloads and cancels the mission. This prevents immediate re-entry into the same newly proven dangerous corridor.")]
		public readonly int AbortedLoadedMissionRetryCooldown = 3000;

		[Desc("Maximum cell distance accepted as 'transport reached pickup'.")]
		public readonly int PickupArrivalRadius = 2;

		[Desc("World ticks between ownership watchdog checks while an engineer is moving toward an assigned transport pickup. If it stops making progress or is diverted by a stale order, FransTransport cancels that activity and reasserts the RiskModel-routed pickup move.")]
		public readonly int PassengerPickupReassertInterval = 100;

		[Desc("Maximum cell distance accepted as 'transport reached drop'.")]
		public readonly int DropArrivalRadius = 1;

		[Desc("Radius around an engineer searched for a ground-transport pickup cell.")]
		public readonly int GroundPickupSearchRadius = 3;

		[Desc("Maximum distance from engineer to search for a native-passable LST pickup handoff.")]
		public readonly int LandingCraftPickupSearchRadius = 24;

		[Desc("Minimum distance from capture target for transport drop planning.")]
		public readonly int MinimumDropRadius = 3;

		[Desc("Maximum distance from capture target for transport drop planning.")]
		public readonly int MaximumDropRadius = 8;

		[Desc("Maximum distance from a capture target to search for a native-passable LST landing handoff.")]
		public readonly int LandingCraftDropSearchRadius = 18;

		[Desc("Maximum radius around the target that the unloaded engineer must be able to path into.")]
		public readonly int PassengerTargetApproachRadius = 4;

		[Desc("Maximum pickup/drop cells path-tested for one transport plan.")]
		public readonly int MaximumCellCandidates = 32;

		[Desc("Maximum source handoff cells path-tested by one LST capture route proof. bounds the expensive pickup x drop fan-out.")]
		public readonly int LandingCraftMaximumPickupCandidates = 3;

		[Desc("Maximum destination handoff cells path-tested for each accepted LST pickup candidate.")]
		public readonly int LandingCraftMaximumDropCandidates = 3;

		[Desc("hard cap on APC pickup candidates. Ground capture planning must never expand into an unbounded pickup x drop search.")]
		public readonly int GroundTransportMaximumPickupCandidates = 4;

		[Desc("hard cap on APC drop candidates. Target-side reachability is topology-filtered before any route proof.")]
		public readonly int GroundTransportMaximumDropCandidates = 4;

		[Desc("Maximum legal E6 approach cells considered when resolving the target ground landmass for bounded APC planning.")]
		public readonly int GroundTransportMaximumApproachCandidates = 8;

		[Desc("Ticks before retrying EnterTransport if a previous boarding activity ended without loading.")]
		public readonly int BoardingRetryInterval = 75;

		[Desc("Ticks before retrying Unload if the unload activity ended but the passenger is still cargo.")]
		public readonly int UnloadRetryInterval = 75;

		[Desc("Ticks to wait for capture ownership to settle after the engineer leaves the world before treating the attempt as failed.")]
		public readonly int CaptureCompletionGraceTicks = 50;

		[Desc("Radius in cells around the engineer in which a reserved APC may actively engage visible mobile combat threats while waiting for capture completion.")]
		public readonly int CaptureEscortThreatRadius = 8;

		[Desc("If true, TRAN capture missions use the shared fair-information RiskModel for bounded strategic corridor selection. Native aircraft movement owns the actual flight path.")]
		public readonly bool EnableAirTransportRiskRouting = true;

		[Desc("World ticks between bounded in-flight TRAN corridor checks. Replanning occurs only for newly critical risk, never merely because a route is no longer Preferred.")]
		public readonly int AirTransportStrategicRiskRecheckInterval = 125;

		[Desc("Maximum deterministic midpoint detour candidates tested when a direct TRAN corridor contains critical known risk.")]
		public readonly int AirTransportMaximumDetourCandidates = 12;

		[Desc("Maximum midpoint detour offset in cells for bounded TRAN corridor planning.")]
		public readonly int AirTransportDetourRadius = 18;

		public override void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			base.RulesetLoaded(rules, ai);

			// Cameo port: PassengerTypes/PreferredTransportTypes/ReusablePreferredTransportTypes
			// ship empty until per-faction ContentPack wiring fills them; empty lists leave
			// transport missions inactive instead of failing the ruleset.
			if (ReusableStandbyTimeout < 0 || MaximumGroundTransportsPerType <= 0 ||
				MaximumLandingCraftPool <= 0 || LandingCraftFailureProofLimit <= 0)
				throw new YamlException("Reusable SpecOps/ground/LST transport settings are invalid.");

			if (MaximumActiveMissions <= 0 || MissionUpdateInterval < 25 || TransportPlanFailureRetryCooldown < 0 || TransportPlanCacheMovementTolerance < 0)
				throw new YamlException("Transport mission/cache limits are invalid; recurring MissionUpdateInterval must respect the Fransbot 25-WT floor.");

			if (MinimumCashForTransportProduction < 0 || ProductionRequestCooldown < 25 || MaximumAirTransports <= 0 ||
				MaximumReusableSpecOpsAirTransports <= 0 || ReusableSpecOpsAirTransportFailureProofLimit <= 0)
				throw new YamlException("Transport production settings are invalid; reusable SpecOps air-transport caps/proof limits must be positive and recurring production retry cadence must respect the 25-WT floor.");

			if (MissionTimeout < 0 || RetreatTimeout <= 0 || RetreatSearchRadius <= 0 || RetreatReplanInterval < 25 ||
				TransportStallReplanTicks < 25 || PickupArrivalRadius < 0 || PassengerPickupReassertInterval < 25 || DropArrivalRadius < 0 ||
				WaitingForTransportFailureLimit <= 0 || WaitingForTransportFailureCooldown < 0 || AbortedLoadedMissionRetryCooldown < 0)
				throw new YamlException("Transport timeout/arrival/RETREAT settings are invalid or violate the 25-WT floor.");

			if (GroundPickupSearchRadius <= 0 || LandingCraftPickupSearchRadius <= 0 ||
				MinimumDropRadius < 0 || MaximumDropRadius < MinimumDropRadius ||
				LandingCraftDropSearchRadius <= 0 || PassengerTargetApproachRadius <= 0 ||
				MaximumCellCandidates <= 0 || LandingCraftMaximumPickupCandidates <= 0 || LandingCraftMaximumDropCandidates <= 0 || GroundTransportMaximumPickupCandidates <= 0 ||
				GroundTransportMaximumDropCandidates <= 0 || GroundTransportMaximumApproachCandidates <= 0 ||
				BoardingRetryInterval < 25 || UnloadRetryInterval < 25 ||
				CaptureCompletionGraceTicks < 0 || CaptureEscortThreatRadius <= 0)
				throw new YamlException("Transport planning settings are invalid or a recurring retry cadence violates the 25-WT floor.");

			if (AirTransportStrategicRiskRecheckInterval < 25 || AirTransportMaximumDetourCandidates <= 0 ||
				AirTransportDetourRadius <= 0)
				throw new YamlException("Air transport bounded-corridor settings are invalid or violate the 25-WT floor.");
		}

		public override object Create(ActorInitializer init) { return new FransTransportCommanderBotModule(init.Self, this); }
	}

	public class FransTransportCommanderBotModule : ConditionalTrait<FransTransportCommanderBotModuleInfo>,
		IBotEnabled, IBotTick, IFransCaptureTransportService, IBotCaptureTransportProvider
	{
		enum MissionState
		{
			Waiting,
			Pickup,
			Move,
			Drop,
			Handoff,
			Escort,
			Return,
			Standby,
			ExtractPickup,
			ExtractReturn,
			ExtractDrop,
			Retreat
		}

		sealed class TransportMission
		{
			// For a run mission these stay the CREATION anchor (leg 0): pickup/drop cells are
			// planned from them, and a dead anchor does not cancel the run while other legs live.
			public readonly Actor Passenger;
			public readonly Actor Target;

			// ENG-T run mode: every leg rides the SAME transport and unloads together at the first
			// stop (native Unload drops all cargo at once); each passenger then walks to its own
			// target. Null for ordinary single-passenger missions — fransbot's SpecOps path is
			// unchanged. RunTargets records each passenger's assigned building from request time.
			public List<(Actor Passenger, Actor Target)> RunLegs;
			public Dictionary<Actor, Actor> RunTargetByPassenger;
			public readonly Dictionary<Actor, Actor> RunDeliveredTargets = [];
			public readonly HashSet<Actor> RunBoardingIssued = [];
			public int LastBoardingProgressTick;
			public string RunMissionId;
			public bool IsRunMission => RunLegs != null;

			// CAMEO-LOCAL: ENGDROP - hard exclusion geometry of this run, its generation (RequestAbort identity) and the one-shot abort flag.
			public DropConstraints Constraints;
			public bool NoProduction; // Trigger A: this run never requests a transport build, from any caller
			public int RunGeneration;
			public bool AbortRequested;
			public readonly int MissionStartedTick;
			public int StartedTick;
			public int LastProductionRequestTick = -1;
			public readonly bool LandPathAvailable;
			public readonly bool ReusableRoundTrip;
			public readonly HashSet<string> FailedTransportTypes = [];
			public readonly Dictionary<string, HashSet<uint>> FailedReusableAirPlanActorIdsByType = [];
			public readonly Dictionary<string, int> FailedLandingCraftPlanProofsByType = [];

			public MissionState State;
			public Actor Transport;
			public string RequestedTransportType;
			public CPos PickupPassengerCell;
			public CPos PickupTransportCell;
			public CPos DropTransportCell;
			public int NextProductionRequestTick;
			public int NextPassengerPickupReassertTick;
			public int LastPassengerPickupDistanceSquared = int.MaxValue;
			public int NextBoardingRetryTick;
			public bool BoardingOrderIssued;
			public int NextUnloadRetryTick;
			public Actor UnloadStopOrderTransport;
			public int PassengerMissingSinceTick = -1;
			public UnitStance? OriginalTransportStance;
			public bool EscortHoldFireApplied;
			public Actor EscortThreat;

			// Route planning is memoized per physical actor for successful/exact geometry.
			// Failed LST and ground-transport proofs additionally feed domain-level shared caches,
			// so a new actor ID cannot bypass a negative route proof for unchanged endpoints.
			public readonly Dictionary<uint, CachedTransportPlan> PlanCache = [];

			// at most one bounded strategic detour waypoint plus the final destination.
			// Native OpenRA movement owns all cell-by-cell flight/pathfinding.
			public List<CPos> AirWaypoints = [];
			public int AirWaypointIndex;
			public CPos AirDestination;
			public int NextAirRiskCheckTick;
			public int LastAirRiskRevision = -1;

			// LSTs use plain native Move once a fair-intel route has been accepted.
			// These fields only gate cheap endpoint risk checks; no route A* runs on cadence.
			public int NextNavalRiskCheckTick;
			public int LastNavalRiskRevision = -1;
			public int LastTransportLossExclusionRevision = -1;
			public bool LandingCraftLegValidationPending;
			public int LastProductionLossBlockRevision = -1;

			// §19.6: requests arrive from OTHER modules' ticks — orders issued there would run
			// under the caller's issuer and bounce off the order gate (holder is this module).
			// Defer the first pickup/extraction orders to this module's own BotTick instead.
			public bool InitialOrdersPending;

			public CPos LastTransportProgressCell;
			public int LastTransportProgressTick;
			public bool CancelAfterDrop;
			public CPos? RetreatDropCell;
			public int NextRetreatPlanTick;
			public CPos ExtractionPassengerCell;
			public CPos ExtractionTransportCell;
			public int StandbyStartedTick;

			public TransportMission(Actor passenger, Actor target, bool landPathAvailable, int startedTick, bool reusableRoundTrip = false)
			{
				Passenger = passenger;
				Target = target;
				MissionStartedTick = startedTick;
				LandPathAvailable = landPathAvailable;
				ReusableRoundTrip = reusableRoundTrip;
				StartedTick = startedTick;
				State = MissionState.Waiting;
			}
		}

		readonly record struct TransportPlan(CPos PickupPassengerCell, CPos PickupTransportCell, CPos DropTransportCell);

		sealed class PassengerTargetProofKey : IEquatable<PassengerTargetProofKey>
		{
			public readonly uint PassengerActorId;
			public readonly CPos Source;
			public readonly CPos[] OrderedApproachCells;
			readonly int hashCode;

			public PassengerTargetProofKey(uint passengerActorId, CPos source, IReadOnlyList<CPos> orderedApproachCells)
			{
				PassengerActorId = passengerActorId;
				Source = source;
				OrderedApproachCells = orderedApproachCells?.ToArray();

				unchecked
				{
					var hash = ((int)passengerActorId * 397) ^ source.GetHashCode();
					if (OrderedApproachCells == null)
						hash = hash * 397 - 1;
					else
						foreach (var cell in OrderedApproachCells)
							hash = hash * 397 ^ cell.GetHashCode();
					hashCode = hash;
				}
			}

			public bool Equals(PassengerTargetProofKey other)
			{
				if (other == null || PassengerActorId != other.PassengerActorId || Source != other.Source)
					return false;
				if (OrderedApproachCells == null || other.OrderedApproachCells == null)
					return OrderedApproachCells == other.OrderedApproachCells;
				if (OrderedApproachCells.Length != other.OrderedApproachCells.Length)
					return false;

				for (var i = 0; i < OrderedApproachCells.Length; i++)
					if (OrderedApproachCells[i] != other.OrderedApproachCells[i])
						return false;

				return true;
			}

			public override bool Equals(object obj) => Equals(obj as PassengerTargetProofKey);
			public override int GetHashCode() => hashCode;
		}

		sealed class PassengerTargetProofPlanningPass
		{
			readonly Dictionary<PassengerTargetProofKey, bool> memo = [];
			readonly Dictionary<string, int> physicalCandidatesByType = [];

			public readonly string[] OrderedCandidateTypes;
			public int RetainedPickupCount;
			public int RetainedDropCount;
			public int TargetApproachCount;
			public int ExitSourceCount;
			public int LogicalRequests;
			public int PhysicalPathSearches;
			public int MemoHits;
			public long NativePathCostCallbackCalls;
			public int LogicalFirstSuccessPosition;
			public Actor SelectedTransport;
			public CPos SelectedPickup;
			public CPos SelectedDrop;
			public bool Success;

			public int MemoEntries => memo.Count;

			public PassengerTargetProofPlanningPass(IEnumerable<string> orderedCandidateTypes)
			{
				OrderedCandidateTypes = orderedCandidateTypes.ToArray();
				foreach (var type in OrderedCandidateTypes)
					physicalCandidatesByType[type] = 0;
			}

			public void RecordPhysicalCandidate(string type)
			{
				physicalCandidatesByType.TryGetValue(type, out var count);
				physicalCandidatesByType[type] = count + 1;
			}

			public string FormatPhysicalCandidates() => string.Join(",",
				OrderedCandidateTypes.Select(type => $"{type}:{physicalCandidatesByType.GetValueOrDefault(type)}"));

			public bool TryGet(PassengerTargetProofKey key, out bool result)
			{
				if (!memo.TryGetValue(key, out result))
					return false;

				MemoHits++;
				return true;
			}

			public void Store(PassengerTargetProofKey key, bool result) => memo.Add(key, result);

			public void RecordLogicalResult(bool result)
			{
				if (result && LogicalFirstSuccessPosition == 0)
					LogicalFirstSuccessPosition = LogicalRequests;
			}
		}

		sealed class CachedTransportPlan
		{
			public readonly bool Success;
			public readonly TransportPlan Plan;
			public readonly CPos PassengerCell;
			public readonly CPos TargetCell;
			public readonly CPos TransportCell;
			public readonly int TestedTick;

			public CachedTransportPlan(bool success, TransportPlan plan, CPos passengerCell, CPos targetCell, CPos transportCell, int testedTick)
			{
				Success = success;
				Plan = plan;
				PassengerCell = passengerCell;
				TargetCell = targetCell;
				TransportCell = transportCell;
				TestedTick = testedTick;
			}
		}

		readonly record struct SharedLandingCraftFailureKey(
			string TransportType,
			uint PassengerActorId,
			uint TargetActorId,
			int SourceLandmassId,
			int TargetLandmassId,
			int NavalRegionId,
			int TerrainKnowledgeVersion);

		readonly record struct SharedGroundTransportFailureKey(
			string TransportType,
			uint PassengerActorId,
			uint TargetActorId,
			int TransportLandmassId,
			int SourceLandmassId,
			int TargetLandmassId,
			int TerrainKnowledgeVersion);

		sealed class SharedGroundTransportFailureState
		{
			public readonly CPos PassengerCell;
			public readonly CPos TargetCell;
			public readonly int RetryAfterTick;

			public SharedGroundTransportFailureState(CPos passengerCell, CPos targetCell, int retryAfterTick)
			{
				PassengerCell = passengerCell;
				TargetCell = targetCell;
				RetryAfterTick = retryAfterTick;
			}
		}

		readonly record struct AirCorridorTickCacheKey(string TransportType, CPos From, CPos To, int RiskRevision);
		readonly record struct PendingMoveOrder(CPos Destination, bool Queued);

		sealed class AirCorridorTickCacheValue
		{
			public readonly bool Success;
			public readonly CPos[] Waypoints;

			public AirCorridorTickCacheValue(bool success, IEnumerable<CPos> waypoints)
			{
				Success = success;
				Waypoints = waypoints?.ToArray() ?? Array.Empty<CPos>();
			}
		}

		sealed class WaitingTransportFailureState
		{
			public int ConsecutiveFailures;
			public int CooldownUntil;
		}

		const string LeaseOwner = nameof(FransTransportCommanderBotModule);

		// ENGINEER-HANDOFF-CRAFT-01: the one "craft wanted" note of this bot (ids only).
		readonly FransHandoffCraft handoffCraft = new();

		readonly World world;
		readonly Player player;

		readonly Dictionary<Actor, TransportMission> missions = [];
		readonly Dictionary<Actor, Actor> transportReservations = [];
		readonly Dictionary<(uint PassengerId, uint TargetId), WaitingTransportFailureState> waitingTransportFailures = [];
		readonly Dictionary<SharedLandingCraftFailureKey, int> sharedLandingCraftFailureUntil = [];
		readonly HashSet<SharedLandingCraftFailureKey> sharedLandingCraftTopologyFailures = [];
		readonly Dictionary<SharedGroundTransportFailureKey, SharedGroundTransportFailureState> sharedGroundTransportFailures = [];
		readonly HashSet<SharedGroundTransportFailureKey> sharedGroundTransportTopologyFailures = [];
		int sharedLandingCraftTopologyVersion = -1;
		int sharedGroundTransportTopologyVersion = -1;
		readonly Dictionary<AirCorridorTickCacheKey, AirCorridorTickCacheValue> airCorridorTickCache = [];
		readonly HashSet<Actor> pendingStopOrders = [];
		readonly Dictionary<Actor, PendingMoveOrder> pendingMoveOrders = [];
		readonly Dictionary<Actor, UnitStance> pendingStanceOrders = [];
		int airCorridorTickCacheWorldTick = -1;
		int nextTransportPlanPerfLogTick;

		IBot orderBot;
		IBotRequestUnitProduction[] requestUnitProduction;
		PlayerResources playerResources;
		// FRANS-GRANT-RM-01 (Orchestrator ruling c, 12-10): a Frans service counts only while it is ENABLED. The services are mounted on every player actor, so a plain lookup
		// returns a disabled module (never null) on a bot that has only engt-transport; its answers are empty and its on-demand refresh still scans the world. Each field below
		// is set again by RefreshLiveServices (bot enable and every bot tick): a disabled or missing service is null and the null fallbacks of this module run (no risk
		// model = neutral costs, no strategic map = air transports only, no loss memory = corridors allowed, no combat intel = the plain own-actor list). Before the first
		// refresh every service is null (the safe side). On fransbot every service is enabled, so from its first bot tick on it reads the same services as before.
		IFransRiskModelService mountedRiskModelService;
		IFransCombatIntelService mountedCombatIntelService;
		IFransStrategicMapService mountedStrategicMapService;
		IFransGeneralService mountedGeneralService;
		IFransCommandBidService mountedCommandBidService;
		IFransAmphibiousExpansionService mountedAmphibiousExpansionService;

		IFransRiskModelService riskModelService = NullFransRiskModelService.Instance;
		AirPlanCooldown airPlanCooldown;
		IFransCombatIntelService combatIntelService;
		IFransStrategicMapService strategicMapService;
		IFransGeneralService generalService;

		// BOT-WORLD-MODEL-01 step 3 (S3a): the ONLY map view the planners read. Set again by RefreshLiveServices, in this order: the live Frans strategic map through
		// its adapter (fransbot: the same answers in the same order as the direct reads before S3a); else the shared world topology when UseSharedTransportTopology
		// is on and it is ready (tier bots: ground and landing-craft planning without the Frans map); else null (air transports only, as before).
		IBotTransportTopology transportTopology;
		IBotTransportTopology sharedTransportTopology;
		FransTransportTopologyAdapter fransTopologyAdapter;
		IFransCommandBidService commandBidService;
		IFransAmphibiousExpansionService amphibiousExpansionService;

		static T Live<T>(T service) where T : class => service != null && service.IsTraitEnabled() ? service : null;

		void RefreshLiveServices()
		{
			var previous = riskModelService;
			riskModelService = Live(mountedRiskModelService) ?? NullFransRiskModelService.Instance;
			if (!ReferenceEquals(previous, riskModelService))
				airPlanCooldown?.Active?.Clear();
			combatIntelService = Live(mountedCombatIntelService);
			strategicMapService = Live(mountedStrategicMapService);
			generalService = Live(mountedGeneralService);
			commandBidService = Live(mountedCommandBidService);
			amphibiousExpansionService = Live(mountedAmphibiousExpansionService);

			// The plan-failure caches are keyed on the topology's Generation, and two topologies both count from small numbers: a change of the resolved
			// topology (the Frans map went live or away) drops them, so a failure proven on one map is never applied to the other.
			var resolved = ResolveTransportTopology();
			if (!ReferenceEquals(resolved, transportTopology))
			{
				sharedLandingCraftFailureUntil.Clear();
				sharedGroundTransportFailures.Clear();
				airPlanCooldown?.Active?.Clear();
			}

			transportTopology = resolved;
		}

		IBotTransportTopology ResolveTransportTopology()
		{
			if (strategicMapService != null)
			{
				if (fransTopologyAdapter == null || fransTopologyAdapter.Source != strategicMapService)
					fransTopologyAdapter = new FransTransportTopologyAdapter(world, strategicMapService);

				return fransTopologyAdapter;
			}

			return Info.UseSharedTransportTopology && sharedTransportTopology != null && sharedTransportTopology.Ready ? sharedTransportTopology : null;
		}

		// BOT-WORLD-MODEL-01 step 3 (S3a, design 04 section 4.4, ruling Q3): the landing-craft pool cap of a bot that plans on the SHARED topology is a learned value
		// (tools/ai/learnables.yaml row transport.landing_craft_pool, registered frozen until S3b produces its credit rows). Start value 1, bounds 0..3
		// (3 = the code default MaximumLandingCraftPool). No knob provider or no snapshot value = 1.
		public const string LandingCraftPoolKnob = "transport.landing_craft_pool";
		public const int SharedLandingCraftPoolStart = 1;
		public const int SharedLandingCraftPoolMin = 0;
		public const int SharedLandingCraftPoolMax = 3;

		IBotLearnedKnobs learnedKnobs;

		// True only for a bot without a live Frans strategic map that plans on the shared world topology. With the Frans map live (fransbot) it is always false.
		bool ReadsSharedTransportTopology => transportTopology != null && transportTopology is not FransTransportTopologyAdapter;

		/// <summary>The learned cap of a shared-topology bot: the knob applied to the start value, clamped to the bounds; the start value when nothing is learned.</summary>
		public static int SharedLandingCraftPoolCap(IBotLearnedKnobs knobs) =>
			RefineryLearn.Resolve(knobs, LandingCraftPoolKnob, SharedLandingCraftPoolStart, SharedLandingCraftPoolMin, SharedLandingCraftPoolMax);

		// The one pool cap every landing-craft site reads. Frans map live (fransbot), or no topology at all: Info.MaximumLandingCraftPool, exactly as before S3a
		// (the knob is not read). Shared topology: the learned cap.
		int LandingCraftPoolCap()
		{
			if (!ReadsSharedTransportTopology)
				return Info.MaximumLandingCraftPool;

			return SharedLandingCraftPoolCap(learnedKnobs);
		}

		// The cap for capture/SpecOps production. The last pool slot is kept for the strategic MCV sea expansion, as before S3a. A shared-topology bot with no live
		// sea-expansion service has nothing to keep it for, so its whole (learned) pool serves capture: with the start value 1 it may own one landing craft.
		int NonStrategicLandingCraftPoolCap()
		{
			var cap = LandingCraftPoolCap();
			if (ReadsSharedTransportTopology && amphibiousExpansionService == null)
				return cap;

			return Math.Max(0, cap - 1);
		}
		int missionTicks;

		public FransTransportCommanderBotModule(Actor self, FransTransportCommanderBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
		}

		protected override void Created(Actor self)
		{
			if (world.Type == WorldType.Editor)
				return;

			requestUnitProduction = self.TraitsImplementing<IBotRequestUnitProduction>().ToArray();
			playerResources = self.Trait<PlayerResources>();
			airPlanCooldown = self.TraitOrDefault<AirPlanCooldown>();

			// ENG-T: the service arms on `genericbot` for the CA capture-transport provider. The full
			// Frans intel stack only exists for `fransbot` itself, so its services degrade honestly
			// instead of requiring the stack: no risk model = neutral corridor costs (the fog-visible
			// route checks in the planners still apply), no strategic map = air transports only
			// (ground/LST proofs need landmass/region topology), no loss memory = corridors allowed.
			// The mounted modules are kept; whether each one counts is decided at every read (Live), because the conditions that enable them are granted after Created.
			mountedRiskModelService = self.TraitsImplementing<IFransRiskModelService>().FirstOrDefault();
			mountedCombatIntelService = self.TraitsImplementing<IFransCombatIntelService>().FirstOrDefault();
			mountedStrategicMapService = self.TraitsImplementing<IFransStrategicMapService>().FirstOrDefault();
			mountedGeneralService = self.TraitsImplementing<IFransGeneralService>().FirstOrDefault();
			mountedCommandBidService = self.TraitsImplementing<IFransCommandBidService>().FirstOrDefault();
			mountedAmphibiousExpansionService = self.TraitsImplementing<IFransAmphibiousExpansionService>().FirstOrDefault();
			sharedTransportTopology = self.World.WorldActor.TraitsImplementing<IBotTransportTopology>().FirstOrDefault();
			learnedKnobs = self.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
		}

		void IBotEnabled.BotEnabled(IBot bot)
		{
			orderBot = bot;
			RefreshLiveServices();
		}

		// AR-8 / §19.6: the capture-transport service runs inside the CALLER's tick (SpecOps, the
		// engineer seam, the bid broker...), but the orders it emits — boarding, transport moves,
		// the releases behind consume/cancel — belong to THIS module: it transferred the leases to
		// itself, so only its own issuer clears the order gate. IssueAs charges every provider entry
		// point to the provider; called from its own tick the scope just re-pushes the same name.
		string IssuerName => issuerName ??= BotIssuer.Of(this, player.PlayerActor);
		string issuerName;

		T AsSelf<T>(Func<T> f) { using var _ = BotIssuer.IssueAs(IssuerName); return f(); }
		void AsSelf(Action a) { using var _ = BotIssuer.IssueAs(IssuerName); a(); }

		protected override void TraitEnabled(Actor self)
		{
			if (world.Type == WorldType.Editor)
				return;

			// deterministic phase spreading; cadence remains the configured >=25 WT.
			missionTicks = (int)((self.ActorID + 23u) % (uint)Info.MissionUpdateInterval) + 1;
			world.ActorAdded -= HandoffCraftAdded;
			world.ActorAdded += HandoffCraftAdded;
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world,
					"{0}: FransTransportCommander SINGLE-OWNER TRANSPORT CORE active: native EnterTransport/SpecOps HoldFire/forced Unload behavior is unchanged. Negative route proofs are shared across equivalent transports where geometry permits: LST by passenger/target + landmasses + naval region, and Jeep/APC by passenger/target + transport/source/target ground landmass. Native LST route search is hard-bounded to {2} pickup x {3} drop candidates. Loaded RETREAT cooldown {1} WT remains. Capture/SpecOps TRAN demand uses physical+pending cap {4} (reusable {5}); ground capture production is capped at {6} physical+pending craft per type; the shared LST pool is capped at {7} physical+queued+requested craft. Physical transport ownership remains single-owner; a committed MCV sea expansion has HARD priority over empty pre-load capture or reusable SpecOps LST ownership, while loaded/insertion-completed transports are never preempted.",
					player, Info.AbortedLoadedMissionRetryCooldown, Info.LandingCraftMaximumPickupCandidates, Info.LandingCraftMaximumDropCandidates,
					Info.MaximumAirTransports, Info.MaximumReusableSpecOpsAirTransports, Info.MaximumGroundTransportsPerType, LandingCraftPoolCap());
		}

		protected override void TraitDisabled(Actor self)
		{
			foreach (var mission in missions.Values.ToArray())
				ReleaseTransport(mission);

			world.ActorAdded -= HandoffCraftAdded;
			HandoffCraftEnd(true);
			missions.Clear();
			transportReservations.Clear();
			waitingTransportFailures.Clear();
			sharedLandingCraftFailureUntil.Clear();
			sharedLandingCraftTopologyFailures.Clear();
			sharedGroundTransportFailures.Clear();
			sharedGroundTransportTopologyFailures.Clear();
			sharedLandingCraftTopologyVersion = -1;
			sharedGroundTransportTopologyVersion = -1;
			airCorridorTickCache.Clear();
			airCorridorTickCacheWorldTick = -1;
			pendingStopOrders.Clear();
			pendingMoveOrders.Clear();
			pendingStanceOrders.Clear();
		}

		bool IsValidOrderSubject(Actor actor)
		{
			return actor != null && !actor.Disposed && actor.IsInWorld && !actor.IsDead && actor.Owner == player;
		}

		void QueueStopOrder(IBot bot, Actor actor)
		{
			if (!IsValidOrderSubject(actor))
				return;

			var sink = bot ?? orderBot;
			if (sink != null)
			{
				pendingStopOrders.Remove(actor);
				pendingMoveOrders.Remove(actor);
				sink.QueueOrder(new Order("Stop", actor, false));
				return;
			}

			pendingMoveOrders.Remove(actor);
			pendingStopOrders.Add(actor);
		}

		void QueueMoveOrder(IBot bot, Actor actor, CPos destination, bool queued = false)
		{
			if (!IsValidOrderSubject(actor) || !world.Map.Contains(destination) || actor.TraitOrDefault<Mobile>() == null)
				return;

			var sink = bot ?? orderBot;
			if (sink != null)
			{
				pendingStopOrders.Remove(actor);
				pendingMoveOrders.Remove(actor);
				sink.QueueOrder(new Order("Move", actor, Target.FromCell(world, destination), queued));
				return;
			}

			pendingStopOrders.Remove(actor);
			pendingMoveOrders[actor] = new PendingMoveOrder(destination, queued);
		}

		void QueueSetUnitStanceOrder(IBot bot, Actor actor, UnitStance stance)
		{
			if (!IsValidOrderSubject(actor) || actor.TraitOrDefault<AutoTarget>() == null)
				return;

			var sink = bot ?? orderBot;
			if (sink != null)
			{
				pendingStanceOrders.Remove(actor);
				sink.QueueOrder(new Order("SetUnitStance", actor, false) { ExtraData = (uint)stance });
				return;
			}

			pendingStanceOrders[actor] = stance;
		}

		void FlushPendingSynchronizedActions(IBot bot)
		{
			if (bot == null || pendingStopOrders.Count == 0 && pendingMoveOrders.Count == 0 && pendingStanceOrders.Count == 0)
				return;

			var actors = pendingStopOrders
				.Concat(pendingMoveOrders.Keys)
				.Concat(pendingStanceOrders.Keys)
				.Distinct()
				.OrderBy(actor => actor.ActorID)
				.ToArray();

			foreach (var actor in actors)
			{
				if (!IsValidOrderSubject(actor))
					continue;

				if (pendingStopOrders.Contains(actor))
					bot.QueueOrder(new Order("Stop", actor, false));
				else if (pendingMoveOrders.TryGetValue(actor, out var move) && world.Map.Contains(move.Destination) &&
					actor.TraitOrDefault<Mobile>() != null)
					bot.QueueOrder(new Order("Move", actor, Target.FromCell(world, move.Destination), move.Queued));

				if (pendingStanceOrders.TryGetValue(actor, out var stance) && actor.TraitOrDefault<AutoTarget>() != null)
					bot.QueueOrder(new Order("SetUnitStance", actor, false) { ExtraData = (uint)stance });
			}

			pendingStopOrders.Clear();
			pendingMoveOrders.Clear();
			pendingStanceOrders.Clear();
		}

		void IBotTick.BotTick(IBot bot)
		{
			using var fransPerfScope = FransBotLog.Profile(world, player, "FransTransportCommander.BotTick");
			if (world.Type == WorldType.Editor || player.WinState != WinState.Undefined)
				return;

			RefreshLiveServices(); // FRANS-GRANT-RM-01: only enabled services count
			FlushPendingSynchronizedActions(bot);

			if (--missionTicks > 0)
				return;

			missionTicks = Info.MissionUpdateInterval;
			HandoffCraftUpkeep(bot);

			var perfLstStates = missions.Values
				.Where(m => m.Transport != null && !m.Transport.Disposed && Info.LandingCraftTypes.Contains(m.Transport.Info.Name))
				.OrderBy(m => m.Passenger.ActorID)
				.Take(4)
				.Select(m => $"{m.State}:LST{m.Transport.ActorID}/P{m.Passenger.ActorID}");
			FransBotLog.SetPerfContext(world, $"TRANSPORT:{player.PlayerActor.ActorID}",
				$"{player}:missions={missions.Count},lst=[{string.Join(",", perfLstStates)}]");

			// ENG-T: a run mission is registered under EVERY passenger key — the same object
			// appears once per leg, so Distinct() keeps one management pass per craft per tick.
			foreach (var mission in missions.Values
				.Distinct()
				.OrderBy(m => m.Passenger.ActorID)
				.ToArray())
			{
				ManageMission(bot, mission);
				FlushInitialOrders(bot, mission);
			}
		}

		bool IsMissionCompatibleTransportRequest(Actor passenger, Actor target)
		{
			if (passenger == null || target == null || commandBidService == null ||
				!commandBidService.TryGetActorActiveMission(passenger.ActorID, out var active))
				return true;

			// Once the broker has committed an actor, Transport is a service of that exact mission,
			// never an independent owner. This closes the reverse race where an E6/Thief/Tanya
			// could be assigned to target A, then accepted for transport toward target B before
			// its Commander consumed the broker assignment.
			return active.Commander == FransCommanderKind.SpecOps && active.TargetActorId == target.ActorID;
		}

		bool IFransCaptureTransportService.IsHandlingPassenger(Actor passenger)
		{
			return passenger != null && missions.TryGetValue(passenger, out var mission) && IsHandlingPassengerMission(mission);
		}

		bool IFransCaptureTransportService.IsHandlingPassenger(uint passengerActorId)
		{
			// Native Cargo removes a loaded passenger from World.GetActorById(), but this module
			// intentionally retains the exact Actor reference. Expose immutable ActorID ownership so
			// SpecOps does not mistake a correctly loaded Tanya/E6 for a dead specialist.
			// every leg passenger is a key of `missions`, so the id lookup reads keys, not leg 0.
			return passengerActorId != 0 && missions.Any(kv =>
				kv.Key != null && kv.Key.ActorID == passengerActorId && IsHandlingPassengerMission(kv.Value));
		}

		static bool IsHandlingPassengerMission(TransportMission mission)
		{
			return mission != null && mission.State is MissionState.Waiting or MissionState.Pickup or MissionState.Move or
				MissionState.Drop or MissionState.Handoff or MissionState.Standby or MissionState.ExtractPickup or
				MissionState.ExtractReturn or MissionState.ExtractDrop or MissionState.Retreat;
		}

		bool IFransCaptureTransportService.IsCaptureTargetReserved(Actor target, Actor exceptPassenger)
		{
			if (target == null)
				return false;

			return missions.Values.Distinct().Any(m =>
				m.State != MissionState.Retreat &&
				AllLegs(m).Any(leg =>
					leg.Passenger != null && !leg.Passenger.Disposed &&
					leg.Passenger != exceptPassenger && leg.Target == target &&
					!leg.Passenger.IsDead));
		}

		bool CanAcceptTransportRequest(Actor passenger, Actor target, bool reusableRoundTrip, out TransportMission existing)
		{
			existing = null;
			if (!IsValidPassenger(passenger) || !IsValidCaptureTarget(target) ||
				!IsMissionCompatibleTransportRequest(passenger, target) || IsWaitingTransportPairCoolingDown(passenger, target))
				return false;

			if (missions.TryGetValue(passenger, out existing))
				return existing.Target == target && existing.ReusableRoundTrip == reusableRoundTrip;

			// a run registers once per leg passenger — count physical missions, not keys.
			return missions.Values.Distinct().Count() < Info.MaximumActiveMissions;
		}

		// One reason only: the full potential walk failed before any lease transfer or production request.
		// A slot collision merely loses a hint. No Actor or Queue survives the synchronous visit.
		public readonly record struct PotentialMiss(uint Target, CPos Cell, string Passenger, long Until)
		{
			public bool Matches(uint target, CPos cell, string passenger, int now) =>
				Passenger != null && Target == target && Cell == cell && Passenger == passenger && now < Until;

			public static bool StillEmpty(bool physical, bool buildable) => !physical && !buildable;
		}

		readonly PotentialMiss[] capturePotentialMisses = new PotentialMiss[256];

		// ENGINEER-TRANSPORT-COST-01: open only inside one synchronous request or probe (capture-run request, potential check, startable-craft probe);
		// closed and empty otherwise.
		readonly FransCaptureRequestScope captureScope = new();

		// Generic owner scan only. A Frans sensor may intentionally retain a different set of actors.
		bool NoCaptureSupply(ref ILookup<string, Actor> byType, ref ILookup<string, ProductionQueue> byCategory)
		{
			byType = world.Actors.Where(a => a.Owner == player && !a.Disposed && IsConfiguredTransportType(a.Info.Name))
				.ToLookup(a => a.Info.Name, StringComparer.Ordinal);
			if (captureScope.IsOpen)
				captureScope.OwnedByType = byType;
			if (byType.Count != 0)
				return false;

			// A superset is deliberate. Even an incompatible craft or an unrelated producer can reopen
			// the ordinary walk. BuildableItems rechecks tech, cash for up-front queues and pending items.
			byCategory = AIUtils.FindQueuesByCategory(player);
			var buildable = byCategory.Any(group => group.Any(q => q.Enabled && q.Actor.IsInWorld && !q.Actor.IsDead &&
				q.BuildableItems().Any(item => IsConfiguredTransportType(item.Name))));
			return PotentialMiss.StillEmpty(byType.Count != 0, buildable);
		}

		bool HasPotentialTransport(Actor passenger, Actor target, bool landPathAvailable, bool reusableRoundTrip, out TransportMission existing,
			bool captureCommit = false)
		{
			ILookup<string, Actor> byType = null;
			return PotentialWithLookup(passenger, target, landPathAvailable, reusableRoundTrip, out existing, captureCommit, ref byType);
		}

		bool PotentialWithLookup(Actor passenger, Actor target, bool landPathAvailable, bool reusableRoundTrip, out TransportMission existing,
			bool captureCommit, ref ILookup<string, Actor> byType)
		{
			using var captureScopeEnd = captureScope.Begin(Info.CaptureRequestScope); // ENGINEER-TRANSPORT-COST-01: no effect inside an open request
			if (!CanAcceptTransportRequest(passenger, target, reusableRoundTrip, out existing))
				return false;
			if (existing != null)
				return true;

			ILookup<string, ProductionQueue> byCategory = null;
			var remember = captureCommit && combatIntelService == null && Info.TransportPlanFailureRetryCooldown > 0;
			ref var miss = ref capturePotentialMisses[target.ActorID % (uint)capturePotentialMisses.Length];
			if (remember && miss.Matches(target.ActorID, target.Location, passenger.Info.Name, world.WorldTick))
			{
				if (NoCaptureSupply(ref byType, ref byCategory))
					return false;
				miss = default;
			}

			var handoffMiss = default(HandoffMiss);
			foreach (var type in PreferredTransportTypesFor(reusableRoundTrip))
			{
				if (!IsConfiguredTransportType(type))
					continue;
				if (FindAvailableTransports(type, ref byType).Any(t => IsCheaplyCompatibleTransport(t, passenger, target, landPathAvailable, ref handoffMiss)) ||
					CanRequestTransportType(type, passenger, target, landPathAvailable, ref handoffMiss, ref byCategory))
					return true;
			}

			if (remember && byType != null && byType.Count == 0)
				miss = new PotentialMiss(target.ActorID, target.Location, passenger.Info.Name,
					(long)world.WorldTick + Info.TransportPlanFailureRetryCooldown);

			return false;
		}

		bool IFransCaptureTransportService.CanPotentiallyTransport(Actor passenger, Actor target, bool landPathAvailable) =>
			HasPotentialTransport(passenger, target, landPathAvailable, reusableRoundTrip: false, out _);

		bool IFransCaptureTransportService.CanPotentiallyTransportReusable(Actor passenger, Actor target, bool landPathAvailable) =>
			HasPotentialTransport(passenger, target, landPathAvailable, reusableRoundTrip: true, out _);

		bool IFransCaptureTransportService.TryRequestReusableTransport(
			IBot bot, Actor passenger, Actor target, bool landPathAvailable)
		{
			using var _ = BotIssuer.IssueAs(IssuerName);
			if (!HasPotentialTransport(passenger, target, landPathAvailable, reusableRoundTrip: true, out var existing))
				return false;
			if (existing != null)
				return true;

			var mission = new TransportMission(passenger, target, landPathAvailable, world.WorldTick, reusableRoundTrip: true);
			missions[passenger] = mission;
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world, "{0}: reusable SpecOps transport accepted {1} for insertion toward {2}.", player, passenger, target);
			if (!TryAssignExistingTransport(bot, mission))
				RequestBestTransport(bot, mission, landPathAvailable);
			return true;
		}

		bool IFransCaptureTransportService.TryConsumeCompletedReusableInsertion(Actor passenger, out Actor target)
		{
			using var _ = BotIssuer.IssueAs(IssuerName);
			target = null;
			if (passenger == null || !missions.TryGetValue(passenger, out var mission) || !mission.ReusableRoundTrip ||
				mission.State != MissionState.Handoff)
				return false;

			target = mission.Target;
			mission.State = MissionState.Standby;
			mission.StandbyStartedTick = world.WorldTick;
			mission.StartedTick = world.WorldTick;
			if (mission.Transport != null && !mission.Transport.Disposed && mission.Transport.IsInWorld && !mission.Transport.IsDead)
			{
				QueueStopOrder(null, mission.Transport);
				if (Info.GroundTransportTypes.Contains(mission.Transport.Info.Name))
					ApplyCaptureEscortHoldFire(mission);
			}

#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world, "{0}: reusable SpecOps insertion completed for {1}; {2} stays reserved near the drop area for extraction.",
					player, passenger, mission.Transport);
			return true;
		}

		bool IFransCaptureTransportService.TryBeginReusableExtraction(IBot bot, Actor passenger)
		{
			using var _ = BotIssuer.IssueAs(IssuerName);
			if (passenger == null || !missions.TryGetValue(passenger, out var mission) || !mission.ReusableRoundTrip ||
				mission.State != MissionState.Standby || passenger.Disposed || !passenger.IsInWorld || passenger.IsDead ||
				!ValidateAssignedTransport(mission))
				return false;

			if (!TryResolveExtractionPickup(mission, out var passengerCell, out var transportCell))
				return false;

			mission.ExtractionPassengerCell = passengerCell;
			mission.ExtractionTransportCell = transportCell;
			mission.State = MissionState.ExtractPickup;
			mission.StartedTick = world.WorldTick;
			mission.NextBoardingRetryTick = 0;
			mission.BoardingOrderIssued = false;
			mission.NextPassengerPickupReassertTick = world.WorldTick + Info.PassengerPickupReassertInterval;
			mission.LastPassengerPickupDistanceSquared = (passenger.Location - passengerCell).LengthSquared;
			ResetTransportMoveState(mission);
			if (!IsLandingCraftLegStillSafe(mission, mission.ExtractionTransportCell, out var landingCraftFailure))
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world,
						"{0}: reusable SpecOps LST extraction pickup rejects {1} for {2}: {3}.",
						player, mission.Transport, mission.Passenger, landingCraftFailure);
				((IFransCaptureTransportService)this).CancelCaptureTransport(bot, mission.Passenger);
				return false;
			}
			// §19.6: deferred to this module's own tick — these orders would carry the caller's
			// issuer (SpecOps/seam) and bounce off the order gate.
			mission.InitialOrdersPending = true;
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world, "{0}: reusable SpecOps extraction begins for {1} with {2}; rendezvous {3}/{4} then return toward {5}.",
					player, passenger, mission.Transport, passengerCell, transportCell, mission.PickupTransportCell);
			return true;
		}

		bool IFransCaptureTransportService.TryRequestCaptureTransport(
			IBot bot, Actor passenger, Actor target, bool landPathAvailable)
		{
			using var _ = BotIssuer.IssueAs(IssuerName);
			if (!HasPotentialTransport(passenger, target, landPathAvailable, reusableRoundTrip: false, out var existing))
				return false;

			if (existing != null)
				return true;

			var mission = new TransportMission(passenger, target, landPathAvailable, world.WorldTick, reusableRoundTrip: false);
			missions[passenger] = mission;

#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world, "{0}: Frans transport accepted capture passenger {1} for target {2}.",
					player, passenger, target);

			if (!TryAssignExistingTransport(bot, mission))
				RequestBestTransport(bot, mission, landPathAvailable);

			return true;
		}

		bool IFransCaptureTransportService.TryConsumeCompletedCaptureTransport(Actor passenger, out Actor target)
		{
			target = null;
			if (passenger == null || !missions.TryGetValue(passenger, out var mission) ||
				mission.State != MissionState.Handoff)
				return false;

			target = mission.Target;

			// APCs stay reserved after DROP so they can escort the same engineer until
			// ownership is physically confirmed. TRAN/LST are released immediately.
			if (mission.Transport != null && !mission.Transport.Disposed &&
				Info.GroundTransportTypes.Contains(mission.Transport.Info.Name))
				mission.State = MissionState.Escort;
			else
				missions.Remove(passenger);

			return true;
		}

		int IFransCaptureTransportService.CountTransportedPassengers(string actorType)
		{
			// keys are one entry per leg passenger, so run riders count individually.
			return missions.Keys.Count(p =>
				p != null &&
				!p.Disposed &&
				!p.IsDead &&
				!p.IsInWorld &&
				p.Info.Name == actorType);
		}

		static IEnumerable<(Actor Passenger, Actor Target)> AllLegs(TransportMission mission)
		{
			if (mission.RunLegs != null)
				foreach (var leg in mission.RunLegs)
					yield return leg;
			else if (mission.Passenger != null)
				yield return (mission.Passenger, mission.Target);
		}

		/// <summary>
		/// ENG-T: one transport carries the whole run. The run mission is registered under EVERY
		/// leg passenger (single-owner semantics per passenger — SpecOps/Engineer leases and
		/// IsHandlingPassenger/IsCaptureTargetReserved see each rider) while one shared
		/// TransportMission drives the craft; Distinct() in the manage loop keeps it single-owner.
		/// </summary>
		bool IFransCaptureTransportService.TryRequestCaptureRun(
			IBot bot, IReadOnlyList<Actor> passengers, IReadOnlyList<Actor> targets) =>
			TryRequestCaptureRunCore(bot, passengers, targets, queueProduction: true);

#if CAMEO_DEV_LOGGING
		// Exclusive stage counters within a single provider call. Dispose also runs on refusals.
		sealed class CaptureCommitTime : IDisposable
		{
			readonly Player owner;
			readonly int tick;
			readonly long[] parts = new long[7];
			readonly int[] stages;
			readonly long start = Stopwatch.GetTimestamp();
			long previous;
			int part;

			public CaptureCommitTime(Player owner, int tick, int[] stages = null)
			{
				this.owner = owner;
				this.tick = tick;
				this.stages = stages;
				previous = start;
			}

			public void Mark(int next)
			{
				var now = Stopwatch.GetTimestamp();
				parts[part] += now - previous;
				previous = now;
				part = next;
			}

			static long Us(long ticks) => ticks * 1000000L / Stopwatch.Frequency;

			public void Dispose()
			{
				// ENGINEER-HANDOFF-CRAFT-TIMING-01 (DEV only): the stage this request ended in.
				if (stages != null)
					stages[part]++;

				Mark(6);
				var total = Us(previous - start);
				if (total >= 5000)
					Log.Write("debug", $"ENG-COMMIT-SPLIT-01 seat={owner.InternalName} tick={tick} total_us={total} validate_us={Us(parts[0])} potential_us={Us(parts[1])} vet_us={Us(parts[2])} leases_us={Us(parts[3])} assign_us={Us(parts[4])} unwind_production_us={Us(parts[5])} publish_us={Us(parts[6])}");
			}
		}
#endif

		/// <summary>The run admission. queueProduction false = ENGDROP Trigger A: an existing craft or a refusal, never a build.</summary>
		bool TryRequestCaptureRunCore(
			IBot bot, IReadOnlyList<Actor> passengers, IReadOnlyList<Actor> targets, bool queueProduction,
			DropConstraints constraints = null, IReadOnlyList<CPos> vettedRoute = null)
		{
#if CAMEO_DEV_LOGGING
			using var commitTime = world != null && world.WorldTick > 10 && OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world)
				? new CaptureCommitTime(player, world.WorldTick, captureStageDev) : null;
#endif
			using var _ = BotIssuer.IssueAs(IssuerName);

			// ENGINEER-TRANSPORT-COST-01 (row engineer_transport_cost_01): the steps of this one request share the transport index, the queue list,
			// the buildable names and the live counts. Ended on every way out of the method.
			using var captureScopeEnd = captureScope.Begin(Info.CaptureRequestScope);
#if CAMEO_DEV_LOGGING
			// ENGINEER-TRANSPORT-TIMING-01 (DEV only): one ENG-TRANSPORT-SCOPE-01 line when this request stayed open 2 ms or longer.
			if (world != null && world.WorldTick > 10 && OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				captureScope.Label(player.InternalName, world.WorldTick);
#endif
			if (bot == null || passengers == null || targets == null ||
				passengers.Count == 0 || passengers.Count != targets.Count)
				return false;

			// ENGINEER-HANDOFF-CRAFT-01: while the craft asked for an earlier refused run is still on its way, a hand-off is refused here, cheaply.
			if (HandoffCraftWaits(queueProduction, vettedRoute != null))
#if CAMEO_DEV_LOGGING
				return CaptureNoteWaitDev();
#else
				return false;
#endif

			// every leg must be individually valid before any state is registered.
			for (var i = 0; i < passengers.Count; i++)
			{
				var passenger = passengers[i];
				var target = targets[i];
				if (!IsValidPassenger(passenger) || !IsValidCaptureTarget(target) ||
					missions.ContainsKey(passenger) ||
					!IsMissionCompatibleTransportRequest(passenger, target) ||
					IsWaitingTransportPairCoolingDown(passenger, target))
					return false;
			}

			if (missions.Values.Distinct().Count() >= Info.MaximumActiveMissions)
				return false;

			// Transport choice rides on the anchor leg only: the run unloads everyone at the
			// first stop, so legs past the first never steer the craft. The caller only rolls
			// the dice once a foot path exists — declare land reachability honestly so ground
			// transports stay eligible next to air inserts.
#if CAMEO_DEV_LOGGING
			commitTime?.Mark(1);
#endif
			if (!HasPotentialTransport(passengers[0], targets[0], landPathAvailable: true,
				reusableRoundTrip: false, out var existing, captureCommit: true) || existing != null)
				return false;

			// CAMEO-LOCAL: ENGDROP - bind the route Trigger A vetted to this commit: the craft the commit would use must plan exactly that
			// journey now, else the run is refused before any state or lease is touched.
#if CAMEO_DEV_LOGGING
			commitTime?.Mark(2);
#endif
			if (vettedRoute != null &&
				(!FindStartableCraft(passengers, targets, constraints ?? DropConstraints.None, out var vetCraft, out var vetPlan) ||
				PlanJourney(vetCraft, vetPlan) is not { } vetJourney || !vetJourney.SequenceEqual(vettedRoute)))
				return false;

			// §19.6 order-gate compatibility: whoever drives a unit must hold its lease, so each leg's
			// lease moves from the consumer (the seam's Capture claim) to this module for the ride —
			// boarding orders then count as owned. The handoff is all-or-nothing so the seam's
			// assignments never record a leg the run did not take; a refused run frees the
			// transferred claims so the seam's foot path re-takes them on its next scan.
#if CAMEO_DEV_LOGGING
			commitTime?.Mark(3);
#endif
			var leases = BotUnitLeases.Of(player);
			var legs = new List<(Actor Passenger, Actor Target)>();
			for (var i = 0; i < passengers.Count; i++)
			{
				// R6 (row lease_exact_releases): only a free unit or one held for a capture job is taken; row off = the old unconditional transfer.
				if (BotMissionLease.TakeFromCapture(leases, passengers[i], LeaseOwner, BotLeasePurpose.Mission, Info.TransportLeaseTicks))
				{
					legs.Add((passengers[i], targets[i]));
					continue;
				}

				foreach (var taken in legs)
					BotMissionLease.EndExact(leases, taken.Passenger, LeaseOwner, BotLeasePurpose.Mission);
				return false;
			}

			var mission = new TransportMission(legs[0].Passenger, legs[0].Target, landPathAvailable: true,
				world.WorldTick, reusableRoundTrip: false)
			{
				RunLegs = legs,
				RunTargetByPassenger = legs.ToDictionary(l => l.Passenger, l => l.Target),
				RunMissionId = $"transport:{legs[0].Passenger.ActorID}",
				Constraints = constraints, // CAMEO-LOCAL: ENGDROP
				NoProduction = !queueProduction,
				RunGeneration = ++runGeneration
			};

			// Commit only when the planner can put a real craft on the run NOW: a craft that
			// has to be BUILT outlasts the pickup budget, and legs parked in Waiting just burn
			// the full mission timeout. The refusal still leaves one production request behind
			// so run demand grows the transport fleet for the next roll; the engineers walk.
#if CAMEO_DEV_LOGGING
			commitTime?.Mark(4);
#endif
			if (!TryAssignExistingTransport(bot, mission))
			{
#if CAMEO_DEV_LOGGING
				commitTime?.Mark(5);
#endif
				foreach (var leg in legs)
					BotMissionLease.EndExact(leases, leg.Passenger, LeaseOwner, BotLeasePurpose.Mission);
				// ENGINEER-HANDOFF-CRAFT-01: a kept craft stood ready and the run was still refused (no plan or no safe route): the note ends, nothing is built.
				if (HandoffCraftNoRoute(queueProduction))
					return false;

				if (queueProduction)
					RequestBestTransport(bot, mission, landPathAvailable: true);
				HandoffCraftWanted(queueProduction, mission);
				return false;
			}

#if CAMEO_DEV_LOGGING
			commitTime?.Mark(6);
#endif
			foreach (var leg in mission.RunLegs)
				missions[leg.Passenger] = mission;

#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world,
					"{0}: Frans transport accepted capture RUN {1} ({2} engineers) led by {3} for first stop {4}.",
					player, mission.RunMissionId, legs.Count, mission.Passenger, mission.Target);

			BotMissionLog.Write(new BotMissionRecord
			{
				Player = player, MissionId = mission.RunMissionId, Attempt = 1,
				State = BotMissionAttemptState.Committed, Executor = "Transport",
				MissionType = "transport", TargetCell = mission.Target.Location, Units = passengers.Count
			});
			return true;
		}

		bool IFransCaptureTransportService.TryConsumeDelivered(Actor passenger, out Actor target)
		{
			using var _ = BotIssuer.IssueAs(IssuerName);
			target = null;
			if (passenger == null || !missions.TryGetValue(passenger, out var mission) ||
				mission.State != MissionState.Handoff || mission.RunLegs == null)
				return false;

			if (!mission.RunDeliveredTargets.Remove(passenger, out target))
				return false;

			// this passenger is now owned by the engineer module again; drop its key and its
			// ride lease (§19.6) so the seam's orders on it pass the order gate at once. The run
			// mission itself ends when every delivered leg has been consumed (or pruned dead).
			BotMissionLease.EndExact(BotUnitLeases.Of(player), passenger, LeaseOwner, BotLeasePurpose.Mission);
			missions.Remove(passenger);
			if (mission.RunDeliveredTargets.Count == 0 &&
				!AllLegs(mission).Any(leg => missions.ContainsKey(leg.Passenger)))
			{
				ReleaseTransport(mission);
				BotMissionLog.Write(new BotMissionRecord
				{
					Player = player, MissionId = mission.RunMissionId, Attempt = 1,
					State = BotMissionAttemptState.Success, Reason = "done", Executor = "Transport",
					MissionType = "transport", TargetCell = mission.Target?.Location
				});
			}

			return true;
		}

		/// <summary>Run-aware teardown: remove every leg key, release the craft, emit the terminal card.</summary>
		void EndRunMission(IBot bot, TransportMission mission, BotMissionAttemptState state, string reason)
		{
			if (mission.RunLegs == null)
				return;

			var units = AllLegs(mission).Count();
			var legLeases = BotUnitLeases.Of(player);
			foreach (var leg in mission.RunLegs.ToArray())
			{
				// S24 ruling item 5: the cleanup is qualified by the run. A leg whose engineer was handed back and has since joined a NEWER run
				// (its entry now points at that run) is not this run's to release: neither its entry nor its ride lease is touched.
				// A second call finds RunLegs null (above), so the cleanup is idempotent.
				// With no entry at all the ride lease may still be ours (a lead-only removal), so the lease is ended and nothing is removed.
				var release = TransportLossRules.LegReleaseFor(missions.TryGetValue(leg.Passenger, out var current), ReferenceEquals(current, mission));
				if (release == TransportLegRelease.Skip)
					continue;

				BotMissionLease.EndExact(legLeases, leg.Passenger, LeaseOwner, BotLeasePurpose.Mission);
				if (release == TransportLegRelease.LeaseAndEntry)
					missions.Remove(leg.Passenger);
			}

			var transport = mission.Transport;
			if (transport != null && !transport.Disposed && transport.IsInWorld && !transport.IsDead)
				QueueStopOrder(bot, transport);
			ReleaseTransport(mission);
			mission.RunLegs = null;
			mission.RunDeliveredTargets.Clear();

			BotMissionLog.Write(new BotMissionRecord
			{
				Player = player, MissionId = mission.RunMissionId, Attempt = 1,
				State = state, Reason = reason, Executor = "Transport",
				MissionType = "transport", Units = units
			});
		}

		// ENG-T seam (#694): the CA-neutral provider contract for EngineerBotModule forwards onto
		// the Frans capture-transport service — one transport system (DESIGN §22), not two.
		bool IBotCaptureTransportProvider.TryRequestCaptureRun(IBot bot, IReadOnlyList<Actor> passengers,
			IReadOnlyList<Actor> targets) =>
			AsSelf(() => ((IFransCaptureTransportService)this).TryRequestCaptureRun(bot, passengers, targets));

		// CAMEO-LOCAL: ENGDROP - constrained run requests, side-effect-free readiness and RequestAbort (see the ENGDROP block below).
		bool IBotCaptureTransportProvider.CanStartCaptureRun(IReadOnlyList<Actor> passengers, IReadOnlyList<Actor> targets,
			DropConstraints constraints) =>
			AsSelf(() => CanStartConstrainedRun(passengers, targets, constraints));

		bool IBotCaptureTransportProvider.TryPlanCaptureRoute(IReadOnlyList<Actor> passengers, IReadOnlyList<Actor> targets,
			DropConstraints constraints, out IReadOnlyList<CPos> route) =>
			TryPlanConstrainedRouteAsSelf(passengers, targets, constraints, out route);

		bool TryPlanConstrainedRouteAsSelf(IReadOnlyList<Actor> passengers, IReadOnlyList<Actor> targets, DropConstraints constraints, out IReadOnlyList<CPos> route)
		{
			using var _ = BotIssuer.IssueAs(IssuerName);
			return TryPlanConstrainedRoute(passengers, targets, constraints, out route);
		}

		bool IBotCaptureTransportProvider.TryRequestConstrainedCaptureRun(IBot bot, IReadOnlyList<Actor> passengers,
			IReadOnlyList<Actor> targets, DropConstraints constraints, bool queueProduction, IReadOnlyList<CPos> vettedRoute, out string runIdentity)
		{
			runIdentity = null;
			if (passengers == null || targets == null || passengers.Count == 0 || passengers.Count != targets.Count)
				return false;

			var accepted = AsSelf(() => TryRequestCaptureRunCore(bot, passengers, targets, queueProduction, constraints ?? DropConstraints.None, vettedRoute));
			if (accepted && missions.TryGetValue(passengers[0], out var mission))
				runIdentity = RunIdentity(mission);

			return accepted;
		}

		bool IBotCaptureTransportProvider.RequestAbort(IBot bot, string runIdentity, Actor passenger, string reason) =>
			AsSelf(() => AbortRun(bot, runIdentity, passenger, reason));

		// ENG-HANDOFF (design 05 section 4.6): the availability stamp. It is derived, not raised at each site: the number of missions, the number of reserved
		// transports and the number of own live cargo carriers in the world. Any of them moving (a transport built, lost, reserved or freed, a mission started
		// or ended) moves the stamp. Read at most once per world tick; a read orders nothing and draws no random number.
		int availabilityVersion;
		int availabilityTick = -1;
		(int Missions, int Reserved, int Carriers) availabilitySignature;

		// ENGINEER-HANDOFF-FREE-STAMP-01: the free craft seen at the last stamp, and how often that count went up.
		int availabilityFreeSeen;
		int availabilityFreeGains;

		int IBotCaptureTransportProvider.TransportAvailabilityVersion
		{
			get
			{
				if (availabilityTick == world.WorldTick)
					return availabilityVersion;

				availabilityTick = world.WorldTick;
				var carriers = 0;
				var freeOnly = Info.AvailabilityFreeCraft;
				var stampLeases = freeOnly ? BotUnitLeases.Of(player) : null;
				foreach (var a in world.ActorsHavingTrait<Cargo>())
					if (a.Owner == player && a.IsInWorld && !a.IsDead && (!freeOnly || AvailabilityFree(a, stampLeases)))
						carriers++;

				// ENGINEER-HANDOFF-FREE-STAMP-01: with the row on the stamp moves only when a craft became free (the count of free craft went up).
				if (freeOnly)
					carriers = FransFreeStamp.Gains(ref availabilityFreeSeen, ref availabilityFreeGains, carriers);

				var signature = (missions.Count, transportReservations.Count, carriers);
				if (freeOnly)
					signature = (0, 0, carriers);

				if (signature != availabilitySignature)
				{
					availabilitySignature = signature;
					availabilityVersion++;
				}

				return availabilityVersion;
			}
		}

		bool IBotCaptureTransportProvider.IsHandlingPassenger(Actor passenger) =>
			AsSelf(() => ((IFransCaptureTransportService)this).IsHandlingPassenger(passenger));

		bool IBotCaptureTransportProvider.TryConsumeDelivered(Actor passenger, out Actor target)
		{
			using var _ = BotIssuer.IssueAs(IssuerName);
			return ((IFransCaptureTransportService)this).TryConsumeDelivered(passenger, out target);
		}

		void IFransCaptureTransportService.CancelCaptureTransport(IBot bot, Actor passenger)
		{
			using var _ = BotIssuer.IssueAs(IssuerName);
			if (passenger == null || !missions.TryGetValue(passenger, out var mission))
				return;

			// ENG-T: cancelling ONE run passenger releases just that leg — a leg already inside
			// the cargo bay still rides to the drop (native Unload is all-at-once) but is never
			// delivered, so its owner reclaims it on the ground and sends it on foot.
			if (mission.IsRunMission)
			{
				if (!passenger.Disposed && passenger.IsInWorld && !passenger.IsDead && passenger.TraitOrDefault<Passenger>()?.Transport == null)
					QueueStopOrder(bot, passenger);
				ReleaseRunLeg(mission, passenger);
				if (mission.RunLegs.Count == 0)
					EndRunMission(bot, mission, BotMissionAttemptState.Released, "dropped");
				return;
			}

			var transport = mission.Transport;
			if (transport != null && (transport.Disposed || !transport.IsInWorld || transport.IsDead))
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world,
						"{0}: capture transport cancellation found vanished/destroyed transport {1} for {2}; mission is released without reading traits from the destroyed actor.",
						player, transport, passenger);
				if (!passenger.Disposed && passenger.IsInWorld && !passenger.IsDead)
					QueueStopOrder(bot, passenger);

				ReleaseTransport(mission);
				missions.Remove(passenger);
				return;
			}

			if (IsPassengerLoaded(mission))
			{
				BeginRetreat(bot, mission, "capture mission was cancelled while E6 was already aboard");
				return;
			}

			if (!passenger.Disposed && passenger.IsInWorld && !passenger.IsDead)
				QueueStopOrder(bot, passenger);
			if (transport != null && !transport.Disposed && transport.IsInWorld && !transport.IsDead)
				QueueStopOrder(bot, transport);

			ReleaseTransport(mission);
			missions.Remove(passenger);
		}

		void IFransCaptureTransportService.CancelCaptureTransport(IBot bot, uint passengerActorId)
		{
			using var _ = BotIssuer.IssueAs(IssuerName);
			if (passengerActorId == 0)
				return;

			var passenger = missions.Keys.FirstOrDefault(candidate =>
				candidate != null && candidate.ActorID == passengerActorId);
			if (passenger != null)
				((IFransCaptureTransportService)this).CancelCaptureTransport(bot, passenger);
		}

		bool IFransCaptureTransportService.IsTransportReserved(Actor transport)
		{
			return transport != null && transportReservations.ContainsKey(transport);
		}

		int IFransCaptureTransportService.MaximumLandingCraftPool => LandingCraftPoolCap();
		int IFransCaptureTransportService.MaximumNonStrategicLandingCraftPool => NonStrategicLandingCraftPoolCap();

		int IFransCaptureTransportService.CountLandingCraftPool(IBot bot)
		{
			var live = Info.LandingCraftTypes.Sum(CountLiveOwnedTransportType);
			var unitBuilder = requestUnitProduction?.FirstEnabledTraitOrDefault();
			if (unitBuilder == null)
				return live;

			return live + Info.LandingCraftTypes.Sum(type => CountPendingProduction(bot, unitBuilder, type));
		}

		FransLandingCraftPoolDiagnostic IFransCaptureTransportService.GetLandingCraftPoolDiagnostic(IBot bot)
		{
			var authoritative = ((IFransCaptureTransportService)this).CountLandingCraftPool(bot);
			var physical = Info.LandingCraftTypes.Sum(CountLiveOwnedTransportType);
			var physicalCrafts = world.Actors
				.Where(IsLiveOwnedTransport)
				.Where(actor => Info.LandingCraftTypes.Contains(actor.Info.Name))
				.OrderBy(actor => actor.ActorID)
				.Select(FormatLandingCraftDiagnostic)
				.ToArray();

			var unitBuilder = requestUnitProduction?.FirstEnabledTraitOrDefault();
			var requested = unitBuilder == null
				? Array.Empty<string>()
				: Info.LandingCraftTypes
					.OrderBy(type => type)
					.Select(type => $"{type}:{unitBuilder.RequestedProductionCount(bot, type)}")
					.ToArray();
			var requestedCount = unitBuilder == null
				? 0
				: Info.LandingCraftTypes.Sum(type => unitBuilder.RequestedProductionCount(bot, type));
			var nativeQueuedCount = authoritative - physical - requestedCount;

			var queuesByCategory = AIUtils.FindQueuesByCategory(player);
			var nativeQueues = Info.LandingCraftTypes
				.SelectMany(type => world.Map.Rules.Actors.TryGetValue(type, out var actorInfo) &&
					actorInfo.TraitInfoOrDefault<BuildableInfo>() is BuildableInfo buildable
						? buildable.Queue.Distinct().SelectMany(category => queuesByCategory[category])
						: Enumerable.Empty<ProductionQueue>())
				.Where(queue => queue.Enabled)
				.Distinct()
				.Select(queue => new
				{
					Queue = queue,
					Items = queue.AllQueued()
						.Where(item => Info.LandingCraftTypes.Contains(item.Item))
						.Select(item => item.Item)
						.OrderBy(item => item)
						.ToArray()
				})
				.Where(entry => entry.Items.Length > 0)
				.OrderBy(entry => entry.Queue.Actor.ActorID)
				.Select(entry => $"queueActor={entry.Queue.Actor.ActorID}/{entry.Queue.Actor.Info.Name}:items={string.Join(",", entry.Items)}")
				.ToArray();

			return new FransLandingCraftPoolDiagnostic(
				physical,
				requestedCount,
				nativeQueuedCount,
				authoritative,
				physicalCrafts.Length == 0 ? "none" : string.Join(";", physicalCrafts),
				requested.Length == 0 ? "none" : string.Join(",", requested),
				nativeQueues.Length == 0 ? "none" : string.Join(";", nativeQueues));
		}

		string FormatLandingCraftDiagnostic(Actor craft)
		{
			var cargo = craft.TraitOrDefault<Cargo>();
			var cargoState = cargo == null
				? "Missing"
				: cargo.IsTraitDisabled
					? "Disabled"
					: $"Count{cargo.Passengers.Count()}({string.Join(",", cargo.Passengers.OrderBy(passenger => passenger.ActorID).Select(passenger => passenger.ActorID))})";

			var mobile = craft.TraitOrDefault<Mobile>();
			var mobileState = mobile == null
				? "Missing"
				: mobile.IsTraitDisabled
					? "Disabled"
					: mobile.IsTraitPaused ? "Paused" : "Operational";
			var regionState = mobile == null || mobile.IsTraitDisabled || mobile.IsTraitPaused
				? "NotEvaluated"
				: transportTopology != null && transportTopology.TryGetNavalRegionId(mobile.ToCell, out var region)
					? region.ToString()
					: "Unknown";

			string reservationState;
			if (!transportReservations.TryGetValue(craft, out var owner))
				reservationState = "None";
			else
			{
				var mission = missions.Values.FirstOrDefault(candidate =>
					candidate.Transport == craft && candidate.Passenger == owner);
				var lifecycle = mission == null
					? "ExternalUnknown"
					: mission.ReusableRoundTrip ? $"ReusableCapture/{mission.State}" : $"Capture/{mission.State}";
				reservationState = $"owner={owner.ActorID}/{owner.Info.Name},lifecycle={lifecycle}";
			}

			return $"{craft.ActorID}/{craft.Info.Name}:cargo={cargoState},reservation={reservationState},mobile={mobileState},region={regionState}";
		}

		bool TryGetPreemptableCaptureLandingCraftMission(Actor transport, out TransportMission mission)
		{
			mission = null;
			if (!IsLiveOwnedTransport(transport) || !Info.LandingCraftTypes.Contains(transport.Info.Name))
				return false;

			var cargo = transport.TraitOrDefault<Cargo>();
			if (cargo == null || cargo.IsTraitDisabled || !cargo.IsEmpty())
				return false;

			mission = missions.Values.FirstOrDefault(candidate =>
				candidate.Transport == transport && IsPreLoadLandingCraftMissionPreemptible(candidate));
			return mission != null;
		}

		bool IsPreLoadLandingCraftMissionPreemptible(TransportMission mission)
		{
			if (mission == null || IsPassengerLoaded(mission))
				return false;

			return !mission.ReusableRoundTrip || mission.State is MissionState.Waiting or MissionState.Pickup;
		}

		bool IFransCaptureTransportService.CanStrategicExpansionClaimTransport(Actor transport)
		{
			if (!IsLiveOwnedTransport(transport) || !Info.LandingCraftTypes.Contains(transport.Info.Name))
				return false;

			if (!transportReservations.ContainsKey(transport))
				return true;

			return TryGetPreemptableCaptureLandingCraftMission(transport, out _);
		}

		bool IFransCaptureTransportService.TryReserveStrategicExpansionTransport(Actor transport, Actor reservationOwner)
		{
			using var _ = BotIssuer.IssueAs(IssuerName);
			if (!IsLiveOwnedTransport(transport) || reservationOwner == null ||
				!Info.LandingCraftTypes.Contains(transport.Info.Name))
				return false;

			if (!transportReservations.TryGetValue(transport, out var currentOwner))
				return TryReserveTransport(transport, reservationOwner);
			if (currentOwner == reservationOwner)
				return true;

			if (!TryGetPreemptableCaptureLandingCraftMission(transport, out var mission))
				return false;

			if (!ResetMissionForStrategicLSTPreemption(null, mission, transport))
				return false;

			if (!TryReserveTransport(transport, reservationOwner))
				return false;

#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world,
					"{0}: MCV STRATEGIC LST PRIORITY preempts empty pre-load transport LST {1} from passenger {2}. The passenger mission remains alive in WAITING and may use another transport after the MCV expansion claim.",
					player, transport, mission.Passenger);
			return true;
		}

		bool ResetMissionForStrategicLSTPreemption(IBot bot, TransportMission mission, Actor transport)
		{
			if (mission?.Passenger == null || mission.Transport != transport || !IsLiveOwnedTransport(transport) ||
				!Info.LandingCraftTypes.Contains(transport.Info.Name) || !IsPreLoadLandingCraftMissionPreemptible(mission))
				return false;

			var cargo = transport.TraitOrDefault<Cargo>();
			if (cargo == null || cargo.IsTraitDisabled || !cargo.IsEmpty())
				return false;

			QueueStopOrder(bot, mission.Passenger);
			QueueStopOrder(bot, transport);
			RestoreCaptureEscortStance(mission);
			ReleaseTransportReservation(transport, mission.Passenger);
			mission.Transport = null;
			mission.RequestedTransportType = null;
			mission.State = MissionState.Waiting;
			mission.StartedTick = world.WorldTick;
			mission.NextProductionRequestTick = world.WorldTick + Info.ProductionRequestCooldown;
			mission.NextBoardingRetryTick = 0;
			mission.BoardingOrderIssued = false;
			mission.NextUnloadRetryTick = 0;
			mission.UnloadStopOrderTransport = null;
			mission.CancelAfterDrop = false;
			mission.RetreatDropCell = null;
			mission.AirWaypoints.Clear();
			mission.AirWaypointIndex = 0;
			return true;
		}

		bool TryReserveTransport(Actor transport, Actor owner)
		{
			if (!IsLiveOwnedTransport(transport) || owner == null)
				return false;

			return TransportReservationRules.TryReserve(transportReservations, transport, owner);
		}

		void ReleaseTransportReservation(Actor transport, Actor owner)
		{
			TransportReservationRules.Release(transportReservations, transport, owner);
		}

		bool IFransCaptureTransportService.TryReserveExternalTransport(Actor transport, Actor reservationOwner) =>
			TryReserveTransport(transport, reservationOwner);

		void IFransCaptureTransportService.ReleaseExternalTransport(Actor transport, Actor reservationOwner) =>
			ReleaseTransportReservation(transport, reservationOwner);

		bool IsWaitingTransportPairCoolingDown(Actor passenger, Actor target)
		{
			if (passenger == null || target == null)
				return false;

			var key = (passenger.ActorID, target.ActorID);
			if (!waitingTransportFailures.TryGetValue(key, out var state))
				return false;

			return world.WorldTick < state.CooldownUntil;
		}

		void RegisterWaitingTransportFailure(TransportMission mission)
		{
			var key = (mission.Passenger.ActorID, mission.Target.ActorID);
			if (!waitingTransportFailures.TryGetValue(key, out var state))
			{
				state = new WaitingTransportFailureState();
				waitingTransportFailures[key] = state;
			}

			state.ConsecutiveFailures++;
			if (state.ConsecutiveFailures < Info.WaitingForTransportFailureLimit)
				return;

			state.CooldownUntil = world.WorldTick + Info.WaitingForTransportFailureCooldown;
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world,
					"{0}: capture transport suppresses repeated impossible route {1} -> {2} for {3} WT after {4} WAITING failures; engineer is released for normal reconsideration.",
					player, mission.Passenger, mission.Target, Info.WaitingForTransportFailureCooldown, state.ConsecutiveFailures);
		}

		void RegisterAbortedLoadedMissionCooldown(TransportMission mission)
		{
			if (Info.AbortedLoadedMissionRetryCooldown <= 0 || mission?.Passenger == null || mission.Target == null)
				return;

			var key = (mission.Passenger.ActorID, mission.Target.ActorID);
			if (!waitingTransportFailures.TryGetValue(key, out var state))
			{
				state = new WaitingTransportFailureState();
				waitingTransportFailures[key] = state;
			}

			state.ConsecutiveFailures = 0;
			state.CooldownUntil = Math.Max(state.CooldownUntil, world.WorldTick + Info.AbortedLoadedMissionRetryCooldown);
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world,
					"{0}: capture transport cools RETREAT-aborted pair {1} -> {2} through WT {3} ({4} WT); the engineer may pursue other targets but this newly proven dangerous corridor cannot be re-entered immediately.",
					player, mission.Passenger, mission.Target, state.CooldownUntil, Info.AbortedLoadedMissionRetryCooldown);
		}

		void ClearWaitingTransportFailure(Actor passenger, Actor target)
		{
			if (passenger != null && target != null)
				waitingTransportFailures.Remove((passenger.ActorID, target.ActorID));
		}

		bool IsLegPassengerLoaded(TransportMission mission, Actor passenger)
		{
			if (mission?.Transport == null || passenger == null)
				return false;

			var transport = mission.Transport;
			if (passenger.Disposed || passenger.IsDead || passenger.IsInWorld ||
				transport.Disposed || !transport.IsInWorld || transport.IsDead)
				return false;

			var passengerTrait = passenger.TraitOrDefault<Passenger>();
			var cargo = transport.TraitOrDefault<Cargo>();
			return passengerTrait?.Transport == transport && cargo != null && cargo.Passengers.Contains(passenger);
		}

		bool IsPassengerLoaded(TransportMission mission)
		{
			return IsLegPassengerLoaded(mission, mission?.Passenger);
		}

		// ENG-T: a run is "loaded" when ANY surviving leg passenger is aboard (retreat still
		// carries them out), and "done boarding" only when EVERY living leg is aboard.
		bool AnyRunPassengerLoaded(TransportMission mission) =>
			mission.RunLegs != null && mission.RunLegs.Any(leg => IsLegPassengerLoaded(mission, leg.Passenger));

		bool AllLiveRunPassengersLoaded(TransportMission mission) =>
			mission.RunLegs != null && mission.RunLegs.All(leg => IsLegPassengerLoaded(mission, leg.Passenger));

		static bool LegAlive(Actor actor) => actor != null && !actor.Disposed && !actor.IsDead;

		void PruneRunLegs(TransportMission mission)
		{
			if (mission.RunLegs == null)
				return;

			foreach (var leg in mission.RunLegs.Where(leg => !LegAlive(leg.Passenger)).ToArray())
				ReleaseRunLeg(mission, leg.Passenger);
		}

		// §19.6 order-gate hygiene: a service call arriving on another module's tick can only
		// mutate mission bookkeeping — the caller's issuer would make our orders look foreign.
		// The first physical orders therefore ride this flag and land here, under our own issuer.
		void FlushInitialOrders(IBot bot, TransportMission mission)
		{
			if (!mission.InitialOrdersPending)
				return;

			mission.InitialOrdersPending = false;
			if (mission.State == MissionState.Pickup)
				QueuePickupMoves(bot, mission);
			else if (mission.State == MissionState.ExtractPickup)
				QueueExtractionPickupMoves(bot, mission);

			if (mission.Transport != null && mission.Transport.IsInWorld && !mission.Transport.Disposed &&
				Info.GroundTransportTypes.Contains(mission.Transport.Info.Name))
				ApplyCaptureEscortHoldFire(mission);
		}

		void ManageMission(IBot bot, TransportMission mission)
		{
			using var fransPerfBlock = FransBotLog.Profile(world, player, "Transport.ManageMission");

			// LC1 heartbeat: re-claim the leased transport so the failsafe expiry never fires
			// mid-mission; ReleaseTransport ends it when the craft is freed. Run legs ride under
			// this module's lease for the duration (handed over at commit, §19.6) — renew them too.
			// Aboard passengers are not in the world and cannot be claimed or stolen anyway.
			var leases = BotUnitLeases.Of(player);
			if (mission.Transport != null)
				BotUnitLeases.TryClaim(leases, mission.Transport, LeaseOwner,
					BotLeasePurpose.Mission, Info.TransportLeaseTicks);
			if (mission.RunLegs != null)
			{
				List<Actor> lostLegs = null;
				foreach (var leg in mission.RunLegs)
					if (missions.ContainsKey(leg.Passenger) && leg.Passenger.IsInWorld && leg.Passenger.Owner == player
						&& !BotUnitLeases.TryClaim(leases, leg.Passenger, LeaseOwner,
							BotLeasePurpose.Mission, Info.TransportLeaseTicks))
						(lostLegs ??= new List<Actor>()).Add(leg.Passenger);

				// A denied renewal means a §19.6 emergency took the passenger mid-run — drop its leg so
				// the run stops waiting on a unit this module no longer owns. No CancelActivity here: a bot
				// acts ONLY through orders (it runs on the host alone; touching an actor directly desyncs a
				// multiplayer game), and the emergency's own non-queued order already replaces the boarding.
				if (lostLegs != null)
					foreach (var lost in lostLegs)
						ReleaseRunLeg(mission, lost);
			}

			if (mission.State == MissionState.Escort)
			{
				ManageEscort(bot, mission);
				return;
			}

			if (mission.State == MissionState.Return)
			{
				ManageReturnHome(bot, mission);
				return;
			}
			if (mission.State == MissionState.Standby)
			{
				ManageReusableStandby(mission);
				return;
			}
			if (mission.State == MissionState.ExtractPickup)
			{
				ManageExtractionPickup(bot, mission);
				return;
			}
			if (mission.State == MissionState.ExtractReturn)
			{
				ManageExtractionReturn(bot, mission);
				return;
			}
			if (mission.State == MissionState.ExtractDrop)
			{
				ManageExtractionDrop(bot, mission);
				return;
			}

			// ENG-T: dead legs are pruned every scan; the run survives losing the creation
			// anchor as long as another leg is still alive. Handoff (delivered) runs only
			// drain here — the engineer owner consumes each leg through TryConsumeDelivered.
			if (mission.IsRunMission)
			{
				PruneRunLegs(mission);
				if (mission.RunLegs.Count == 0)
				{
					EndRunMission(bot, mission,
						mission.RunDeliveredTargets.Count > 0 || mission.State == MissionState.Handoff
							? BotMissionAttemptState.Success : BotMissionAttemptState.Failed,
						mission.RunDeliveredTargets.Count > 0 || mission.State == MissionState.Handoff
							? "done" : "lost_units");
					return;
				}

				// a Handoff run has no driver work left; Consume/cleanup owns the rest.
				if (mission.State == MissionState.Handoff)
					return;
			}

			var passenger = mission.Passenger;
			if (passenger == null || passenger.Disposed || passenger.IsDead)
			{
				if (mission.IsRunMission)
				{
					// the anchor leg died but others live — legs already hold their own targets.
					// A Waiting run has no assigned transport yet and all planning reads the dead
					// anchor's geometry, so release now instead of stalling until MissionTimeout.
					if (mission.State == MissionState.Waiting)
					{
						EndRunMission(bot, mission, BotMissionAttemptState.Released, "lost_units");
						return;
					}

					passenger = null;
				}
				else
				{
					ReleaseTransport(mission);
					if (passenger != null)
						missions.Remove(passenger);
					return;
				}
			}

			// a retreat-triggered native Unload changes the phase to DROP while
			// CancelAfterDrop remains latched. Do not re-enter RETREAT every mission scan
			// just because the original capture target is still invalid; DROP owns the
			// passenger until physical unload succeeds or the normal phase timeout fires.
			var allTargetsInvalid = mission.IsRunMission
				? !AllLegs(mission).Any(leg => IsValidCaptureTarget(leg.Target))
				: !IsValidCaptureTarget(mission.Target);
			if (!mission.ReusableRoundTrip && mission.State != MissionState.Retreat && !mission.CancelAfterDrop && allTargetsInvalid)
			{
				if (mission.IsRunMission ? AnyRunPassengerLoaded(mission) : IsPassengerLoaded(mission))
				{
					BeginRetreat(bot, mission, "capture target is no longer valid while E6 is aboard");
					return;
				}

				if (mission.IsRunMission)
				{
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
						FransBotLog.BotDebug(world, "{0}: capture RUN {1} released; no leg target remains capturable.",
							player, mission.RunMissionId);
					EndRunMission(bot, mission, BotMissionAttemptState.Released, "target_gone");
					return;
				}

#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world, "{0}: capture transport released {1}; target {2} is no longer capturable.",
						player, passenger, mission.Target);
				ReleaseTransport(mission);
				missions.Remove(passenger);
				return;
			}

			var phaseTimeout = mission.State == MissionState.Retreat ? Info.RetreatTimeout : Info.MissionTimeout;
			var timeoutStartedTick = mission.State == MissionState.Waiting ? mission.MissionStartedTick : mission.StartedTick;
			if (phaseTimeout > 0 && world.WorldTick - timeoutStartedTick >= phaseTimeout)
			{
				if (mission.State == MissionState.Retreat)
				{
					ManageRetreatTimeout(bot, mission);
					return;
				}

#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world,
						"{0}: capture transport mission for {1} timed out in state {2} after {3} WT without progress.",
						player, passenger, mission.State, world.WorldTick - timeoutStartedTick);

				if (mission.State == MissionState.Waiting)
					RegisterWaitingTransportFailure(mission);

				if (mission.IsRunMission ? AnyRunPassengerLoaded(mission) : IsPassengerLoaded(mission))
				{
					BeginRetreat(bot, mission, "mission timeout while E6 was already aboard");
					return;
				}

				if (mission.IsRunMission)
				{
					EndRunMission(bot, mission, BotMissionAttemptState.Failed, "timeout");
					return;
				}

				((IFransCaptureTransportService)this).CancelCaptureTransport(bot, passenger);
				return;
			}

			switch (mission.State)
			{
				case MissionState.Waiting:
					ManageWaitingForTransport(bot, mission);
					break;
				case MissionState.Pickup:
					ManagePickup(bot, mission);
					break;
				case MissionState.Move:
					ManageMove(bot, mission);
					break;
				case MissionState.Drop:
					ManageDrop(bot, mission);
					break;
				case MissionState.Handoff:
				case MissionState.Standby:
				case MissionState.ExtractPickup:
				case MissionState.ExtractReturn:
				case MissionState.ExtractDrop:
					break;
				case MissionState.Retreat:
					ManageRetreat(bot, mission);
					break;
			}
		}

		void ManageWaitingForTransport(IBot bot, TransportMission mission)
		{
			if (!mission.Passenger.IsInWorld)
				return;

			if (TryAssignExistingTransport(bot, mission))
				return;

			if (world.WorldTick >= mission.NextProductionRequestTick)
				RequestBestTransport(bot, mission, mission.LandPathAvailable);
		}

		IEnumerable<string> PreferredTransportTypesFor(bool reusableRoundTrip) =>
			reusableRoundTrip
				? Info.ReusablePreferredTransportTypes.Concat(Info.PreferredTransportTypes).Distinct()
				: Info.PreferredTransportTypes;

		IEnumerable<string> PreferredTransportTypesFor(TransportMission mission) =>
			PreferredTransportTypesFor(mission != null && mission.ReusableRoundTrip);

		bool TryAssignExistingTransport(IBot bot, TransportMission mission)
		{
			var planningPass = new PassengerTargetProofPlanningPass(PreferredTransportTypesFor(mission));
			var stopwatch = Stopwatch.StartNew();
			var success = TryAssignExistingTransportCore(bot, mission, planningPass);
			stopwatch.Stop();
			LogTransportPlanPerf(mission, planningPass, stopwatch.Elapsed.TotalMilliseconds);
			return success;
		}

		bool TryAssignExistingTransportCore(IBot bot, TransportMission mission,
			PassengerTargetProofPlanningPass planningPass)
		{
			ILookup<string, Actor> byType = null;
			foreach (var type in planningPass.OrderedCandidateTypes)
			{
				if (mission.FailedTransportTypes.Contains(type) || !IsConfiguredTransportType(type))
					continue;

				foreach (var transport in FindAvailableTransports(type, ref byType))
				{
					planningPass.RecordPhysicalCandidate(type);
					// a physical transport actor is route-tested at most once for this
					// mission until PASSENGER/TARGET geometry changes or the long retry cooldown
					// expires. The transport driving around no longer invalidates a negative proof.
					if (!TryGetCachedOrPlanTransport(mission, transport, planningPass, out var plan))
					{
						RecordReusableAirTransportPlanFailure(mission, transport);
						continue;
					}

					// CAMEO-LOCAL: ENGDROP - a plan that violates the run's hard exclusion geometry is a refusal for this craft.
					if (!ConstraintsAllow(mission, transport, plan))
						continue;

					if (!TryReserveTransport(transport, mission.Passenger))
						continue;

					// LC1: the transport is mission-owned — claim it through the shared lease
					// registry (Mission purpose) so squad/beacon/crate modules leave it alone.
					if (!BotUnitLeases.TryClaim(BotUnitLeases.Of(player), transport, LeaseOwner,
						BotLeasePurpose.Mission, Info.TransportLeaseTicks))
					{
						ReleaseTransportReservation(transport, mission.Passenger);
						continue;
					}

					mission.Transport = transport;
					mission.RequestedTransportType = null;
					mission.PickupPassengerCell = plan.PickupPassengerCell;
					mission.PickupTransportCell = plan.PickupTransportCell;
					mission.DropTransportCell = plan.DropTransportCell;
					mission.StartedTick = world.WorldTick;
					mission.State = MissionState.Pickup;
					mission.NextBoardingRetryTick = 0;
					mission.BoardingOrderIssued = false;
					mission.NextUnloadRetryTick = 0;
					mission.CancelAfterDrop = false;
					mission.NextPassengerPickupReassertTick = world.WorldTick + Info.PassengerPickupReassertInterval;
					mission.LastPassengerPickupDistanceSquared = mission.Passenger.IsInWorld
						? (mission.Passenger.Location - mission.PickupPassengerCell).LengthSquared
						: int.MaxValue;
					ResetTransportMoveState(mission);
					ClearWaitingTransportFailure(mission.Passenger, mission.Target);

					planningPass.Success = true;
					planningPass.SelectedTransport = transport;
					planningPass.SelectedPickup = plan.PickupTransportCell;
					planningPass.SelectedDrop = plan.DropTransportCell;

#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
						FransBotLog.BotDebug(world, mission.ReusableRoundTrip
							? "{0}: reusable SpecOps transport assigned {1} to {2}; pickup {3}/{4}, insertion {5}, target {6}."
							: "{0}: capture transport assigned {1} to {2}; pickup {3}/{4}, drop {5}, target {6}.",
							player, transport, mission.Passenger, plan.PickupPassengerCell,
							plan.PickupTransportCell, plan.DropTransportCell, mission.Target);

					// §19.6: requests can arrive on ANOTHER module's tick — orders issued here carry
					// the caller's issuer and bounce off the order gate (holder is this module). The
					// BotTick loop flushes them under our own issuer — still same tick when assignment
					// runs inside the manage loop.
					mission.InitialOrdersPending = true;
					return true;
				}
			}

			return false;
		}

		void LogTransportPlanPerf(TransportMission mission, PassengerTargetProofPlanningPass planningPass, double elapsedMs)
		{
			if (mission == null || planningPass == null || !mission.ReusableRoundTrip ||
				(planningPass.PhysicalPathSearches == 0 && elapsedMs < 10.0) ||
				world.WorldTick < nextTransportPlanPerfLogTick)
				return;

			nextTransportPlanPerfLogTick = world.WorldTick + 250;
			try
			{
#if CAMEO_DEV_LOGGING
				var passenger = mission.Passenger;
				var target = mission.Target;
				var selected = planningPass.SelectedTransport;
				var selectedActor = selected == null ? "none" : selected.ActorID.ToString();
				var selectedType = selected?.Info.Name ?? "none";
				var selectedPickup = planningPass.Success ? planningPass.SelectedPickup.ToString() : "none";
				var selectedDrop = planningPass.Success ? planningPass.SelectedDrop.ToString() : "none";
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					OpenRA.Log.Write("debug",
						$"[TRANSPORT PLAN PERF][WT {world.WorldTick}] passenger={passenger.ActorID}/{passenger.Info.Name}/{passenger.Location} " +
						$"target={target.ActorID}/{target.Info.Name}/{target.Location} reusable={mission.ReusableRoundTrip} " +
						$"orderedCandidateTransportTypes=[{string.Join(",", planningPass.OrderedCandidateTypes)}] " +
						$"physicalCandidateCountByType=[{planningPass.FormatPhysicalCandidates()}] " +
						$"retainedPickupCount={planningPass.RetainedPickupCount} retainedDropCount={planningPass.RetainedDropCount} " +
						$"targetApproachCount={planningPass.TargetApproachCount} exitSourceCount={planningPass.ExitSourceCount} " +
						$"logicalPassengerTargetProofRequests={planningPass.LogicalRequests} " +
						$"physicalPassengerTargetPathSearches={planningPass.PhysicalPathSearches} " +
						$"passengerTargetProofMemoHits={planningPass.MemoHits} passengerTargetProofMemoEntries={planningPass.MemoEntries} " +
						$"nativePathCostCallbackCalls={planningPass.NativePathCostCallbackCalls} logicalFirstSuccessPosition={planningPass.LogicalFirstSuccessPosition} " +
						$"selectedTransport={selectedActor}/{selectedType} selectedPickup={selectedPickup} selectedDrop={selectedDrop} " +
						$"result={(planningPass.Success ? "success" : "failure")} elapsedMs={elapsedMs:0.00}");
#endif
			}
			catch
			{
				// Aggregate diagnostics must never affect transport selection or mission ownership.
			}
		}

		void RecordReusableAirTransportPlanFailure(TransportMission mission, Actor transport)
		{
			if (mission == null || transport == null || !mission.ReusableRoundTrip ||
				!Info.AirTransportTypes.Contains(transport.Info.Name))
				return;

			var type = transport.Info.Name;
			if (!mission.FailedReusableAirPlanActorIdsByType.TryGetValue(type, out var failedActors))
			{
				failedActors = [];
				mission.FailedReusableAirPlanActorIdsByType[type] = failedActors;
			}

			if (!failedActors.Add(transport.ActorID) ||
				failedActors.Count < Info.ReusableSpecOpsAirTransportFailureProofLimit)
				return;

			if (mission.FailedTransportTypes.Add(type))
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world,
						"{0}: reusable SpecOps route {1} -> {2} rejects transport type {3} for this mission after {4} distinct physical craft failed the bounded route proof. No more identical {3} production will be requested for this passenger/target attempt.",
						player, mission.Passenger, mission.Target, type, failedActors.Count);
		}

		int CountLiveOwnedTransportType(string type) =>
			captureScope.IsOpen
				? captureScope.LiveCount(world.Actors, IsLiveOwnedTransport, static a => a.Info.Name, type)
				: world.Actors.Count(a => IsLiveOwnedTransport(a) && a.Info.Name == type);

		bool QueueGroundRiskAwareMove(Actor actor, CPos destination, FransRiskRole role, FransRiskTolerance tolerance)
		{
			var mobile = actor?.TraitOrDefault<Mobile>();
			if (mobile == null || mobile.IsTraitDisabled || mobile.IsTraitPaused ||
				mobile.PathFinder is not PathFinder pathFinder || !world.Map.Contains(destination))
				return false;

			int CustomCost(CPos cell) => cell == mobile.ToCell ? 0 : riskModelService.GetPathCost(actor, cell, role, tolerance);
			var initialPath = pathFinder.FindPathToTargetCell(actor, [mobile.ToCell], destination,
				BlockedByActor.Immovable, CustomCost, laneBias: false);
			if (initialPath == null || initialPath.Count == 0 ||
				riskModelService.EvaluateRoute(actor, initialPath, role, tolerance).IsCritical)
				return false;

			// PathFinder returns target-to-source. Preserve the accepted risk-aware route with a
			// bounded native waypoint packet instead of installing a custom synchronized activity.
			var orderedPath = initialPath
				.AsEnumerable()
				.Reverse()
				.Where(cell => cell != mobile.ToCell)
				.ToArray();
			if (orderedPath.Length == 0)
			{
				QueueMoveOrder(null, actor, destination);
				return true;
			}

			const int MaximumMoveWaypoints = 4;
			var waypointCount = Math.Min(MaximumMoveWaypoints, orderedPath.Length);
			var queued = false;
			for (var i = 1; i <= waypointCount; i++)
			{
				var index = (int)((long)i * orderedPath.Length / waypointCount) - 1;
				QueueMoveOrder(null, actor, orderedPath[index], queued);
				queued = true;
			}

			return true;
		}

		void QueueTransportMove(IBot bot, Actor transport, CPos destination)
		{
			if (transport == null || transport.Disposed || !transport.IsInWorld || transport.IsDead)
				return;

			if (Info.AirTransportTypes.Contains(transport.Info.Name))
			{
				bot.QueueOrder(new Order("Land", transport, Target.FromCell(world, destination), false));
				return;
			}

			if (Info.LandingCraftTypes.Contains(transport.Info.Name))
			{
				// The capture-transport planner has already proven this pickup/drop naval leg using
				// fair RiskModel intel. Native Move now owns cell-by-cell LST path execution.
				// Do not install a dynamic Frans GetPathCost callback while the craft is moving.
				QueueMoveOrder(bot, transport, destination);
				return;
			}

			QueueGroundRiskAwareMove(transport, destination, TransportRiskRole(transport), FransRiskTolerance.Cautious);
		}

		void QueuePlainRetreatMove(IBot bot, Actor transport, CPos destination)
		{
			if (transport == null || transport.Disposed || !transport.IsInWorld || transport.IsDead || !world.Map.Contains(destination))
				return;

			if (IsAirTransport(transport))
				bot.QueueOrder(new Order("Land", transport, Target.FromCell(world, destination), false));
			else
				QueueMoveOrder(bot, transport, destination);
		}

		void QueuePickupMoves(IBot bot, TransportMission mission)
		{
			var passenger = mission.Passenger;
			var transport = mission.Transport;

			if (passenger.IsInWorld && passenger.Location != mission.PickupPassengerCell)
				QueueGroundRiskAwareMove(passenger, mission.PickupPassengerCell, FransRiskRole.Capturer, FransRiskTolerance.Cautious);

			if (transport.IsInWorld && transport.Location != mission.PickupTransportCell)
			{
				if (IsAirTransport(transport) && Info.EnableAirTransportRiskRouting)
				{
					if (!StartAirMove(bot, mission, mission.PickupTransportCell, "pickup"))
						FailAssignedTransport(mission);
				}
				else
					QueueTransportMove(bot, transport, mission.PickupTransportCell);
			}
		}

		void ManagePickup(IBot bot, TransportMission mission)
		{
			if (mission.IsRunMission)
			{
				ManageRunPickup(bot, mission);
				return;
			}

			if (!ValidateAssignedTransport(mission))
			{
				FailAssignedTransport(mission);
				return;
			}

			if (IsPassengerLoaded(mission))
			{
				mission.BoardingOrderIssued = false;
				BeginLoadedMove(bot, mission);
				return;
			}

			var passenger = mission.Passenger;
			var transport = mission.Transport;
			var passengerTrait = passenger.TraitOrDefault<Passenger>();
			if (passengerTrait == null)
			{
				FailAssignedTransport(mission);
				return;
			}

			if (!passenger.IsInWorld)
				return;

			if (Info.GroundTransportTypes.Contains(transport.Info.Name))
				ApplyCaptureEscortHoldFire(mission);

			// once native EnterTransport has been issued, boarding owns the passenger.
			// ReservedCargo is the strongest signal, but the queued activity may need a few ticks
			// before that reservation appears. Do not let the pickup-progress watchdog cancel or
			// replace native boarding during that window. Only retry after the native activity has
			// actually ended (passenger idle, no reservation) and the normal retry interval elapsed.
			if (mission.BoardingOrderIssued || passengerTrait.ReservedCargo != null)
			{
				if (passengerTrait.ReservedCargo != null || !passenger.IsIdle || world.WorldTick < mission.NextBoardingRetryTick)
					return;

				mission.BoardingOrderIssued = false;
			}

			var passengerPickupDistanceSquared = (passenger.Location - mission.PickupPassengerCell).LengthSquared;
			var passengerAtPickup = passengerPickupDistanceSquared <= Info.PickupArrivalRadius * Info.PickupArrivalRadius;
			if (!passengerAtPickup)
			{
				var watchdogDue = world.WorldTick >= mission.NextPassengerPickupReassertTick;
				var notMakingProgress = watchdogDue && passengerPickupDistanceSquared >= mission.LastPassengerPickupDistanceSquared;
				if (watchdogDue && (passenger.IsIdle || notMakingProgress))
					QueueGroundRiskAwareMove(passenger, mission.PickupPassengerCell, FransRiskRole.Capturer, FransRiskTolerance.Cautious);

				if (watchdogDue)
				{
					mission.LastPassengerPickupDistanceSquared = passengerPickupDistanceSquared;
					mission.NextPassengerPickupReassertTick = world.WorldTick + Info.PassengerPickupReassertInterval;
				}
			}

			var transportAtPickup =
				(transport.Location - mission.PickupTransportCell).LengthSquared <= Info.PickupArrivalRadius * Info.PickupArrivalRadius;
			if (!transportAtPickup)
			{
				if (IsAirTransport(transport) && Info.EnableAirTransportRiskRouting)
				{
					if (!ManageAirMove(bot, mission, mission.PickupTransportCell, "pickup", loaded: false))
					{
#if CAMEO_DEV_LOGGING
						if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
							FransBotLog.BotDebug(world,
								"{0}: capture TRAN {1} cannot keep a non-critical bounded corridor to pickup {2}; releasing it and trying another transport.",
								player, transport, mission.PickupTransportCell);
						FailAssignedTransport(mission);
						return;
					}
				}
				else
					ManageNonAirMove(bot, mission, mission.PickupTransportCell);
			}

			if (!passengerAtPickup || !transportAtPickup || !passenger.IsIdle || world.WorldTick < mission.NextBoardingRetryTick)
				return;

			var cargo = transport.TraitOrDefault<Cargo>();
			if (cargo == null || cargo.IsTraitDisabled || !cargo.Info.Types.Contains(passengerTrait.Info.CargoType) ||
				!cargo.HasSpace(passengerTrait.Info.Weight))
			{
				FailAssignedTransport(mission);
				return;
			}

			if (Info.LandingCraftTypes.Contains(transport.Info.Name) && IsPendingExpansionLandingCraft(transport))
			{
				if (ResetMissionForStrategicLSTPreemption(bot, mission, transport))
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
						FransBotLog.BotDebug(world,
							"{0}: final MCV strategic LST priority check releases empty pre-load transport LST {1} from passenger {2} immediately before EnterTransport. The passenger mission remains active in WAITING.",
							player, transport, passenger);
				return;
			}

			if (mission.NextBoardingRetryTick == 0)
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world, "{0}: {1} is boarding capture transport {2}; native EnterTransport now owns the passenger until load or a clean failed retry.", player, passenger, transport);
			mission.BoardingOrderIssued = true;
			mission.NextBoardingRetryTick = world.WorldTick + Info.BoardingRetryInterval;
			bot.QueueOrder(new Order("EnterTransport", passenger, Target.FromActor(transport), false));
		}

		/// <summary>
		/// ENG-T run boarding: every living leg converges on the one craft through native
		/// EnterTransport. A leg that cannot board (no space, dead, diverted) is RELEASED so its
		/// owner sends it on foot, and once at least one engineer is aboard a stalled boarding
		/// line no longer holds the craft — the loaded subset departs and the rest walk.
		/// </summary>
		void ManageRunPickup(IBot bot, TransportMission mission)
		{
			if (!ValidateAssignedTransport(mission))
			{
				FailAssignedTransport(mission);
				return;
			}

			if (mission.RunLegs.All(leg => IsLegPassengerLoaded(mission, leg.Passenger)))
			{
				mission.BoardingOrderIssued = false;
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world, "{0}: capture RUN {1} EMBARKED {2} engineer(s) in {3} {4}; moving to the drop.",
						player, mission.RunMissionId, mission.RunLegs.Count, mission.Transport.Info.Name, mission.Transport.ActorID);
				BotMissionLog.Write(new BotMissionRecord
				{
					Player = player, MissionId = mission.RunMissionId, Attempt = 1,
					State = BotMissionAttemptState.Progressing, Executor = "Transport",
					MissionType = "transport", Units = mission.RunLegs.Count
				});
				BeginLoadedMove(bot, mission);
				return;
			}

			var transport = mission.Transport;
			var cargo = transport.TraitOrDefault<Cargo>();
			if (cargo == null || cargo.IsTraitDisabled)
			{
				FailAssignedTransport(mission);
				return;
			}

			var transportAtPickup =
				(transport.Location - mission.PickupTransportCell).LengthSquared <= Info.PickupArrivalRadius * Info.PickupArrivalRadius;
			if (!transportAtPickup)
			{
				if (IsAirTransport(transport) && Info.EnableAirTransportRiskRouting)
				{
					if (!ManageAirMove(bot, mission, mission.PickupTransportCell, "run pickup", loaded: false))
					{
#if CAMEO_DEV_LOGGING
						if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
							FransBotLog.BotDebug(world,
								"{0}: capture RUN {1} TRAN {2} cannot keep a non-critical bounded corridor to pickup {3}; releasing it and trying another transport.",
								player, mission.RunMissionId, transport, mission.PickupTransportCell);
						FailAssignedTransport(mission);
						return;
					}
				}
				else
					ManageNonAirMove(bot, mission, mission.PickupTransportCell);
			}

			if (Info.GroundTransportTypes.Contains(transport.Info.Name))
				ApplyCaptureEscortHoldFire(mission);

			// Native EnterTransport owns each passenger's approach once issued; legs that never
			// board fall out on the partial-departure/timeout rules below and walk instead.
			var boardingStalled = world.WorldTick >= mission.NextBoardingRetryTick;
			foreach (var leg in mission.RunLegs.ToArray())
			{
				var passenger = leg.Passenger;
				if (IsLegPassengerLoaded(mission, passenger))
					continue;

				var passengerTrait = passenger.TraitOrDefault<Passenger>();
				if (passengerTrait == null || !passenger.IsInWorld)
				{
					ReleaseRunLeg(mission, passenger);
					continue;
				}

				if (mission.RunBoardingIssued.Contains(passenger))
				{
					if (passengerTrait.ReservedCargo != null || !passenger.IsIdle || !boardingStalled)
						continue;

					mission.RunBoardingIssued.Remove(passenger);
				}

				if (!cargo.Info.Types.Contains(passengerTrait.Info.CargoType) || !cargo.HasSpace(passengerTrait.Info.Weight))
				{
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
						FransBotLog.BotDebug(world,
							"{0}: capture RUN {1} releases leg {2}; transport {3} has no room for it — the engineer walks to {4}.",
							player, mission.RunMissionId, passenger, transport, leg.Target);
					ReleaseRunLeg(mission, passenger);
					continue;
				}

				if (world.WorldTick < mission.NextBoardingRetryTick && mission.RunBoardingIssued.Count > 0)
					continue;

				mission.RunBoardingIssued.Add(passenger);
				mission.NextBoardingRetryTick = world.WorldTick + Info.BoardingRetryInterval;
				mission.LastBoardingProgressTick = world.WorldTick;
				bot.QueueOrder(new Order("EnterTransport", passenger, Target.FromActor(transport), false));
			}

			// Partial departure: with passengers already aboard, a boarding line that made no
			// progress for a few retry windows releases the stragglers and flies with the subset.
			var anyLoaded = mission.RunLegs.Any(leg => IsLegPassengerLoaded(mission, leg.Passenger));
			if (anyLoaded && mission.RunBoardingIssued.Count == 0 &&
				mission.RunLegs.Any(leg => !IsLegPassengerLoaded(mission, leg.Passenger)) &&
				world.WorldTick - mission.LastBoardingProgressTick >= Info.BoardingRetryInterval * 4)
			{
				foreach (var leg in mission.RunLegs.Where(leg => !IsLegPassengerLoaded(mission, leg.Passenger)).ToArray())
				{
					if (!leg.Passenger.Disposed && leg.Passenger.IsInWorld && !leg.Passenger.IsDead)
						QueueStopOrder(bot, leg.Passenger);
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
						FransBotLog.BotDebug(world,
							"{0}: capture RUN {1} departs without {2}; boarding stalled and the craft already carries engineers — this leg walks to {3}.",
							player, mission.RunMissionId, leg.Passenger, leg.Target);
					ReleaseRunLeg(mission, leg.Passenger);
				}
			}
		}

		/// <summary>Drop one leg out of a run so the owner module sees the passenger as unhandled again.</summary>
		void ReleaseRunLeg(TransportMission mission, Actor passenger)
		{
			BotMissionLease.EndExact(BotUnitLeases.Of(player), passenger, LeaseOwner, BotLeasePurpose.Mission);
			missions.Remove(passenger);
			mission.RunBoardingIssued.Remove(passenger);
			mission.RunDeliveredTargets.Remove(passenger);
			mission.RunLegs.RemoveAll(leg => leg.Passenger == passenger);
		}

		void BeginLoadedMove(IBot bot, TransportMission mission)
		{
			mission.BoardingOrderIssued = false;
			if (mission.Transport != null && Info.GroundTransportTypes.Contains(mission.Transport.Info.Name))
				ApplyCaptureEscortHoldFire(mission);
			mission.StartedTick = world.WorldTick;
			mission.State = MissionState.Move;
			ResetTransportMoveState(mission);
			RefreshMovingTargetGroundDropAtBoarding(mission);
			if (!IsLandingCraftLegStillSafe(mission, mission.DropTransportCell, out var landingCraftFailure))
			{
				BeginRetreat(bot, mission, landingCraftFailure);
				return;
			}
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world, "{0}: {1} loaded into {2}; MOVE begins toward {3}.",
					player, mission.Passenger, mission.Transport, mission.DropTransportCell);

			if (IsAirTransport(mission.Transport) && Info.EnableAirTransportRiskRouting)
			{
				if (!StartAirMove(bot, mission, mission.DropTransportCell, "loaded capture"))
					BeginRetreat(bot, mission, "no non-critical bounded corridor remained after E6 boarded");
			}
			else
				QueueTransportMove(bot, mission.Transport, mission.DropTransportCell);
		}

		void RefreshMovingTargetGroundDropAtBoarding(TransportMission mission)
		{
			// transportTopology is null on the genericbot provider arm: without landmass
			// topology no ground drop refresh is possible (ground planning already declined).
			if (transportTopology == null ||
				mission?.Target == null || mission.Target.Disposed || !mission.Target.IsInWorld || mission.Target.IsDead ||
				mission.Target.Info.HasTraitInfo<BuildingInfo>() || mission.Transport == null ||
				!Info.GroundTransportTypes.Contains(mission.Transport.Info.Name))
				return;

			var transport = mission.Transport;
			var transportMobile = transport.TraitOrDefault<Mobile>();
			var passengerMobile = mission.Passenger?.TraitOrDefault<Mobile>();
			if (transportMobile == null || passengerMobile == null || transportMobile.IsTraitDisabled || transportMobile.IsTraitPaused)
				return;

			var targetCell = mission.Target.Location;
			var targetLandmassKnown = transportTopology.TryGetGroundLandmassId(targetCell, out var targetLandmassId);
			foreach (var drop in world.Map.FindTilesInAnnulus(targetCell, Info.MinimumDropRadius, Info.MaximumDropRadius)
				.Where(c => world.Map.Contains(c) && transportMobile.CanEnterCell(c, check: BlockedByActor.Immovable) &&
					transportMobile.CanStayInCell(c) &&
					!riskModelService.EvaluateCell(transport, c, FransRiskRole.SupportVehicle, FransRiskTolerance.Cautious).IsCritical)
				.Where(c => !targetLandmassKnown ||
					(transportTopology.TryGetGroundLandmassId(c, out var id) && id == targetLandmassId))
				.OrderBy(c => (c - targetCell).LengthSquared).ThenBy(c => c.Y).ThenBy(c => c.X)
				.Take(Info.GroundTransportMaximumDropCandidates))
			{
				if (!AdjacentCells(drop).Any(c => passengerMobile.CanEnterCell(c, check: BlockedByActor.Immovable) && passengerMobile.CanStayInCell(c)) ||
					!TryFindPath(transport, transportMobile, transportMobile.ToCell, drop, out _))
					continue;

				if (mission.DropTransportCell != drop)
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
						FransBotLog.BotDebug(world,
							"{0}: moving SpecOps target {1} refreshed ground-transport drop at boarding: {2} -> {3}. Transport now commits to this intercept; after unload the specialist resumes native pursuit/capture.",
							player, mission.Target, mission.DropTransportCell, drop);
				mission.DropTransportCell = drop;
				return;
			}
		}

		// TRANSPORT-LOST fix (S23 ruling item 8): the craft of a mission is gone (destroyed, captured, reservation lost). A run mission ends as a whole:
		// every engineer's entry is removed and its ride lease is returned at once, so the engineer module sees the survivors again on its next pass,
		// and one final mission record is written. Before, only the lead engineer's entry was removed and the leases waited for their expiry.
		// A non-run mission keeps its old release.
		void EndLostTransport(IBot bot, TransportMission mission, string reason)
		{
			if (mission.IsRunMission)
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world, "{0}: capture RUN {1} LOST its transport ({2}); every engineer is released and handed back at once.",
						player, mission.RunMissionId, reason);
				EndRunMission(bot, mission, TransportLossRules.EndState, reason);
				return;
			}

			ReleaseTransport(mission);
			if (mission.Passenger != null)
				missions.Remove(mission.Passenger);
		}

		void ManageMove(IBot bot, TransportMission mission)
		{
			if (!ValidateAssignedTransport(mission))
			{
				EndLostTransport(bot, mission, TransportLossRules.LostMoving);
				return;
			}

			if (!IsPassengerLoaded(mission))
			{
				if (mission.Passenger.IsInWorld)
				{
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
						FransBotLog.BotDebug(world,
							"{0}: capture passenger {1} left transport {2} before DROP; mission is released for SpecOps reconsideration.",
							player, mission.Passenger, mission.Transport);
					ReleaseTransport(mission);
					missions.Remove(mission.Passenger);
				}
				return;
			}

			var transport = mission.Transport;
			if (Info.GroundTransportTypes.Contains(transport.Info.Name))
				ApplyCaptureEscortHoldFire(mission);
			if (!IsLandingCraftLegStillSafe(mission, mission.DropTransportCell, out var landingCraftFailure))
			{
				BeginRetreat(bot, mission, landingCraftFailure);
				return;
			}

			var distanceSquared = (transport.Location - mission.DropTransportCell).LengthSquared;
			if (distanceSquared > Info.DropArrivalRadius * Info.DropArrivalRadius)
			{
				if (IsAirTransport(transport) && Info.EnableAirTransportRiskRouting)
				{
					if (!ManageAirMove(bot, mission, mission.DropTransportCell, "loaded capture", loaded: true))
						BeginRetreat(bot, mission, "newly critical known risk blocks the remaining capture corridor");
				}
				else
					ManageNonAirMove(bot, mission, mission.DropTransportCell);
				return;
			}

			if (Info.GroundTransportTypes.Contains(transport.Info.Name))
			{
				// arrival owns the transition. A stale auto-target/move activity must
				// never keep Tanya/E6/Thief trapped in Cargo at the drop point.
				ApplyCaptureEscortHoldFire(mission);
				BeginDrop(bot, mission);
				return;
			}

			if (!transport.IsIdle)
				return;

			BeginDrop(bot, mission);
		}

		bool WaitForSynchronizedIdleBeforeUnload(IBot bot, TransportMission mission, bool issueStop)
		{
			var transport = mission?.Transport;
			if (transport == null || transport.Disposed || !transport.IsInWorld || transport.IsDead)
				return true;

			if (transport.IsIdle)
			{
				if (mission.UnloadStopOrderTransport == transport)
					mission.UnloadStopOrderTransport = null;
				return false;
			}

			if (issueStop && mission.UnloadStopOrderTransport != transport)
			{
				QueueStopOrder(bot, transport);
				mission.UnloadStopOrderTransport = transport;
			}

			return true;
		}

		void BeginDrop(IBot bot, TransportMission mission)
		{
			var transport = mission.Transport;
			if (transport == null || transport.Disposed || !transport.IsInWorld || transport.IsDead)
			{
				EndLostTransport(bot, mission, TransportLossRules.LostAtDrop);
				return;
			}

			if (Info.GroundTransportTypes.Contains(transport.Info.Name))
				ApplyCaptureEscortHoldFire(mission);

			if (WaitForSynchronizedIdleBeforeUnload(bot, mission, issueStop: true))
				return;

			var cargo = transport.TraitOrDefault<Cargo>();
			if (cargo == null || !cargo.CanUnload())
				return;

			mission.StartedTick = world.WorldTick;
			mission.State = MissionState.Drop;
			mission.NextUnloadRetryTick = world.WorldTick + Info.UnloadRetryInterval;
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world, "{0}: capture transport {1} begins DROP; issuing one native Unload for {2}.",
					player, mission.Transport, mission.Passenger);
			bot.QueueOrder(new Order("Unload", mission.Transport, false));
		}

		void ManageDrop(IBot bot, TransportMission mission)
		{
			if (mission.IsRunMission)
			{
				ManageRunDrop(bot, mission);
				return;
			}

			var passenger = mission.Passenger;
			var transport = mission.Transport;
			if (passenger == null || passenger.Disposed || passenger.IsDead || transport == null ||
				transport.Disposed || !transport.IsInWorld || transport.IsDead)
			{
				ReleaseTransport(mission);
				if (passenger != null)
					missions.Remove(passenger);
				return;
			}

			var passengerTrait = passenger.TraitOrDefault<Passenger>();
			if (passengerTrait == null)
			{
				ReleaseTransport(mission);
				missions.Remove(passenger);
				return;
			}

			if (passenger.IsInWorld && passengerTrait.Transport == null)
			{
				CompleteUnload(mission);
				return;
			}

			var cargo = transport.TraitOrDefault<Cargo>();
			if (cargo == null || world.WorldTick < mission.NextUnloadRetryTick)
				return;

			if (passengerTrait.Transport == transport && cargo.Passengers.Contains(passenger) && cargo.CanUnload())
			{
				if (Info.GroundTransportTypes.Contains(transport.Info.Name))
					ApplyCaptureEscortHoldFire(mission);
				if (!transport.IsIdle)
					return;

				mission.NextUnloadRetryTick = world.WorldTick + Info.UnloadRetryInterval;
				bot.QueueOrder(new Order("Unload", transport, false));
			}
		}

		void CompleteUnload(TransportMission mission)
		{
			if (mission.CancelAfterDrop)
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world,
						"{0}: {1} safely unloaded from {2} after transport RETREAT; capture mission {3} is cancelled and may be reconsidered later.",
						player, mission.Passenger, mission.Transport, mission.Target);
				RegisterAbortedLoadedMissionCooldown(mission);
				ReleaseTransport(mission);
				missions.Remove(mission.Passenger);
				return;
			}

			if (mission.ReusableRoundTrip)
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world, "{0}: reusable SpecOps {1} unloaded from {2}; insertion handoff begins while the exact transport remains reserved for extraction.",
						player, mission.Passenger, mission.Transport);
				mission.StartedTick = world.WorldTick;
				mission.State = MissionState.Handoff;
				return;
			}

#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world, "{0}: {1} unloaded from {2}; handing the same actor back to FransSpecOps Commander for target {3}.",
					player, mission.Passenger, mission.Transport, mission.Target);

			var keepGroundEscort = mission.Transport != null && !mission.Transport.Disposed &&
				Info.GroundTransportTypes.Contains(mission.Transport.Info.Name);
			if (!keepGroundEscort)
			{
				ReleaseTransport(mission);
				mission.Transport = null;
			}
			else if (!mission.Passenger.Disposed && mission.Passenger.IsInWorld && !mission.Passenger.IsDead &&
				!mission.Transport.Disposed && mission.Transport.IsInWorld && !mission.Transport.IsDead)
			{
				QueueStopOrder(null, mission.Transport);
				ApplyCaptureEscortHoldFire(mission);
			}

			mission.StartedTick = world.WorldTick;
			mission.State = MissionState.Handoff;
		}

		/// <summary>
		/// ENG-T run drop: native Unload empties the whole cargo bay at the first stop. The run
		/// completes when every surviving leg is physically out; each out-leg is then "delivered"
		/// for ITS OWN target so the engineer owner orders exactly that capture (maintainer spec:
		/// after a shared drop, each capturer runs to its own building).
		/// </summary>
		void ManageRunDrop(IBot bot, TransportMission mission)
		{
			var transport = mission.Transport;
			var allOut = mission.RunLegs.Count > 0 &&
				mission.RunLegs.All(leg => leg.Passenger.IsInWorld &&
					leg.Passenger.TraitOrDefault<Passenger>()?.Transport == null);
			if (allOut)
			{
				CompleteRunDrop(bot, mission);
				return;
			}

			if (transport == null || transport.Disposed || !transport.IsInWorld || transport.IsDead)
			{
				// whatever already stepped out is still delivered; whoever stayed aboard is lost.
				CompleteRunDrop(bot, mission);
				return;
			}

			var cargo = transport.TraitOrDefault<Cargo>();
			// S23 item 8 (blocked unload): the step is the pure rule; the reads keep their old order (nothing after "not due" is read).
			var due = cargo != null && world.WorldTick >= mission.NextUnloadRetryTick;
			var canUnloadNow = due && mission.RunLegs.Any(leg => IsLegPassengerLoaded(mission, leg.Passenger)) && cargo.CanUnload();
			var step = TransportUnloadRules.Step(due, canUnloadNow, canUnloadNow && transport.IsIdle);
			if (step == TransportUnloadStep.Wait)
				return;

			if (Info.GroundTransportTypes.Contains(transport.Info.Name))
				ApplyCaptureEscortHoldFire(mission);
			if (step == TransportUnloadStep.HoldFire)
				return;

			mission.NextUnloadRetryTick = world.WorldTick + Info.UnloadRetryInterval;
			bot.QueueOrder(new Order("Unload", transport, false));
		}

		void CompleteRunDrop(IBot bot, TransportMission mission)
		{
			// CancelAfterDrop = the craft retreated and unloaded at a SAFE cell: no leg counts as
			// delivered, everyone goes back to the engineer owner and walks.
			if (mission.CancelAfterDrop)
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world,
						"{0}: capture RUN {1} safely unloaded all passengers from {2} after transport RETREAT; the run is cancelled and every engineer is released.",
						player, mission.RunMissionId, mission.Transport);
				RegisterAbortedLoadedMissionCooldown(mission);
				EndRunMission(bot, mission, BotMissionAttemptState.Released, "dropped");
				return;
			}

			foreach (var leg in mission.RunLegs)
				if (leg.Passenger.IsInWorld && leg.Passenger.TraitOrDefault<Passenger>()?.Transport == null &&
					mission.RunTargetByPassenger.TryGetValue(leg.Passenger, out var legTarget))
					mission.RunDeliveredTargets[leg.Passenger] = legTarget;

#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world,
					"{0}: capture RUN {1} unloaded {2}/{3} passengers from {4}; each delivered engineer is handed back for its own target.",
					player, mission.RunMissionId, mission.RunDeliveredTargets.Count, mission.RunLegs.Count, mission.Transport);

			var keepGroundEscort = mission.Transport != null && !mission.Transport.Disposed &&
				Info.GroundTransportTypes.Contains(mission.Transport.Info.Name);
			if (!keepGroundEscort)
			{
				ReleaseTransport(mission);
				mission.Transport = null;
			}
			else if (mission.Transport.IsInWorld && !mission.Transport.IsDead)
			{
				QueueStopOrder(bot, mission.Transport);
				ApplyCaptureEscortHoldFire(mission);
			}

			mission.StartedTick = world.WorldTick;
			mission.State = MissionState.Handoff;
		}

		void ManageReusableStandby(TransportMission mission)
		{
			if (!ValidateAssignedTransport(mission))
			{
				if (mission.Passenger != null)
					missions.Remove(mission.Passenger);
				return;
			}

			if (Info.GroundTransportTypes.Contains(mission.Transport.Info.Name))
				ApplyCaptureEscortHoldFire(mission);

			if (Info.ReusableStandbyTimeout > 0 && mission.StandbyStartedTick > 0 &&
				world.WorldTick - mission.StandbyStartedTick >= Info.ReusableStandbyTimeout)
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world, "{0}: reusable SpecOps transport {1} timed out waiting for extraction of {2}; releasing transport reservation while specialist remains free in the field.",
						player, mission.Transport, mission.Passenger);
				ReleaseTransport(mission);
				missions.Remove(mission.Passenger);
			}
		}

		bool TryResolveExtractionPickup(TransportMission mission, out CPos passengerCell, out CPos transportCell)
		{
			passengerCell = default;
			transportCell = default;
			if (mission?.Passenger == null || mission.Transport == null || !mission.Passenger.IsInWorld || mission.Passenger.IsDead ||
				!mission.Transport.IsInWorld || mission.Transport.IsDead)
				return false;

			var passenger = mission.Passenger;
			var transport = mission.Transport;
			var passengerMobile = passenger.TraitOrDefault<Mobile>();
			if (passengerMobile == null || passengerMobile.IsTraitDisabled || passengerMobile.IsTraitPaused)
				return false;

			if (IsAirTransport(transport))
			{
				var aircraft = transport.TraitOrDefault<Aircraft>();
				if (aircraft == null)
					return false;
				foreach (var cell in world.Map.FindTilesInAnnulus(passenger.Location, 1, Math.Max(2, Info.GroundPickupSearchRadius))
					.Where(world.Map.Contains)
					.Where(c => aircraft.CanLand(c, blockedByMobile: false))
					.Where(c => !riskModelService.EvaluateCell(transport, c, FransRiskRole.Aircraft, FransRiskTolerance.Cautious).IsCritical)
					.OrderBy(c => (c - passenger.Location).LengthSquared)
					.ThenBy(c => c.X).ThenBy(c => c.Y))
				{
					foreach (var adjacent in AdjacentCells(cell).Where(c => world.Map.Contains(c) &&
						passengerMobile.CanEnterCell(c, check: BlockedByActor.Immovable) && passengerMobile.CanStayInCell(c) &&
						!riskModelService.EvaluateCell(passenger, c, FransRiskRole.Capturer, FransRiskTolerance.Cautious).IsCritical))
					{
						passengerCell = adjacent;
						transportCell = cell;
						return true;
					}
				}
				return false;
			}

			var transportMobile = transport.TraitOrDefault<Mobile>();
			if (transportMobile == null || transportMobile.IsTraitDisabled || transportMobile.IsTraitPaused)
				return false;
			var landingCraft = Info.LandingCraftTypes.Contains(transport.Info.Name);
			var transportRegion = 0;
			var hasTransportRegion = landingCraft && transportTopology != null &&
				transportTopology.TryGetNavalRegionId(transportMobile.ToCell, out transportRegion);
			var candidateLimit = landingCraft ? Info.LandingCraftMaximumPickupCandidates : int.MaxValue;
			var pickupSearchRadius = landingCraft ? Info.LandingCraftPickupSearchRadius : Math.Max(2, Info.GroundPickupSearchRadius);
			var pickupCells = landingCraft
				? AmphibiousHandoffCellsNear(passenger.Location, pickupSearchRadius)
				: world.Map.FindTilesInAnnulus(passenger.Location, 1, pickupSearchRadius);
			foreach (var cell in pickupCells
				.Where(world.Map.Contains)
				.Where(c => transportMobile.CanEnterCell(c, check: BlockedByActor.Immovable) && transportMobile.CanStayInCell(c))
				.Where(c => !landingCraft || !hasTransportRegion ||
					(transportTopology.TryGetNavalRegionId(c, out var region) && region == transportRegion))
				.Where(c => !riskModelService.EvaluateCell(transport, c, TransportRiskRole(transport), FransRiskTolerance.Cautious).IsCritical)
				.OrderBy(c => (c - passenger.Location).LengthSquared)
				.ThenBy(c => c.X).ThenBy(c => c.Y)
				.Take(candidateLimit))
			{
				if (landingCraft &&
					(!TryFindPath(transport, transportMobile, transportMobile.ToCell, cell, out _) ||
					 !TryFindPath(transport, transportMobile, cell, mission.PickupTransportCell, out _)))
					continue;

				foreach (var adjacent in AdjacentCells(cell).Where(c => world.Map.Contains(c) &&
					(!landingCraft || transportTopology?.IsShorePair(c, cell) == true) &&
					passengerMobile.CanEnterCell(c, check: BlockedByActor.Immovable) && passengerMobile.CanStayInCell(c) &&
					!riskModelService.EvaluateCell(passenger, c, FransRiskRole.Capturer, FransRiskTolerance.Cautious).IsCritical &&
					(!landingCraft || HasPassengerPath(passenger, passengerMobile, passengerMobile.ToCell, c))))
				{
					passengerCell = adjacent;
					transportCell = cell;
					return true;
				}
			}
			return false;
		}

		void QueueExtractionPickupMoves(IBot bot, TransportMission mission)
		{
			if (mission.Passenger != null && mission.Passenger.IsInWorld && !mission.Passenger.IsDead)
				QueueGroundRiskAwareMove(mission.Passenger, mission.ExtractionPassengerCell, FransRiskRole.Capturer, FransRiskTolerance.Cautious);
			if (mission.Transport != null && mission.Transport.IsInWorld && !mission.Transport.IsDead)
			{
				if (IsAirTransport(mission.Transport) && Info.EnableAirTransportRiskRouting)
				{
					if (!StartAirMove(bot, mission, mission.ExtractionTransportCell, "reusable extraction pickup"))
						QueueStopOrder(bot, mission.Transport);
				}
				else
					QueueTransportMove(bot, mission.Transport, mission.ExtractionTransportCell);
			}
		}

		void ManageExtractionPickup(IBot bot, TransportMission mission)
		{
			if (!ValidateAssignedTransport(mission) || mission.Passenger == null || mission.Passenger.Disposed || mission.Passenger.IsDead)
			{
				ReleaseTransport(mission);
				if (mission.Passenger != null) missions.Remove(mission.Passenger);
				return;
			}
			if (Info.GroundTransportTypes.Contains(mission.Transport.Info.Name))
				ApplyCaptureEscortHoldFire(mission);
			if (IsPassengerLoaded(mission))
			{
				mission.BoardingOrderIssued = false;
				mission.State = MissionState.ExtractReturn;
				mission.StartedTick = world.WorldTick;
				ResetTransportMoveState(mission);
				if (!IsLandingCraftLegStillSafe(mission, mission.PickupTransportCell, out var returnFailure))
				{
					BeginRetreat(bot, mission, returnFailure);
					return;
				}
				if (IsAirTransport(mission.Transport) && Info.EnableAirTransportRiskRouting)
				{
					if (!StartAirMove(bot, mission, mission.PickupTransportCell, "reusable extraction return"))
						QueueStopOrder(bot, mission.Transport);
				}
				else
					QueueTransportMove(bot, mission.Transport, mission.PickupTransportCell);
				return;
			}
			if (!IsLandingCraftLegStillSafe(mission, mission.ExtractionTransportCell, out var landingCraftFailure))
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world,
						"{0}: reusable SpecOps LST extraction pickup releases {1} for {2}: {3}.",
						player, mission.Transport, mission.Passenger, landingCraftFailure);
				((IFransCaptureTransportService)this).CancelCaptureTransport(bot, mission.Passenger);
				return;
			}

			var passenger = mission.Passenger;
			var passengerTrait = passenger.TraitOrDefault<Passenger>();
			if (passengerTrait == null || !passenger.IsInWorld)
				return;

			if (mission.BoardingOrderIssued || passengerTrait.ReservedCargo != null)
			{
				if (passengerTrait.ReservedCargo != null || !passenger.IsIdle || world.WorldTick < mission.NextBoardingRetryTick)
					return;
				mission.BoardingOrderIssued = false;
			}

			var passengerAtPickup = (passenger.Location - mission.ExtractionPassengerCell).LengthSquared <= Info.PickupArrivalRadius * Info.PickupArrivalRadius;
			var transportAtPickup = (mission.Transport.Location - mission.ExtractionTransportCell).LengthSquared <= Info.PickupArrivalRadius * Info.PickupArrivalRadius;
			if (!passengerAtPickup && passenger.IsIdle)
				QueueGroundRiskAwareMove(passenger, mission.ExtractionPassengerCell, FransRiskRole.Capturer, FransRiskTolerance.Cautious);
			if (!transportAtPickup)
			{
				if (IsAirTransport(mission.Transport) && Info.EnableAirTransportRiskRouting)
					ManageAirMove(bot, mission, mission.ExtractionTransportCell, "reusable extraction pickup", loaded: false);
				else
					ManageNonAirMove(bot, mission, mission.ExtractionTransportCell);
			}
			if (!passengerAtPickup || !transportAtPickup || !passenger.IsIdle || world.WorldTick < mission.NextBoardingRetryTick)
				return;
			var cargo = mission.Transport.TraitOrDefault<Cargo>();
			if (cargo == null || cargo.IsTraitDisabled || !cargo.Info.Types.Contains(passengerTrait.Info.CargoType) || !cargo.HasSpace(passengerTrait.Info.Weight))
				return;
			mission.BoardingOrderIssued = true;
			mission.NextBoardingRetryTick = world.WorldTick + Info.BoardingRetryInterval;
			bot.QueueOrder(new Order("EnterTransport", passenger, Target.FromActor(mission.Transport), false));
		}

		void ManageExtractionReturn(IBot bot, TransportMission mission)
		{
			if (!ValidateAssignedTransport(mission))
			{
				if (mission.Passenger != null) missions.Remove(mission.Passenger);
				return;
			}
			if (!IsPassengerLoaded(mission))
				return;
			if (!IsLandingCraftLegStillSafe(mission, mission.PickupTransportCell, out var landingCraftFailure))
			{
				BeginRetreat(bot, mission, landingCraftFailure);
				return;
			}
			var distanceSquared = (mission.Transport.Location - mission.PickupTransportCell).LengthSquared;
			if (distanceSquared > Info.DropArrivalRadius * Info.DropArrivalRadius)
			{
				if (IsAirTransport(mission.Transport) && Info.EnableAirTransportRiskRouting)
					ManageAirMove(bot, mission, mission.PickupTransportCell, "reusable extraction return", loaded: true);
				else
					ManageNonAirMove(bot, mission, mission.PickupTransportCell);
				return;
			}
			var groundTransport = Info.GroundTransportTypes.Contains(mission.Transport.Info.Name);
			if (groundTransport)
				ApplyCaptureEscortHoldFire(mission);

			if (WaitForSynchronizedIdleBeforeUnload(bot, mission, issueStop: groundTransport))
				return;

			var cargo = mission.Transport.TraitOrDefault<Cargo>();
			if (cargo == null || !cargo.CanUnload())
				return;
			mission.State = MissionState.ExtractDrop;
			mission.StartedTick = world.WorldTick;
			mission.NextUnloadRetryTick = world.WorldTick + Info.UnloadRetryInterval;
			bot.QueueOrder(new Order("Unload", mission.Transport, false));
		}

		void ManageExtractionDrop(IBot bot, TransportMission mission)
		{
			var passenger = mission.Passenger;
			var transport = mission.Transport;
			if (passenger == null || passenger.Disposed || passenger.IsDead || transport == null || transport.Disposed || transport.IsDead)
			{
				ReleaseTransport(mission);
				if (passenger != null) missions.Remove(passenger);
				return;
			}
			var passengerTrait = passenger.TraitOrDefault<Passenger>();
			if (passenger.IsInWorld && passengerTrait?.Transport == null)
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world, "{0}: reusable SpecOps extraction completed: {1} returned with {2} and is available for another mission.", player, passenger, transport);
				ReleaseTransport(mission);
				missions.Remove(passenger);
				return;
			}
			var cargo = transport.TraitOrDefault<Cargo>();
			if (cargo != null && world.WorldTick >= mission.NextUnloadRetryTick && cargo.CanUnload())
			{
				if (Info.GroundTransportTypes.Contains(transport.Info.Name))
					ApplyCaptureEscortHoldFire(mission);
				if (!transport.IsIdle)
					return;
				mission.NextUnloadRetryTick = world.WorldTick + Info.UnloadRetryInterval;
				bot.QueueOrder(new Order("Unload", transport, false));
			}
		}

		void ManageEscort(IBot bot, TransportMission mission)
		{
			var transport = mission.Transport;
			if (transport == null || transport.Disposed || !transport.IsInWorld || transport.IsDead)
			{
				ReleaseTransport(mission);
				missions.Remove(mission.Passenger);
				return;
			}

			if (mission.Target != null && !mission.Target.Disposed && mission.Target.IsInWorld && !mission.Target.IsDead && mission.Target.Owner == player)
			{
				BeginReturnHome(bot, mission, "capture confirmed complete");
				return;
			}

			if (mission.Target == null || mission.Target.Disposed || !mission.Target.IsInWorld || mission.Target.IsDead || !IsValidCaptureTarget(mission.Target))
			{
				BeginReturnHome(bot, mission, "capture target was lost");
				return;
			}

			if (mission.Passenger == null || mission.Passenger.Disposed || mission.Passenger.IsDead)
			{
				BeginReturnHome(bot, mission, "engineer was lost before capture completed");
				return;
			}

			if (!mission.Passenger.IsInWorld)
			{
				if (mission.PassengerMissingSinceTick < 0)
					mission.PassengerMissingSinceTick = world.WorldTick;
				if (world.WorldTick - mission.PassengerMissingSinceTick >= Info.CaptureCompletionGraceTicks)
					BeginReturnHome(bot, mission, "engineer left the world but capture was not confirmed");
				return;
			}

			mission.PassengerMissingSinceTick = -1;
			ApplyCaptureEscortHoldFire(mission);

			if (mission.EscortThreat != null)
			{
				if (!IsActiveThreatAgainstEngineer(mission.EscortThreat, mission.Passenger) ||
					(mission.EscortThreat.Location - mission.Passenger.Location).LengthSquared >
						Info.CaptureEscortThreatRadius * Info.CaptureEscortThreatRadius)
				{
					QueueStopOrder(bot, transport);
					mission.EscortThreat = null;
					ApplyCaptureEscortHoldFire(mission);
				}
				else
					return;
			}

			if (transport.IsIdle)
				TryEngageCaptureEscortThreat(bot, mission);
		}

		void ApplyCaptureEscortHoldFire(TransportMission mission)
		{
			var transport = mission.Transport;
			if (transport == null || transport.Disposed || !transport.IsInWorld || transport.IsDead)
				return;

			var autoTarget = transport.TraitOrDefault<AutoTarget>();
			if (autoTarget == null)
				return;

			if (!mission.EscortHoldFireApplied)
			{
				mission.OriginalTransportStance = autoTarget.Stance;
				mission.EscortHoldFireApplied = true;
				QueueSetUnitStanceOrder(null, transport, UnitStance.HoldFire);
			}
		}

		void RestoreCaptureEscortStance(TransportMission mission)
		{
			if (mission == null || !mission.EscortHoldFireApplied)
				return;

			var transport = mission.Transport;
			if (transport != null && !transport.Disposed && transport.IsInWorld && !transport.IsDead)
			{
				var autoTarget = transport.TraitOrDefault<AutoTarget>();
				if (autoTarget != null && mission.OriginalTransportStance.HasValue)
					QueueSetUnitStanceOrder(null, transport, mission.OriginalTransportStance.Value);
			}

			mission.EscortThreat = null;
			mission.EscortHoldFireApplied = false;
			mission.OriginalTransportStance = null;
		}

		bool IsActiveThreatAgainstEngineer(Actor threat, Actor engineer)
		{
			if (threat == null || engineer == null || threat.Disposed || engineer.Disposed || !threat.IsInWorld || threat.IsDead ||
				!engineer.IsInWorld || engineer.IsDead || threat.Owner == null ||
				player.RelationshipWith(threat.Owner) != PlayerRelationship.Enemy || !threat.CanBeViewedByPlayer(player))
				return false;

			if (SquadManagerBotModuleCA.DisguiseFools(threat, player.PlayerActor))
				return false;

			foreach (var attackFollow in threat.TraitsImplementing<AttackFollow>())
			{
				if (attackFollow.RequestedTarget.Type == TargetType.Actor && attackFollow.RequestedTarget.Actor == engineer)
					return true;
				if (attackFollow.OpportunityTarget.Type == TargetType.Actor && attackFollow.OpportunityTarget.Actor == engineer)
					return true;
			}

			var activity = threat.CurrentActivity;
			return activity != null && activity.GetTargets(threat)
				.Any(t => t.Type == TargetType.Actor && t.Actor == engineer);
		}

		void TryEngageCaptureEscortThreat(IBot bot, TransportMission mission)
		{
			var transport = mission.Transport;
			var passenger = mission.Passenger;
			if (transport == null || passenger == null || transport.Disposed || passenger.Disposed || !transport.IsInWorld || transport.IsDead ||
				!passenger.IsInWorld || passenger.IsDead)
				return;

			var threat = world.FindActorsInCircle(passenger.CenterPosition, WDist.FromCells(Info.CaptureEscortThreatRadius))
				.Where(a => a != null && !a.Disposed && a.IsInWorld && !a.IsDead && a != mission.Target &&
					a.Owner != null && player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy &&
					a.CanBeViewedByPlayer(player) && !a.Info.HasTraitInfo<BuildingInfo>() &&
					!SquadManagerBotModuleCA.DisguiseFools(a, player.PlayerActor) &&
					a.TraitOrDefault<Mobile>() != null && a.Info.HasTraitInfo<AttackBaseInfo>() &&
					IsActiveThreatAgainstEngineer(a, passenger))
				.OrderBy(a => (a.Location - passenger.Location).LengthSquared)
				.ThenBy(a => a.ActorID)
				.FirstOrDefault();

			if (threat == null)
				return;

			mission.EscortThreat = threat;
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world,
					"{0}: capture APC {1} remains silent until {2} targets engineer {3}; now engaging only that threat while capture target {4} remains protected from APC fire.",
					player, transport, threat, passenger, mission.Target);
			bot.QueueOrder(new Order("Attack", transport, Target.FromActor(threat), false));
		}

		void BeginReturnHome(IBot bot, TransportMission mission, string reason)
		{
			var transport = mission.Transport;
			if (transport == null || transport.Disposed || !transport.IsInWorld || transport.IsDead)
			{
				ReleaseTransport(mission);
				missions.Remove(mission.Passenger);
				return;
			}

			mission.State = MissionState.Return;
			mission.StartedTick = world.WorldTick;
			ResetTransportMoveState(mission);
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world, "{0}: capture APC {1} is returning home to {2} because {3}.",
					player, transport, mission.PickupTransportCell, reason);
			QueueTransportMove(bot, transport, mission.PickupTransportCell);
		}

		void ManageReturnHome(IBot bot, TransportMission mission)
		{
			var transport = mission.Transport;
			if (transport == null || transport.Disposed || !transport.IsInWorld || transport.IsDead)
			{
				ReleaseTransport(mission);
				missions.Remove(mission.Passenger);
				return;
			}

			var distanceSquared = (transport.Location - mission.PickupTransportCell).LengthSquared;
			if (distanceSquared <= Info.PickupArrivalRadius * Info.PickupArrivalRadius)
			{
				QueueStopOrder(bot, transport);
				ReleaseTransport(mission);
				missions.Remove(mission.Passenger);
				return;
			}

			ManageNonAirMove(bot, mission, mission.PickupTransportCell);
		}

		void ResetTransportMoveState(TransportMission mission)
		{
			mission.AirWaypoints.Clear();
			mission.AirWaypointIndex = 0;
			mission.AirDestination = default;
			mission.NextAirRiskCheckTick = world.WorldTick;
			mission.LastAirRiskRevision = -1;
			mission.NextNavalRiskCheckTick = world.WorldTick + Math.Max(250, Info.TransportStallReplanTicks);
			mission.LastNavalRiskRevision = riskModelService?.RiskRevision ?? -1;
			// A new LST leg must prove its own destination even when global loss/risk
			// revisions were already consumed by the preceding leg.
			mission.LandingCraftLegValidationPending = true;
			mission.RetreatDropCell = null;
			if (mission.Transport != null)
			{
				mission.LastTransportProgressCell = mission.Transport.Location;
				mission.LastTransportProgressTick = world.WorldTick;
			}
		}

		bool IsLandingCraftLegStillSafe(TransportMission mission, CPos destination, out string failureReason)
		{
			failureReason = null;
			var transport = mission?.Transport;
			if (transport == null || !Info.LandingCraftTypes.Contains(transport.Info.Name))
				return true;

			var mobile = transport.TraitOrDefault<Mobile>();
			if (mobile == null || mobile.IsTraitDisabled || mobile.IsTraitPaused)
			{
				failureReason = "LST mobility is unavailable for the remaining naval transport leg";
				return false;
			}

			var initialLegValidation = mission.LandingCraftLegValidationPending;
			var lossRevision = generalService?.TransportLossExclusionRevision ?? -1;
			if (initialLegValidation || mission.LastTransportLossExclusionRevision != lossRevision)
			{
				mission.LastTransportLossExclusionRevision = lossRevision;
				if (!IsLandingCraftRouteLossSafe(transport, mobile, mobile.ToCell, destination))
				{
					failureReason = "new LST-loss SECURE blocks the remaining naval transport leg";
					return false;
				}
			}

			if (!initialLegValidation && world.WorldTick < mission.NextNavalRiskCheckTick)
				return true;

			mission.NextNavalRiskCheckTick = world.WorldTick + Math.Max(250, Info.TransportStallReplanTicks);
			if (!initialLegValidation && riskModelService.RiskRevision == mission.LastNavalRiskRevision)
				return true;

			mission.LastNavalRiskRevision = riskModelService.RiskRevision;
			var immediateRisk = riskModelService.EvaluateImmediateRisk(transport, transport.Location,
				FransRiskRole.NavalTransport, FransRiskTolerance.Cautious);
			var destinationRisk = riskModelService.EvaluateCell(transport, destination,
				FransRiskRole.NavalTransport, FransRiskTolerance.Cautious);
			if (immediateRisk.IsCritical || destinationRisk.IsCritical)
			{
				failureReason = "newly CRITICAL fair-intel pressure reached the LST or its destination endpoint";
				return false;
			}

			mission.LandingCraftLegValidationPending = false;
			return true;
		}

		bool TransportMadeProgress(TransportMission mission)
		{
			var transport = mission.Transport;
			if (transport == null)
				return false;
			if (transport.Location == mission.LastTransportProgressCell)
				return false;
			mission.LastTransportProgressCell = transport.Location;
			mission.LastTransportProgressTick = world.WorldTick;
			return true;
		}

		bool IsTransportStalled(TransportMission mission)
		{
			TransportMadeProgress(mission);
			return world.WorldTick - mission.LastTransportProgressTick >= Info.TransportStallReplanTicks;
		}

		void ManageNonAirMove(IBot bot, TransportMission mission, CPos destination)
		{
			var transport = mission.Transport;
			if (transport == null || transport.Disposed || !transport.IsInWorld || transport.IsDead)
				return;

			if (!IsTransportStalled(mission))
				return;

			QueueTransportMove(bot, transport, destination);
			mission.LastTransportProgressCell = transport.Location;
			mission.LastTransportProgressTick = world.WorldTick;
		}

		void RequestBestTransport(IBot bot, TransportMission mission, bool landPathAvailable)
		{
			if (mission.NoProduction) // CAMEO-LOCAL: ENGDROP - a Trigger A run never builds a craft, whichever path asks
				return;

			if (playerResources == null ||
				playerResources.GetCashAndResources() < Info.MinimumCashForTransportProduction ||
				world.WorldTick < mission.NextProductionRequestTick)
				return;

			var unitBuilder = requestUnitProduction?.FirstEnabledTraitOrDefault();
			if (unitBuilder == null)
				return;

			ILookup<string, ProductionQueue> byCategory = null;
			var handoffMiss = default(HandoffMiss);
			foreach (var type in PreferredTransportTypesFor(mission))
			{
				if (mission.FailedTransportTypes.Contains(type) ||
					!CanRequestTransportType(type, mission.Passenger, mission.Target, landPathAvailable, ref handoffMiss, ref byCategory))
					continue;

				if (unitBuilder is UnitBuilderBotModuleCA owner && owner.NeedsTransportIntent(type) &&
					!FitsParty(mission, world.Map.Rules.Actors[type].TraitInfoOrDefault<CargoInfo>()))
					continue;

				if (Info.LandingCraftTypes.Contains(type) &&
					!HasLossSafeLandingCraftProductionCorridor(mission.Passenger, mission.Target))
				{
					mission.NextProductionRequestTick = world.WorldTick + Info.ProductionRequestCooldown;
					var lossBlockRevision = generalService?.TransportLossExclusionRevision ?? -1;
					if (mission.LastProductionLossBlockRevision != lossBlockRevision)
					{
						mission.LastProductionLossBlockRevision = lossBlockRevision;
#if CAMEO_DEV_LOGGING
						if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
							FransBotLog.BotDebug(world,
								"{0}: capture/SpecOps transport does not request a fresh {1} for {2} -> {3}; every fair-known common shoreline corridor currently intersects an active LST-loss SECURE exclusion. Air/ground alternatives may still be considered, and LST demand retries automatically when the incident revision changes.",
								player, type, mission.Passenger, mission.Target);
					}
					continue;
				}

				if (Info.LandingCraftTypes.Contains(type) &&
					IsLandingCraftProductionSuppressed(type, mission.Passenger, mission.Target, out var structuralLandingFailure))
				{
					if (structuralLandingFailure)
						mission.FailedTransportTypes.Add(type);
					if (mission.RequestedTransportType != type)
#if CAMEO_DEV_LOGGING
						if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
							FransBotLog.BotDebug(world,
								structuralLandingFailure
									? "{0}: capture/SpecOps rejects fresh {1} production for {2} -> {3}; no common fair-known naval region connects the passenger and target shore networks. This mission will not manufacture replacement LSTs."
									: "{0}: capture/SpecOps suppresses fresh {1} production for {2} -> {3}; every common naval region is still covered by the shared negative LST route proof. Existing craft may be retried only after the bounded proof cooldown/topology change.",
								player, type, mission.Passenger, mission.Target);
					mission.RequestedTransportType = type;
					mission.NextProductionRequestTick = world.WorldTick + Info.ProductionRequestCooldown;
					continue;
				}

				var pendingProduction = CountPendingProduction(bot, unitBuilder, type);
				if (Info.GroundTransportTypes.Contains(type))
				{
					if (IsGroundTransportProductionSuppressed(type, mission.Passenger, mission.Target))
					{
						if (mission.RequestedTransportType != type)
#if CAMEO_DEV_LOGGING
							if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
								FransBotLog.BotDebug(world,
									"{0}: capture/SpecOps ground transport does not request another {1} for {2} -> {3}; an equivalent same-landmass {1} already proved this endpoint route impossible and the shared negative proof is still valid. Another transport type may be tried without flooding the Vehicle queue.",
									player, type, mission.Passenger, mission.Target);
						mission.RequestedTransportType = type;
						mission.NextProductionRequestTick = world.WorldTick + Info.ProductionRequestCooldown;
						continue;
					}

					var physicalGround = CountLiveOwnedTransportType(type);
					var totalGround = physicalGround + pendingProduction;
					totalGround = HandoffCraftPool(type, totalGround, pendingProduction, Info.MaximumGroundTransportsPerType, mission);
					if (totalGround >= Info.MaximumGroundTransportsPerType)
					{
						if (mission.RequestedTransportType != type)
#if CAMEO_DEV_LOGGING
							if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
								FransBotLog.BotDebug(world,
									"{0}: capture/SpecOps ground transport demand holds at physical+pending {1} pool {2}/{3} for {4} -> {5}; no additional identical vehicle is produced. Existing craft must become available or another transport type must serve the mission.",
									player, type, totalGround, Info.MaximumGroundTransportsPerType, mission.Passenger, mission.Target);
						mission.RequestedTransportType = type;
						mission.NextProductionRequestTick = world.WorldTick + Info.ProductionRequestCooldown;
						continue;
					}
				}

				if (Info.AirTransportTypes.Contains(type))
				{
					var physical = CountLiveOwnedTransportType(type);
					var totalAirTransports = physical + pendingProduction;
					var cap = mission.ReusableRoundTrip
						? Math.Min(Info.MaximumAirTransports, Info.MaximumReusableSpecOpsAirTransports)
						: Info.MaximumAirTransports;
					totalAirTransports = HandoffCraftPool(type, totalAirTransports, pendingProduction, cap, mission);
					if (totalAirTransports >= cap)
					{
						if (mission.RequestedTransportType != type)
#if CAMEO_DEV_LOGGING
							if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
								FransBotLog.BotDebug(world, mission.ReusableRoundTrip
									? "{0}: reusable SpecOps transport demand holds at shared physical+pending {1} pool {2}/{3} for {4} -> {5}; existing craft must succeed, fail the route proof, or free up. No additional identical transport is produced."
									: "{0}: capture transport demand holds at shared physical+pending {1} pool {2}/{3} for {4} -> {5}; capture waits for an existing craft instead of producing another TRAN.",
									player, type, totalAirTransports, cap, mission.Passenger, mission.Target);
						mission.RequestedTransportType = type;
						mission.NextProductionRequestTick = world.WorldTick + Info.ProductionRequestCooldown;
						return;
					}
				}

				if (Info.LandingCraftTypes.Contains(type))
				{
					var landingCraftService = (IFransCaptureTransportService)this;
					var totalLandingCraft = landingCraftService.CountLandingCraftPool(bot);
					var nonStrategicCap = landingCraftService.MaximumNonStrategicLandingCraftPool;
					if (totalLandingCraft >= nonStrategicCap)
					{
						if (mission.RequestedTransportType != type)
#if CAMEO_DEV_LOGGING
							if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
								FransBotLog.BotDebug(world,
									"{0}: capture/SpecOps LST production holds at non-strategic pool {1}/{2} (global hard cap {3}) for {4} -> {5}. The final pool slot is reserved for PIONEER regional sea-expansion supply; existing craft remain reusable by capture when strategically free.",
									player, totalLandingCraft, nonStrategicCap, LandingCraftPoolCap(), mission.Passenger, mission.Target);
						mission.RequestedTransportType = type;
						mission.NextProductionRequestTick = world.WorldTick + Info.ProductionRequestCooldown;
						return;
					}
				}

				// Pending production is authoritative, and every transport domain now has an explicit
				// physical+pending fleet bound so busy or route-incompatible craft cannot trigger
				// unbounded duplicate production.
				if (pendingProduction > 0)
				{
					mission.RequestedTransportType = type;
					mission.NextProductionRequestTick = world.WorldTick + Info.ProductionRequestCooldown;
					return;
				}

				if (Info.LandingCraftTypes.Contains(type) &&
					amphibiousExpansionService?.HasStrategicLandingCraftProductionDemand == true)
				{
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
						FransBotLog.BotDebug(world,
							"{0}: capture/SpecOps transport yields ALL new LST assignment/production to the strategic MCV sea expansion. Passenger {1} waits for another transport type or until the MCV claim closes.",
							player, mission.Passenger);
					continue;
				}

				if (unitBuilder is UnitBuilderBotModuleCA builder && builder.NeedsTransportIntent(type))
					RequestMissionHull(builder, type, mission);
				else
					unitBuilder.RequestUnitProduction(bot, type);
				mission.LastProductionRequestTick = world.WorldTick;
				mission.RequestedTransportType = type;
				mission.NextProductionRequestTick = world.WorldTick + Info.ProductionRequestCooldown;

#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world, mission.ReusableRoundTrip
						? "{0}: reusable SpecOps transport requested {1} for specialist {2} targeting {3}."
						: "{0}: capture transport requested {1} for engineer {2} targeting {3}.",
						player, type, mission.Passenger, mission.Target);
				return;
			}
		}

		static bool FitsParty(TransportMission mission, CargoInfo cargo)
		{
			if (cargo == null)
				return false;

			var left = cargo.MaxWeight;
			bool Fits(Actor unit)
			{
				var info = unit.Info.TraitInfoOrDefault<PassengerInfo>();
				if (info == null || !cargo.Types.Contains(info.CargoType) || info.Weight > left)
					return false;
				left -= info.Weight;
				return true;
			}

			if (!mission.IsRunMission)
				return Fits(mission.Passenger);

			foreach (var leg in mission.RunLegs)
				if (!Fits(leg.Passenger))
					return false;
			return true;
		}
		void RequestMissionHull(UnitBuilderBotModuleCA builder, string type, TransportMission mission)
		{
			var requested = world.WorldTick;
			var run = mission.IsRunMission;
			bool LiveLeg(Actor passenger, Actor target) =>
				IsValidPassenger(passenger) && passenger.IsInWorld && IsValidCaptureTarget(target) &&
				IsMissionCompatibleTransportRequest(passenger, target) && !IsWaitingTransportPairCoolingDown(passenger, target);

			bool Live()
			{
				if (IsTraitDisabled || mission.NoProduction || mission.AbortRequested || mission.Transport != null ||
					mission.State != MissionState.Waiting || mission.RequestedTransportType != type ||
					mission.LastProductionRequestTick != requested || mission.FailedTransportTypes.Contains(type) ||
					world.WorldTick - requested >= Math.Max(1, Info.ProductionRequestCooldown) ||
					(Info.LandingCraftTypes.Contains(type) && amphibiousExpansionService?.HasStrategicLandingCraftProductionDemand == true))
					return false;

				// queueProduction approves supply for the next run even though the
				// unsuccessful pickup did not register a mission. Never hold its leases.
				if (run)
					return mission.RunLegs != null && mission.RunLegs.Count > 0 &&
						mission.RunLegs.All(l => !missions.ContainsKey(l.Passenger) && LiveLeg(l.Passenger, l.Target));

				return missions.TryGetValue(mission.Passenger, out var current) && current == mission &&
					LiveLeg(mission.Passenger, mission.Target);
			}

			builder.RequestEmptyHull(type, Live, () => HasHullSupply(builder, mission));
		}

		bool HasHullSupply(UnitBuilderBotModuleCA builder, TransportMission mission)
		{
			var miss = default(HandoffMiss);
			ILookup<string, Actor> hullsByType = null;
			foreach (var candidate in PreferredTransportTypesFor(mission))
			{
				if (!IsConfiguredTransportType(candidate) || mission.FailedTransportTypes.Contains(candidate) ||
					!world.Map.Rules.Actors.TryGetValue(candidate, out var info) ||
					(Info.GroundTransportTypes.Contains(candidate) && !mission.LandPathAvailable) ||
					(Info.LandingCraftTypes.Contains(candidate) && amphibiousExpansionService?.HasStrategicLandingCraftProductionDemand == true))
					continue;

				var cargo = info.TraitInfoOrDefault<CargoInfo>();
				if (!FitsParty(mission, cargo))
					continue;

				// A queued preloaded raid is never empty supply. A discharged hull
				// is reusable only when available without a known route veto.
				if (cargo.InitialUnits.Length == 0 && candidate != mission.RequestedTransportType && builder.HullPending(candidate) &&
					!IsGroundTransportProductionSuppressed(candidate, mission.Passenger, mission.Target) &&
					(!Info.LandingCraftTypes.Contains(candidate) ||
						(!IsLandingCraftProductionSuppressed(candidate, mission.Passenger, mission.Target, out _) &&
							HasLossSafeLandingCraftProductionCorridor(mission.Passenger, mission.Target))))
					return true;

				foreach (var craft in FindAvailableTransports(candidate, ref hullsByType))
				{
					if (!IsCheaplyCompatibleTransport(craft, mission.Passenger, mission.Target, mission.LandPathAvailable, ref miss))
						continue;

					// The commander just tried existing craft. A current negative proof
					// is not supply. Leave a new or moved candidate to its next ordinary
					// assignment pass rather than computing a second plan in production.
					if (Info.GroundTransportTypes.Contains(candidate) &&
						TryGetGroundTransportTopologyKey(mission.Passenger, mission.Target, craft, out _, out var groundImpossible) && groundImpossible)
						continue;
					if (Info.LandingCraftTypes.Contains(candidate) &&
						TryGetLandingCraftTopologyKey(mission.Passenger, mission.Target, craft, out _, out var seaImpossible) && seaImpossible)
						continue;
					if (mission.PlanCache.TryGetValue(craft.ActorID, out var cached) &&
						CachedPlanGeometryStillMatches(cached, mission.Passenger, mission.Target, craft))
					{
						if (cached.Success)
						{
							if (!ConstraintsAllow(mission, craft, cached.Plan))
								continue;
						}
						else if (world.WorldTick - cached.TestedTick < Info.TransportPlanFailureRetryCooldown)
							continue;
					}

					return true;
				}
			}

			return false;
		}

		bool HasLossSafeLandingCraftProductionCorridor(Actor passenger, Actor target)
		{
			if (passenger == null || target == null)
				return true;

			// without a transport topology no LST corridor can ever be proven — treat that as
			// no safe corridor instead of producing craft that can never be planned.
			// S3a: the loss memory (generalService) is optional, like at every other read: no loss memory = corridors allowed.
			if (transportTopology == null)
				return false;

			if (!transportTopology.TryGetGroundLandmassId(passenger.Location, out var sourceLandmass) ||
				!transportTopology.TryGetGroundLandmassId(target.Location, out var targetLandmass))
				return true;

			var source = transportTopology.ShoreAccessOf(sourceLandmass)
				.OrderBy(s => (s.GroundCell - passenger.Location).LengthSquared)
				.ThenBy(s => s.NavalCell.X).ThenBy(s => s.NavalCell.Y).Take(8).ToArray();
			var destination = transportTopology.ShoreAccessOf(targetLandmass)
				.OrderBy(s => (s.GroundCell - target.Location).LengthSquared)
				.ThenBy(s => s.NavalCell.X).ThenBy(s => s.NavalCell.Y).Take(8).ToArray();
			var foundCommonNavalRegion = false;
			foreach (var pickup in source)
				foreach (var drop in destination)
				{
					if (pickup.NavalRegionId != drop.NavalRegionId)
						continue;
					foundCommonNavalRegion = true;
					if (generalService?.IsTransportLossCorridorAllowed(pickup.NavalCell, drop.NavalCell) ?? true)
						return true;
				}

			// Preserve pre-existing behavior when static topology itself is unresolved; the physical
			// transport planner remains authoritative once a craft exists. Only a positively known
			// common naval corridor that is blocked by loss memory suppresses production here.
			return !foundCommonNavalRegion;
		}

		bool IsLandingCraftProductionSuppressed(string type, Actor passenger, Actor target, out bool structuralFailure)
		{
			structuralFailure = false;
			if (!Info.LandingCraftTypes.Contains(type) || passenger == null || target == null)
				return false;

			// no strategic map = no LST route proofs at all, so producing one is never useful here.
			if (transportTopology == null)
				return true;

			if (!transportTopology.TryGetGroundLandmassId(passenger.Location, out var sourceLandmass) ||
				!transportTopology.TryGetGroundLandmassId(target.Location, out var targetLandmass))
				return false;

			var terrainVersion = transportTopology.Generation;
			if (sharedLandingCraftTopologyVersion != terrainVersion)
			{
				sharedLandingCraftTopologyVersion = terrainVersion;
				sharedLandingCraftTopologyFailures.Clear();
				sharedLandingCraftFailureUntil.Clear();
			}

			var sourceRegions = transportTopology.ShoreAccessOf(sourceLandmass)
				.Select(s => s.NavalRegionId).Distinct().ToHashSet();
			var commonRegions = transportTopology.ShoreAccessOf(targetLandmass)
				.Select(s => s.NavalRegionId).Distinct().Where(sourceRegions.Contains).OrderBy(x => x).ToArray();
			if (commonRegions.Length == 0)
			{
				structuralFailure = true;
				return true;
			}

			var anyOpenRegion = false;
			foreach (var navalRegion in commonRegions)
			{
				var key = new SharedLandingCraftFailureKey(type, passenger.ActorID, target.ActorID,
					sourceLandmass, targetLandmass, navalRegion, terrainVersion);
				if (sharedLandingCraftTopologyFailures.Contains(key))
					continue;
				if (sharedLandingCraftFailureUntil.TryGetValue(key, out var until))
				{
					if (world.WorldTick < until)
						continue;
					sharedLandingCraftFailureUntil.Remove(key);
				}
				anyOpenRegion = true;
				break;
			}

			return !anyOpenRegion;
		}

		int CountPendingProduction(IBot bot, IBotRequestUnitProduction unitBuilder, string type)
		{
			// This helper counts only pending/requested production. RequestBestTransport combines it
			// with authoritative physical counts for transport domains that have a hard production cap.
			var requested = unitBuilder.RequestedProductionCount(bot, type);
			if (!world.Map.Rules.Actors.TryGetValue(type, out var info))
				return requested;

			var buildable = info.TraitInfoOrDefault<BuildableInfo>();
			if (buildable == null)
				return requested;

			var queues = captureScope.IsOpen
				? (captureScope.QueuesByCategory ??= AIUtils.FindQueuesByCategory(player))
				: AIUtils.FindQueuesByCategory(player);
			var queued = buildable.Queue
				.Distinct()
				.SelectMany(category => queues[category])
				.Where(q => q.Enabled)
				.Sum(q => q.AllQueued().Count(item => item.Item == type));

			return requested + queued;
		}

		bool CanRequestTransportType(string type, Actor passenger, Actor target, bool landPathAvailable, ref HandoffMiss handoffMiss,
			ref ILookup<string, ProductionQueue> byCategory)
		{
			if (!IsConfiguredTransportType(type) ||
				!world.Map.Rules.Actors.TryGetValue(type, out var info))
				return false;

			var cargoInfo = info.TraitInfoOrDefault<CargoInfo>();
			var passengerInfo = passenger.Info.TraitInfoOrDefault<PassengerInfo>();
			var buildable = info.TraitInfoOrDefault<BuildableInfo>();
			if (cargoInfo == null || passengerInfo == null || buildable == null ||
				!cargoInfo.Types.Contains(passengerInfo.CargoType) ||
				cargoInfo.MaxWeight < passengerInfo.Weight)
				return false;

			// APC only makes sense when a land route exists. TRAN is geography-independent.
			// LST production is only requested when both endpoints have a known native-passable handoff.
			if (Info.GroundTransportTypes.Contains(type) && !landPathAvailable)
				return false;

			if (Info.LandingCraftTypes.Contains(type) &&
				(!HandoffAvailable(passenger.Location, Info.LandingCraftPickupSearchRadius, ref handoffMiss) ||
				 !HandoffAvailable(target.Location, Info.LandingCraftDropSearchRadius, ref handoffMiss)))
				return false;

			if (captureScope.IsOpen)
				return CaptureScopeCanBuild(buildable, type, ref byCategory);

			// Cache only queue membership during this synchronous type walk. Re-evaluate the live item filter.
			var queues = byCategory ??= AIUtils.FindQueuesByCategory(player);
			return buildable.Queue
				.Distinct()
				.SelectMany(category => queues[category])
				.Any(q => q.Enabled && q.Actor.IsInWorld && !q.Actor.IsDead &&
					q.BuildableItems().Any(item => item.Name == type));
		}

		// ENGINEER-TRANSPORT-COST-01: the queue list and the buildable item names per queue category are built once per capture-run request.
		// Same test as the lines above: an enabled queue on a live actor whose buildable items contain the type.
		bool CaptureScopeCanBuild(BuildableInfo buildable, string type, ref ILookup<string, ProductionQueue> byCategory)
		{
			var queues = captureScope.QueuesByCategory ??= byCategory ?? AIUtils.FindQueuesByCategory(player);
			byCategory ??= queues;
			return captureScope.AnyCategoryBuilds(buildable.Queue, type, category => queues[category],
				static q => q.Enabled && q.Actor.IsInWorld && !q.Actor.IsDead,
				static q => q.BuildableItems().Select(item => item.Name));
		}

		bool IsPendingExpansionLandingCraft(Actor transport)
		{
			return transport != null && !transport.Disposed && Info.LandingCraftTypes.Contains(transport.Info.Name) &&
				amphibiousExpansionService?.IsLandingCraftPendingForExpansion(transport) == true;
		}

		IEnumerable<Actor> FindAvailableTransports(string type, ref ILookup<string, Actor> byType)
		{
			if (Info.LandingCraftTypes.Contains(type) &&
				amphibiousExpansionService?.HasStrategicLandingCraftProductionDemand == true)
				return Enumerable.Empty<Actor>();

			combatIntelService?.EnsureCurrentSnapshot();

			// A single synchronous candidate walk never changes ownership or type. Keep every live test
			// below, including reservations, expansion exclusions and the original ActorID order.
			if (byType == null && (byType = captureScope.OwnedByType) == null)
			{
				var owned = combatIntelService?.OwnedActors ?? world.Actors.Where(a => a.Owner == player);
				byType = owned.Where(a => !a.Disposed && IsConfiguredTransportType(a.Info.Name))
					.ToLookup(a => a.Info.Name, StringComparer.Ordinal);
				if (captureScope.IsOpen)
					captureScope.OwnedByType = byType;
			}

			var leases = BotUnitLeases.Of(player);
			return byType[type]
				.Where(a => !a.Disposed && a.IsInWorld && !a.IsDead && a.Info.Name == type)
				.Where(a => !transportReservations.ContainsKey(a))
				.Where(a => !BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner))
				.Where(a => !IsPendingExpansionLandingCraft(a))
				.Where(a =>
				{
					var cargo = a.TraitOrDefault<Cargo>();
					return cargo != null && !cargo.IsTraitDisabled && cargo.IsEmpty();
				})
				.OrderBy(a => a.ActorID);
		}

		bool IsCheaplyCompatibleTransport(Actor transport, Actor passenger, Actor target, bool landPathAvailable, ref HandoffMiss handoffMiss)
		{
			if (!IsLiveOwnedTransport(transport) || passenger == null || target == null)
				return false;

			var passengerTrait = passenger.TraitOrDefault<Passenger>();
			var cargo = transport.TraitOrDefault<Cargo>();
			if (passengerTrait == null || cargo == null || cargo.IsTraitDisabled ||
				!cargo.Info.Types.Contains(passengerTrait.Info.CargoType) || !cargo.HasSpace(passengerTrait.Info.Weight))
				return false;

			if (Info.GroundTransportTypes.Contains(transport.Info.Name))
				return landPathAvailable;

			if (Info.LandingCraftTypes.Contains(transport.Info.Name))
				return HandoffAvailable(passenger.Location, Info.LandingCraftPickupSearchRadius, ref handoffMiss) &&
					HandoffAvailable(target.Location, Info.LandingCraftDropSearchRadius, ref handoffMiss);

			return true;
		}

		bool CachedPlanGeometryStillMatches(CachedTransportPlan cached, Actor passenger, Actor target, Actor transport)
		{
			var toleranceSquared = Info.TransportPlanCacheMovementTolerance * Info.TransportPlanCacheMovementTolerance;
			if ((passenger.Location - cached.PassengerCell).LengthSquared > toleranceSquared ||
				(target.Location - cached.TargetCell).LengthSquared > toleranceSquared)
				return false;

			// a FAILED route proof describes this mission endpoint pair for this
			// physical transport. Letting the idle/borrowed transport wander a few cells must
			// not trigger another 80-90 ms proof. A successful plan still requires the exact
			// transport geometry to remain close enough because its pickup route was accepted.
			return !cached.Success ||
				(transport.Location - cached.TransportCell).LengthSquared <= toleranceSquared;
		}

		bool TryGetCachedOrPlanTransport(TransportMission mission, Actor transport,
			PassengerTargetProofPlanningPass planningPass, out TransportPlan plan)
		{
			plan = default;
			if (mission == null || transport == null || transport.Disposed || !transport.IsInWorld || transport.IsDead)
				return false;

			SharedGroundTransportFailureKey sharedGroundKey = default;
			var hasSharedGroundKey = false;
			if (Info.GroundTransportTypes.Contains(transport.Info.Name) &&
				TryGetGroundTransportTopologyKey(mission.Passenger, mission.Target, transport, out sharedGroundKey, out var groundTopologyImpossible))
			{
				hasSharedGroundKey = true;
				var terrainVersion = transportTopology.Generation;
				if (sharedGroundTransportTopologyVersion != terrainVersion)
				{
					sharedGroundTransportTopologyVersion = terrainVersion;
					sharedGroundTransportTopologyFailures.Clear();
					sharedGroundTransportFailures.Clear();
				}

				if (sharedGroundTransportTopologyFailures.Contains(sharedGroundKey))
					return false;

				if (groundTopologyImpossible)
				{
					sharedGroundTransportTopologyFailures.Add(sharedGroundKey);
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
						FransBotLog.BotDebug(world,
							"{0}: capture ground-transport topology-negative cache latches {1} -> {2} with {3}: transport/source/target ground landmasses {4}/{5}/{6} cannot form one ground corridor. This topology key will not be reconsidered until TerrainKnowledgeVersion changes.",
							player, mission.Passenger, mission.Target, transport.Info.Name, sharedGroundKey.TransportLandmassId, sharedGroundKey.SourceLandmassId, sharedGroundKey.TargetLandmassId);
					return false;
				}

				if (sharedGroundTransportFailures.TryGetValue(sharedGroundKey, out var groundFailure))
				{
					if (SharedGroundFailureGeometryStillMatches(groundFailure, mission.Passenger, mission.Target) &&
						world.WorldTick < groundFailure.RetryAfterTick)
						return false;

					sharedGroundTransportFailures.Remove(sharedGroundKey);
				}
			}

			SharedLandingCraftFailureKey sharedKey = default;
			var hasSharedKey = false;
			if (Info.LandingCraftTypes.Contains(transport.Info.Name) &&
				TryGetLandingCraftTopologyKey(mission.Passenger, mission.Target, transport, out sharedKey, out var topologyImpossible))
			{
				hasSharedKey = true;
				var terrainVersion = transportTopology.Generation;
				if (sharedLandingCraftTopologyVersion != terrainVersion)
				{
					sharedLandingCraftTopologyVersion = terrainVersion;
					sharedLandingCraftTopologyFailures.Clear();
					sharedLandingCraftFailureUntil.Clear();
				}

				if (sharedLandingCraftTopologyFailures.Contains(sharedKey))
					return false;

				if (topologyImpossible)
				{
					sharedLandingCraftTopologyFailures.Add(sharedKey);
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
						FransBotLog.BotDebug(world,
							"{0}: capture LST topology-negative cache latches {1} -> {2} with {3}: source/target shore access cannot share naval region {4}. This exact topology key will not be reconsidered until TerrainKnowledgeVersion changes.",
							player, mission.Passenger, mission.Target, transport.Info.Name, sharedKey.NavalRegionId);
					return false;
				}
				if (sharedLandingCraftFailureUntil.TryGetValue(sharedKey, out var until) && world.WorldTick < until)
					return false;
			}

			var failures = mission.IsRunMission && IsAirTransport(transport) && Info.TransportPlanFailureRetryCooldown > 0
				? airPlanCooldown?.Active : null;
			if (mission.PlanCache.TryGetValue(transport.ActorID, out var cached) &&
				CachedPlanGeometryStillMatches(cached, mission.Passenger, mission.Target, transport))
			{
				if (cached.Success)
				{
					plan = cached.Plan;
					return true;
				}

				if (world.WorldTick - cached.TestedTick < Info.TransportPlanFailureRetryCooldown)
					return false;
			}

			AirPlanFailures.Key key = default;
			AirPlanFailures.Geometry facts = default;
			if (failures != null)
			{
				key = new(mission.Passenger.ActorID, mission.Target.ActorID, transport.ActorID);
				facts = new(mission.Passenger.Location, mission.Target.Location, transportTopology?.Generation ?? -1,
					Info.EnableAirTransportRiskRouting ? riskModelService.RiskRevision : -1);
				if (failures.Holds(key, facts, world.WorldTick, Info.TransportPlanCacheMovementTolerance))
					return false;
			}

			var success = TryPlanTransport(mission.Passenger, mission.Target, transport, planningPass, out plan, out var airTested);
			// FindStartableCraft's temporary probe has no run identity. Only assignment may publish a proof.
			if (failures != null && mission.RunMissionId != null && airTested)
				failures.Record(key, facts, world.WorldTick, Info.TransportPlanFailureRetryCooldown, success);

			mission.PlanCache[transport.ActorID] = new CachedTransportPlan(success, plan,
				mission.Passenger.Location, mission.Target.Location, transport.Location, world.WorldTick);
			if (hasSharedGroundKey)
			{
				if (success)
					sharedGroundTransportFailures.Remove(sharedGroundKey);
				else
					sharedGroundTransportFailures[sharedGroundKey] = new SharedGroundTransportFailureState(
						mission.Passenger.Location, mission.Target.Location, world.WorldTick + Info.TransportPlanFailureRetryCooldown);
			}

			if (hasSharedKey)
			{
				if (success)
					sharedLandingCraftFailureUntil.Remove(sharedKey);
				else
					sharedLandingCraftFailureUntil[sharedKey] = world.WorldTick + Info.TransportPlanFailureRetryCooldown;
			}

			if (sharedLandingCraftFailureUntil.Count > 256)
				foreach (var stale in sharedLandingCraftFailureUntil.Where(kv => kv.Value <= world.WorldTick).Select(kv => kv.Key).Take(128).ToArray())
					sharedLandingCraftFailureUntil.Remove(stale);

			if (sharedGroundTransportFailures.Count > 256)
				foreach (var stale in sharedGroundTransportFailures
					.Where(kv => kv.Value.RetryAfterTick <= world.WorldTick)
					.Select(kv => kv.Key).Take(128).ToArray())
					sharedGroundTransportFailures.Remove(stale);

			if (!success)
			{
				if (hasSharedKey)
				{
					var type = transport.Info.Name;
					mission.FailedLandingCraftPlanProofsByType.TryGetValue(type, out var proofFailures);
					proofFailures++;
					mission.FailedLandingCraftPlanProofsByType[type] = proofFailures;
					if (proofFailures >= Info.LandingCraftFailureProofLimit && mission.FailedTransportTypes.Add(type))
#if CAMEO_DEV_LOGGING
						if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
							FransBotLog.BotDebug(world,
								"{0}: capture/SpecOps route {1} -> {2} rejects landing-craft type {3} for this mission after {4} bounded LST route proofs failed. The mission may try another transport type, but it will not manufacture more {3} for the same failed corridor.",
								player, mission.Passenger, mission.Target, type, proofFailures);
				}

				if (hasSharedGroundKey)
#if CAMEO_DEV_LOGGING
					{
						if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
							FransBotLog.BotDebug(world,
								"{0}: capture ground-transport cached failed route proof for {1} -> {2} with {3} through WT {4}; equivalent {5} craft on ground landmass {6} share this negative proof while endpoint geometry is unchanged.",
								player, mission.Passenger, mission.Target, transport, world.WorldTick + Info.TransportPlanFailureRetryCooldown, transport.Info.Name, sharedGroundKey.TransportLandmassId);
#if CAMEO_DEV_LOGGING
					}
#endif
				else if (hasSharedKey)
#if CAMEO_DEV_LOGGING
					{
						if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
							FransBotLog.BotDebug(world,
								"{0}: capture LST cached failed route proof for {1} -> {2} with {3} through WT {4}; equivalent LSTs in the same fair-known source/target landmass + naval region share this negative proof until terrain/topology changes or the bounded cooldown expires.",
								player, mission.Passenger, mission.Target, transport, world.WorldTick + Info.TransportPlanFailureRetryCooldown);
#if CAMEO_DEV_LOGGING
					}
#endif
				else
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
						FransBotLog.BotDebug(world,
							"{0}: capture transport cached failed route proof for {1} -> {2} with {3} through WT {4}; this physical actor is not re-tested until the bounded cooldown expires or mission endpoint geometry changes.",
							player, mission.Passenger, mission.Target, transport, world.WorldTick + Info.TransportPlanFailureRetryCooldown);
			}
			return success;
		}

		bool SharedGroundFailureGeometryStillMatches(SharedGroundTransportFailureState failure, Actor passenger, Actor target)
		{
			if (failure == null || passenger == null || target == null)
				return false;

			var toleranceSquared = Info.TransportPlanCacheMovementTolerance * Info.TransportPlanCacheMovementTolerance;
			return (passenger.Location - failure.PassengerCell).LengthSquared <= toleranceSquared &&
				(target.Location - failure.TargetCell).LengthSquared <= toleranceSquared;
		}

		bool TryGetGroundTransportTopologyKey(Actor passenger, Actor target, Actor transport,
			out SharedGroundTransportFailureKey key, out bool topologyImpossible)
		{
			key = default;
			topologyImpossible = false;
			if (passenger == null || target == null || transport == null || transportTopology == null ||
				!transportTopology.TryGetGroundLandmassId(transport.Location, out var transportLandmass) ||
				!transportTopology.TryGetGroundLandmassId(passenger.Location, out var sourceLandmass) ||
				!transportTopology.TryGetGroundLandmassId(target.Location, out var targetLandmass))
				return false;

			key = new SharedGroundTransportFailureKey(transport.Info.Name, passenger.ActorID, target.ActorID,
				transportLandmass, sourceLandmass, targetLandmass, transportTopology.Generation);
			topologyImpossible = transportLandmass != sourceLandmass || sourceLandmass != targetLandmass;
			return true;
		}

		bool IsGroundTransportProductionSuppressed(string transportType, Actor passenger, Actor target)
		{
			if (passenger == null || target == null || !Info.GroundTransportTypes.Contains(transportType))
				return false;

			// no strategic map = no landmass topology = no ground-transport proof can ever pass.
			if (transportTopology == null)
				return true;

			if (!transportTopology.TryGetGroundLandmassId(passenger.Location, out var sourceLandmass) ||
				!transportTopology.TryGetGroundLandmassId(target.Location, out var targetLandmass))
				return false;

			var terrainVersion = transportTopology.Generation;
			if (sharedGroundTransportTopologyVersion != terrainVersion)
			{
				sharedGroundTransportTopologyVersion = terrainVersion;
				sharedGroundTransportTopologyFailures.Clear();
				sharedGroundTransportFailures.Clear();
			}

			var matchingKeys = sharedGroundTransportFailures.Keys
				.Where(k => k.TransportType == transportType && k.PassengerActorId == passenger.ActorID &&
					k.TargetActorId == target.ActorID && k.TransportLandmassId == sourceLandmass &&
					k.SourceLandmassId == sourceLandmass && k.TargetLandmassId == targetLandmass &&
					k.TerrainKnowledgeVersion == terrainVersion)
				.ToArray();

			foreach (var key in matchingKeys)
			{
				var failure = sharedGroundTransportFailures[key];
				if (SharedGroundFailureGeometryStillMatches(failure, passenger, target) && world.WorldTick < failure.RetryAfterTick)
					return true;

				sharedGroundTransportFailures.Remove(key);
			}

			return false;
		}

		bool TryGetLandingCraftTopologyKey(Actor passenger, Actor target, Actor transport,
			out SharedLandingCraftFailureKey key, out bool topologyImpossible)
		{
			key = default;
			topologyImpossible = false;
			if (passenger == null || target == null || transport == null || transportTopology == null ||
				!transportTopology.TryGetGroundLandmassId(passenger.Location, out var sourceLandmass) ||
				!transportTopology.TryGetGroundLandmassId(target.Location, out var targetLandmass) ||
				!transportTopology.TryGetNavalRegionId(transport.Location, out var navalRegion))
				return false;

			key = new SharedLandingCraftFailureKey(transport.Info.Name, passenger.ActorID, target.ActorID,
				sourceLandmass, targetLandmass, navalRegion, transportTopology.Generation);
			var sourceHasShore = transportTopology.ShoreAccessOf(sourceLandmass).Any(s => s.NavalRegionId == navalRegion);
			var targetHasShore = transportTopology.ShoreAccessOf(targetLandmass).Any(s => s.NavalRegionId == navalRegion);
			topologyImpossible = !sourceHasShore || !targetHasShore;
			return true;
		}

		bool TryPlanTransport(Actor passenger, Actor target, Actor transport,
			PassengerTargetProofPlanningPass planningPass, out TransportPlan plan, out bool airTested)
		{
			using var fransPerfBlock = FransBotLog.Profile(world, player, "Transport.TryPlan");
			plan = default;
			airTested = false;
			if (!IsValidPassenger(passenger) || !IsValidCaptureTarget(target) ||
				!IsLiveOwnedTransport(transport))
				return false;

			var passengerTrait = passenger.TraitOrDefault<Passenger>();
			var passengerMobile = passenger.TraitOrDefault<Mobile>();
			var cargo = transport.TraitOrDefault<Cargo>();
			if (passengerTrait == null || passengerMobile == null || cargo == null ||
				cargo.IsTraitDisabled || !cargo.Info.Types.Contains(passengerTrait.Info.CargoType) ||
				!cargo.HasSpace(passengerTrait.Info.Weight))
				return false;

			if (Info.AirTransportTypes.Contains(transport.Info.Name))
			{
				airTested = true;
				return TryPlanAirTransport(passenger, passengerMobile, target, transport, planningPass, out plan);
			}

			if (Info.LandingCraftTypes.Contains(transport.Info.Name))
				return TryPlanLandingCraft(passenger, passengerMobile, target, transport, planningPass, out plan);

			if (Info.GroundTransportTypes.Contains(transport.Info.Name))
				return TryPlanGroundTransport(passenger, passengerMobile, target, transport, planningPass, out plan);

			return false;
		}

		bool TryPlanAirTransport(Actor passenger, Mobile passengerMobile, Actor target,
			Actor transport, PassengerTargetProofPlanningPass planningPass, out TransportPlan plan)
		{
			plan = default;
			var aircraft = transport.TraitOrDefault<Aircraft>();
			if (aircraft == null)
				return false;

			// endpoint planning is bounded too. Test at most the same small
			// candidate budget used by strategic detours, rather than combining every
			// pickup/drop cell or running a private A* for each pair.
			var endpointBudget = Math.Max(1, Math.Min(Info.MaximumCellCandidates, Info.AirTransportMaximumDetourCandidates));
			var pickupCandidates = world.Map.FindTilesInAnnulus(
					passenger.Location, 1, Info.GroundPickupSearchRadius)
				.Where(world.Map.Contains)
				.Where(c => aircraft.CanLand(c, blockedByMobile: false))
				.Where(c => !Info.EnableAirTransportRiskRouting ||
					!riskModelService.EvaluateCell(transport, c, FransRiskRole.Aircraft, FransRiskTolerance.Cautious).IsCritical)
				.OrderBy(c => (c - passenger.Location).LengthSquared)
				.Take(endpointBudget)
				.ToArray();

			var dropCandidates = world.Map.FindTilesInAnnulus(
					target.Location, Info.MinimumDropRadius, Info.MaximumDropRadius)
				.Where(world.Map.Contains)
				.Where(c => aircraft.CanLand(c, blockedByMobile: false))
				.Where(c => !Info.EnableAirTransportRiskRouting ||
					!riskModelService.EvaluateCell(transport, c, FransRiskRole.Aircraft, FransRiskTolerance.Cautious).IsCritical)
				.OrderBy(c => (c - target.Location).LengthSquared)
				.Take(endpointBudget)
				.ToArray();
			planningPass.RetainedPickupCount += pickupCandidates.Length;
			planningPass.RetainedDropCount += dropCandidates.Length;

			foreach (var pickup in pickupCandidates)
			{
				var passengerPickup = AdjacentCells(pickup)
					.Where(c => passengerMobile.CanEnterCell(c, check: BlockedByActor.Immovable) &&
						passengerMobile.CanStayInCell(c))
					.OrderBy(c => (c - passenger.Location).LengthSquared)
					.Cast<CPos?>()
					.FirstOrDefault(c => HasPassengerPath(passenger, passengerMobile,
						passengerMobile.ToCell, c.Value));

				if (!passengerPickup.HasValue)
					continue;

				if (Info.EnableAirTransportRiskRouting &&
					!TryPlanBoundedAirCorridor(transport, transport.Location, pickup, out _))
					continue;

				foreach (var drop in dropCandidates)
				{
					if (FindPassengerExitCell(passenger, passengerMobile, drop, target, planningPass) == null)
						continue;

					if (Info.EnableAirTransportRiskRouting &&
						!TryPlanBoundedAirCorridor(transport, pickup, drop, out _))
						continue;

					plan = new TransportPlan(passengerPickup.Value, pickup, drop);
					return true;
				}
			}

			return false;
		}

		bool TryPlanGroundTransport(Actor passenger, Mobile passengerMobile, Actor target,
			Actor transport, PassengerTargetProofPlanningPass planningPass, out TransportPlan plan)
		{
			plan = default;

			// ground-transport proofs are landmass-topology proofs: without the Frans strategic
			// map (genericbot provider arm) no APC/Jeep route can be certified, so ground legs are
			// simply never planned and the run falls back to air craft.
			if (transportTopology == null)
				return false;

			var transportMobile = transport.TraitOrDefault<Mobile>();
			if (transportMobile == null || transportMobile.IsTraitDisabled || transportMobile.IsTraitPaused)
				return false;

			// APC capture is a same-landmass optimization. Resolve the target
			// component once from a small deterministic E6 approach set. A proven component
			// mismatch rejects the APC before any A* can run.
			var approachCells = world.Map.FindTilesInAnnulus(target.Location, 1, Info.PassengerTargetApproachRadius)
				.Where(c => world.Map.Contains(c) &&
					passengerMobile.CanEnterCell(c, check: BlockedByActor.Immovable) &&
					passengerMobile.CanStayInCell(c))
				.OrderBy(c => (c - target.Location).LengthSquared)
				.ThenBy(c => c.Y)
				.ThenBy(c => c.X)
				.Take(Info.GroundTransportMaximumApproachCandidates)
				.ToArray();
			if (approachCells.Length == 0)
				return false;

			var passengerLandmassKnown = transportTopology.TryGetGroundLandmassId(passenger.Location, out var passengerLandmassId);
			var transportLandmassKnown = transportTopology.TryGetGroundLandmassId(transport.Location, out var transportLandmassId);
			if (passengerLandmassKnown && transportLandmassKnown && passengerLandmassId != transportLandmassId)
				return false;

			int? targetLandmassId = null;
			foreach (var approach in approachCells)
				if (transportTopology.TryGetGroundLandmassId(approach, out var landmassId) &&
					(!passengerLandmassKnown || landmassId == passengerLandmassId))
				{
					targetLandmassId = landmassId;
					break;
				}

			if (passengerLandmassKnown && !targetLandmassId.HasValue)
				return false;

			var pickupCandidates = world.Map.FindTilesInAnnulus(passenger.Location, 1, Info.GroundPickupSearchRadius)
				.Where(c => world.Map.Contains(c) &&
					transportMobile.CanEnterCell(c, check: BlockedByActor.Immovable) &&
					transportMobile.CanStayInCell(c) &&
					!riskModelService.EvaluateCell(transport, c, FransRiskRole.SupportVehicle, FransRiskTolerance.Cautious).IsCritical)
				.Where(c => !passengerLandmassKnown ||
					(transportTopology.TryGetGroundLandmassId(c, out var id) && id == passengerLandmassId))
				.OrderBy(c => (c - transport.Location).LengthSquared)
				.ThenBy(c => c.Y)
				.ThenBy(c => c.X)
				.Take(Info.GroundTransportMaximumPickupCandidates)
				.ToArray();

			if (pickupCandidates.Length == 0)
				return false;

			var dropCandidates = world.Map.FindTilesInAnnulus(target.Location, Info.MinimumDropRadius, Info.MaximumDropRadius)
				.Where(c => world.Map.Contains(c) &&
					transportMobile.CanEnterCell(c, check: BlockedByActor.Immovable) &&
					transportMobile.CanStayInCell(c) &&
					!riskModelService.EvaluateCell(transport, c, FransRiskRole.SupportVehicle, FransRiskTolerance.Cautious).IsCritical)
				.Where(c => !targetLandmassId.HasValue ||
					(transportTopology.TryGetGroundLandmassId(c, out var id) && id == targetLandmassId.Value))
				.OrderBy(c => (c - target.Location).LengthSquared)
				.ThenBy(c => c.Y)
				.ThenBy(c => c.X)
				.Take(Info.GroundTransportMaximumDropCandidates)
				.ToArray();
			planningPass.RetainedPickupCount += pickupCandidates.Length;
			planningPass.RetainedDropCount += dropCandidates.Length;

			if (dropCandidates.Length == 0)
				return false;

			// Find one reachable pickup. Every retained target-side cell belongs to the same
			// StrategicMap component, so target reachability is not recomputed for every
			// pickup x drop pair. Worst case here is four pickup proofs plus four transfer proofs.
			CPos? reachablePickup = null;
			foreach (var pickup in pickupCandidates)
				if (TryFindPath(transport, transportMobile, transportMobile.ToCell, pickup, out _))
				{
					reachablePickup = pickup;
					break;
				}

			if (!reachablePickup.HasValue)
				return false;

			foreach (var drop in dropCandidates)
			{
				if (!TryFindPath(transport, transportMobile, reachablePickup.Value, drop, out _))
					continue;

				if (!FindBoundedGroundPassengerExitCell(passenger, passengerMobile, drop, approachCells,
					targetLandmassId, planningPass).HasValue)
					continue;

				plan = new TransportPlan(passenger.Location, reachablePickup.Value, drop);
				return true;
			}

			return false;
		}

		CPos? FindBoundedGroundPassengerExitCell(Actor passenger, Mobile passengerMobile, CPos transportCell,
			IReadOnlyList<CPos> approachCells, int? targetLandmassId, PassengerTargetProofPlanningPass planningPass)
		{
			var exits = AdjacentCells(transportCell)
				.Where(c => passengerMobile.CanEnterCell(c, check: BlockedByActor.Immovable) &&
					passengerMobile.CanStayInCell(c))
				.OrderBy(c => approachCells.Min(a => (c - a).LengthSquared))
				.ThenBy(c => c.Y)
				.ThenBy(c => c.X)
				.ToArray();

			if (targetLandmassId.HasValue)
				foreach (var exit in exits)
					if (transportTopology != null && transportTopology.TryGetGroundLandmassId(exit, out var id) && id == targetLandmassId.Value)
						return exit;

			// Partial terrain-knowledge fallback: at most two target proofs per bounded drop,
			// never once per pickup x drop combination.
			foreach (var exit in exits.Take(2))
			{
				planningPass.ExitSourceCount++;
				if (CanPassengerReachTargetApproach(passenger, passengerMobile, exit, approachCells, planningPass))
					return exit;
			}

			return null;
		}

		bool TryPlanLandingCraft(Actor passenger, Mobile passengerMobile, Actor target,
			Actor transport, PassengerTargetProofPlanningPass planningPass, out TransportPlan plan)
		{
			plan = default;
			var craftMobile = transport.TraitOrDefault<Mobile>();
			if (craftMobile == null || craftMobile.IsTraitDisabled || craftMobile.IsTraitPaused || transportTopology == null)
				return false;

			var hasTransportRegion = transportTopology.TryGetNavalRegionId(craftMobile.ToCell, out var transportRegion);
			foreach (var pickupHandoff in AmphibiousHandoffCellsNear(
					passenger.Location, Info.LandingCraftPickupSearchRadius)
				.Where(c => !hasTransportRegion || (transportTopology.TryGetNavalRegionId(c, out var region) && region == transportRegion))
				.Where(c => craftMobile.CanEnterCell(c, check: BlockedByActor.Immovable) &&
					craftMobile.CanStayInCell(c) &&
					!riskModelService.EvaluateCell(transport, c, FransRiskRole.NavalTransport, FransRiskTolerance.Cautious).IsCritical)
				.OrderBy(c => (c - passenger.Location).LengthSquared)
				.Take(Info.LandingCraftMaximumPickupCandidates))
			{
				planningPass.RetainedPickupCount++;
				if (!TryFindPath(transport, craftMobile, craftMobile.ToCell, pickupHandoff, out _))
					continue;

				CPos? passengerPickup = AdjacentCells(pickupHandoff)
					.Where(c => transportTopology.IsShorePair(c, pickupHandoff) &&
						passengerMobile.CanEnterCell(c, check: BlockedByActor.Immovable) &&
						passengerMobile.CanStayInCell(c))
					.OrderBy(c => (c - passenger.Location).LengthSquared)
					.Cast<CPos?>()
					.FirstOrDefault(c => HasPassengerPath(passenger, passengerMobile, passengerMobile.ToCell, c.Value));

				if (!passengerPickup.HasValue)
					continue;

				foreach (var dropHandoff in AmphibiousHandoffCellsNear(
						target.Location, Info.LandingCraftDropSearchRadius)
					.Where(c => !hasTransportRegion || (transportTopology.TryGetNavalRegionId(c, out var region) && region == transportRegion))
					.Where(c => craftMobile.CanEnterCell(c, check: BlockedByActor.Immovable) &&
						craftMobile.CanStayInCell(c) &&
						!riskModelService.EvaluateCell(transport, c, FransRiskRole.NavalTransport, FransRiskTolerance.Cautious).IsCritical)
					.OrderBy(c => (c - target.Location).LengthSquared)
					.Take(Info.LandingCraftMaximumDropCandidates))
				{
					planningPass.RetainedDropCount++;
					if (!TryFindPath(transport, craftMobile, pickupHandoff, dropHandoff, out _))
						continue;

					if (FindPassengerExitCell(passenger, passengerMobile, dropHandoff, target, planningPass,
						requireAmphibiousHandoff: true) == null)
						continue;

					plan = new TransportPlan(passengerPickup.Value, pickupHandoff, dropHandoff);
					return true;
				}
			}

			return false;
		}

		CPos? FindPassengerExitCell(Actor passenger, Mobile passengerMobile, CPos transportCell, Actor target,
			PassengerTargetProofPlanningPass planningPass, bool requireAmphibiousHandoff = false)
		{
			foreach (var exit in AdjacentCells(transportCell)
				.Where(c => (!requireAmphibiousHandoff || transportTopology?.IsShorePair(c, transportCell) == true) &&
					passengerMobile.CanEnterCell(c, check: BlockedByActor.Immovable) &&
					passengerMobile.CanStayInCell(c))
				.OrderBy(c => (c - target.Location).LengthSquared))
			{
				planningPass.ExitSourceCount++;
				if (CanPassengerReachTargetApproach(passenger, passengerMobile, exit, target, planningPass))
					return exit;
			}

			return null;
		}

		bool CanPassengerReachTargetApproach(Actor passenger, Mobile mobile, CPos source, Actor target,
			PassengerTargetProofPlanningPass planningPass)
		{
			var approachCells = world.Map.FindTilesInAnnulus(target.Location, 1, Info.PassengerTargetApproachRadius)
				.Where(c => world.Map.Contains(c) &&
					mobile.CanEnterCell(c, check: BlockedByActor.Immovable) &&
					mobile.CanStayInCell(c))
				.Take(Info.MaximumCellCandidates)
				.ToArray();

			return CanPassengerReachTargetApproach(passenger, mobile, source, approachCells, planningPass);
		}

		bool CanPassengerReachTargetApproach(Actor passenger, Mobile mobile, CPos source,
			IReadOnlyList<CPos> approachCells, PassengerTargetProofPlanningPass planningPass)
		{
			using var fransPerfBlock = FransBotLog.Profile(world, player, "Transport.PassengerTargetProof");
			if (approachCells == null || approachCells.Count == 0 || mobile.PathFinder is not PathFinder pathFinder)
				return false;

			planningPass.TargetApproachCount = Math.Max(planningPass.TargetApproachCount, approachCells.Count);
			planningPass.LogicalRequests++;
			var key = new PassengerTargetProofKey(passenger.ActorID, source, approachCells);
			if (planningPass.TryGet(key, out var cached))
			{
				planningPass.RecordLogicalResult(cached);
				return cached;
			}

			planningPass.PhysicalPathSearches++;
			IReadOnlyList<CPos> path;
			using (FransBotLog.Profile(world, player, "Transport.PassengerTargetPathSearch"))
				path = riskModelService.ExecuteWithPreparedPathCost(passenger,
					FransRiskRole.Capturer, FransRiskTolerance.Cautious, preparedPathCost =>
					{
						int CountedPathCost(CPos cell)
						{
							planningPass.NativePathCostCallbackCalls++;
							return preparedPathCost(cell);
						}

						return pathFinder.FindPathToTargetCells(passenger, source, approachCells,
							BlockedByActor.Immovable, CountedPathCost, laneBias: false);
					});

			var result = approachCells.Contains(source) || (path != null && path.Count > 0);
			planningPass.Store(key, result);
			planningPass.RecordLogicalResult(result);
			return result;
		}

		bool HasPassengerPath(Actor passenger, Mobile mobile, CPos source, CPos destination)
		{
			if (source == destination)
				return true;

			if (mobile.PathFinder is not PathFinder pathFinder)
				return false;

			int CustomCost(CPos cell) => riskModelService.GetPathCost(passenger, cell, FransRiskRole.Capturer, FransRiskTolerance.Cautious);
			var path = pathFinder.FindPathToTargetCell(passenger, [source], destination,
				BlockedByActor.Immovable, CustomCost, laneBias: false);
			return path != null && path.Count > 0;
		}

		FransRiskRole TransportRiskRole(Actor actor)
		{
			if (actor != null && Info.AirTransportTypes.Contains(actor.Info.Name))
				return FransRiskRole.Aircraft;
			if (actor != null && Info.LandingCraftTypes.Contains(actor.Info.Name))
				return FransRiskRole.NavalTransport;
			return FransRiskRole.SupportVehicle;
		}

		bool IsLandingCraftRouteLossSafe(Actor actor, Mobile mobile, CPos source, CPos destination)
		{
			if (actor == null || mobile == null || mobile.PathFinder is not PathFinder pathFinder)
				return false;

			int NoExtraCost(CPos cell) => 0;
			var path = pathFinder.FindPathToTargetCell(actor, [source], destination,
				BlockedByActor.Immovable, NoExtraCost, laneBias: false);
			return path != null && path.Count > 0 && (generalService?.IsTransportLossRouteAllowed(path) ?? true);
		}

		bool TryFindPath(Actor actor, Mobile mobile, CPos source, CPos destination, out int length)
		{
			using var fransPerfBlock = FransBotLog.Profile(world, player, "Transport.Path");
			length = int.MaxValue;
			if (source == destination)
			{
				length = 0;
				return true;
			}

			if (mobile.PathFinder is not PathFinder pathFinder)
				return false;

			var role = TransportRiskRole(actor);
			int CustomCost(CPos cell) => riskModelService.GetPathCost(actor, cell, role, FransRiskTolerance.Cautious);
			var path = pathFinder.FindPathToTargetCell(actor, [source], destination,
				BlockedByActor.Immovable, CustomCost, laneBias: false);
			if (path == null || path.Count == 0)
				return false;

			if (Info.LandingCraftTypes.Contains(actor.Info.Name) &&
				!(generalService?.IsTransportLossRouteAllowed(path) ?? true))
				return false;

			var routeRisk = riskModelService.EvaluateRoute(actor, path, role, FransRiskTolerance.Cautious);
			if (routeRisk.IsCritical)
				return false;

			length = path.Count;
			return true;
		}

		IEnumerable<CPos> AdjacentCells(CPos cell)
		{
			return Util.AdjacentCells(world, Target.FromCell(world, cell))
				.Where(c => c != cell && world.Map.Contains(c));
		}

		IEnumerable<CPos> AmphibiousHandoffCellsNear(CPos cell, int radius)
		{
			// FRANS-GRANT-RM-01: no topology = no known handoff, so no landing-craft request and no landing-craft pickup.
			// S3a: the radius query is on the contract. The Frans adapter keeps the old walk and its order; the shared topology answers from its hash set.
			var topology = transportTopology;
			if (radius <= 0 || topology == null)
				return Enumerable.Empty<CPos>();

			return topology.HandoffNavalCellsNear(cell, radius);
		}

		// One synchronous candidate loop, one negative geometry result. No actor, lease,
		// queue or mission eligibility is memoized. Never reused by the next request.
		struct HandoffMiss
		{
			public IBotTransportTopology Topology;
			public CPos Cell;
			public int Radius;
		}

		bool HandoffAvailable(CPos cell, int radius, ref HandoffMiss miss)
		{
			var topology = transportTopology;
			if (topology != null && ReferenceEquals(miss.Topology, topology) && miss.Cell == cell && miss.Radius == radius)
				return false;

			if (HasNearbyAmphibiousHandoff(cell, radius))
				return true;

			miss = new HandoffMiss { Topology = topology, Cell = cell, Radius = radius };
			return false;
		}

		bool HasNearbyAmphibiousHandoff(CPos cell, int radius)
		{
			return AmphibiousHandoffCellsNear(cell, radius).Any();
		}

		bool IsAirTransport(Actor transport)
		{
			return transport != null && Info.AirTransportTypes.Contains(transport.Info.Name);
		}

		bool StartAirMove(IBot bot, TransportMission mission, CPos destination, string phase)
		{
			var transport = mission.Transport;
			if (!IsAirTransport(transport) || !Info.EnableAirTransportRiskRouting)
			{
				QueueTransportMove(bot, transport, destination);
				return true;
			}

			if (!TryPlanBoundedAirCorridor(transport, transport.Location, destination, out var waypoints))
				return false;

			mission.AirWaypoints = waypoints;
			mission.AirWaypointIndex = 0;
			mission.AirDestination = destination;
			mission.NextAirRiskCheckTick = world.WorldTick + Info.AirTransportStrategicRiskRecheckInterval;
			mission.LastAirRiskRevision = riskModelService.RiskRevision;
			mission.LastTransportProgressCell = transport.Location;
			mission.LastTransportProgressTick = world.WorldTick;
			IssueAirMoveLeg(bot, mission);

			if (waypoints.Count > 1)
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world,
						"{0}: capture TRAN {1} selects one bounded RiskModel detour for {2} toward {3}; native aircraft movement owns the actual flight path.",
						player, transport, phase, destination);

			return true;
		}

		bool ManageAirMove(IBot bot, TransportMission mission, CPos destination, string phase, bool loaded)
		{
			var transport = mission.Transport;
			if (!IsAirTransport(transport) || !Info.EnableAirTransportRiskRouting)
				return true;

			if (loaded && riskModelService.EvaluateImmediateRisk(transport, transport.Location,
				FransRiskRole.Aircraft, FransRiskTolerance.Cautious).IsCritical)
				return false;

			if (mission.AirWaypoints.Count == 0 || mission.AirDestination != destination)
				return StartAirMove(bot, mission, destination, phase);

			AdvanceAirWaypointIfReached(bot, mission);
			TransportMadeProgress(mission);

			if (world.WorldTick >= mission.NextAirRiskCheckTick)
			{
				mission.NextAirRiskCheckTick = world.WorldTick + Info.AirTransportStrategicRiskRecheckInterval;
				if (riskModelService.RiskRevision != mission.LastAirRiskRevision)
				{
					mission.LastAirRiskRevision = riskModelService.RiskRevision;
					if (RemainingAirCorridorIsCritical(transport, mission))
					{
						if (!TryPlanBoundedAirCorridor(transport, transport.Location, destination, out var replanned))
							return false;

						mission.AirWaypoints = replanned;
						mission.AirWaypointIndex = 0;
						mission.AirDestination = destination;
						mission.LastTransportProgressCell = transport.Location;
						mission.LastTransportProgressTick = world.WorldTick;
						IssueAirMoveLeg(bot, mission);
#if CAMEO_DEV_LOGGING
						if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
							FransBotLog.BotDebug(world,
								"{0}: capture TRAN {1} found newly CRITICAL shared risk on its remaining {2} corridor; one bounded strategic replan replaces the current flight order.",
								player, transport, phase);
					}
				}
			}

			if (mission.AirWaypointIndex >= mission.AirWaypoints.Count)
				return true;

			if (IsTransportStalled(mission))
			{
				IssueAirMoveLeg(bot, mission);
				mission.LastTransportProgressCell = transport.Location;
				mission.LastTransportProgressTick = world.WorldTick;
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world,
						"{0}: capture TRAN {1} stalled for {2} WT during {3}; reissuing only the current native movement leg without a new route search.",
						player, transport, Info.TransportStallReplanTicks, phase);
			}

			return true;
		}

		void AdvanceAirWaypointIfReached(IBot bot, TransportMission mission)
		{
			var transport = mission.Transport;
			if (transport == null || transport.Disposed || !transport.IsInWorld || transport.IsDead ||
				mission.AirWaypointIndex >= mission.AirWaypoints.Count)
				return;

			var target = mission.AirWaypoints[mission.AirWaypointIndex];
			var finalLeg = mission.AirWaypointIndex == mission.AirWaypoints.Count - 1;
			var radius = finalLeg ? Info.DropArrivalRadius : 2;
			if ((transport.Location - target).LengthSquared > radius * radius || (finalLeg && !transport.IsIdle))
				return;

			mission.AirWaypointIndex++;
			if (mission.AirWaypointIndex < mission.AirWaypoints.Count)
				IssueAirMoveLeg(bot, mission);
		}

		void IssueAirMoveLeg(IBot bot, TransportMission mission)
		{
			var transport = mission.Transport;
			if (transport == null || transport.Disposed || !transport.IsInWorld || transport.IsDead ||
				mission.AirWaypointIndex >= mission.AirWaypoints.Count)
				return;

			var destination = mission.AirWaypoints[mission.AirWaypointIndex];
			var finalLeg = mission.AirWaypointIndex == mission.AirWaypoints.Count - 1;
			bot.QueueOrder(new Order(finalLeg ? "Land" : "Move", transport, Target.FromCell(world, destination), false));
		}

		bool RemainingAirCorridorIsCritical(Actor transport, TransportMission mission)
		{
			if (mission.AirWaypointIndex >= mission.AirWaypoints.Count)
				return false;

			var from = transport.Location;
			for (var i = mission.AirWaypointIndex; i < mission.AirWaypoints.Count; i++)
			{
				var to = mission.AirWaypoints[i];
				if (riskModelService.EvaluateDirectRoute(transport, from, to,
					FransRiskRole.Aircraft, FransRiskTolerance.Cautious).IsCritical)
					return true;
				from = to;
			}

			return false;
		}

		bool TryPlanBoundedAirCorridor(Actor transport, CPos from, CPos to, out List<CPos> waypoints)
		{
			waypoints = [];
			if (!world.Map.Contains(from) || !world.Map.Contains(to))
				return false;

			if (!Info.EnableAirTransportRiskRouting || !IsAirTransport(transport))
			{
				waypoints.Add(to);
				return true;
			}

			// Performance-only memoization. RiskModel air-route evaluation is keyed by actor type,
			// and during one WorldTick the same transport type + endpoints + RiskRevision describes
			// the exact same bounded corridor proof. Never reuse this across ticks or risk revisions.
			if (airCorridorTickCacheWorldTick != world.WorldTick)
			{
				airCorridorTickCache.Clear();
				airCorridorTickCacheWorldTick = world.WorldTick;
			}

			var riskRevision = riskModelService.RiskRevision;
			var cacheKey = new AirCorridorTickCacheKey(transport.Info.Name, from, to, riskRevision);
			if (airCorridorTickCache.TryGetValue(cacheKey, out var cached))
			{
				waypoints.AddRange(cached.Waypoints);
				return cached.Success;
			}

			if (riskModelService.EvaluateCell(transport, to, FransRiskRole.Aircraft, FransRiskTolerance.Cautious).IsCritical)
			{
				airCorridorTickCache[cacheKey] = new AirCorridorTickCacheValue(false, waypoints);
				return false;
			}

			var direct = riskModelService.EvaluateDirectRoute(transport, from, to,
				FransRiskRole.Aircraft, FransRiskTolerance.Cautious);
			if (!direct.IsCritical)
			{
				waypoints.Add(to);
				airCorridorTickCache[cacheKey] = new AirCorridorTickCacheValue(true, waypoints);
				return true;
			}

			CPos? best = null;
			long bestScore = long.MaxValue;
			foreach (var candidate in BoundedAirDetourCandidates(from, to))
			{
				var cellRisk = riskModelService.EvaluateCell(transport, candidate,
					FransRiskRole.Aircraft, FransRiskTolerance.Cautious);
				if (cellRisk.IsCritical)
					continue;

				var first = riskModelService.EvaluateDirectRoute(transport, from, candidate,
					FransRiskRole.Aircraft, FransRiskTolerance.Cautious);
				if (first.IsCritical)
					continue;

				var second = riskModelService.EvaluateDirectRoute(transport, candidate, to,
					FransRiskRole.Aircraft, FransRiskTolerance.Cautious);
				if (second.IsCritical)
					continue;

				var detour = (candidate - from).LengthSquared + (to - candidate).LengthSquared;
				var score = (long)Math.Max(first.PeakScore, second.PeakScore) * 100000L +
					first.TotalScore + second.TotalScore + detour;
				if (score >= bestScore)
					continue;

				bestScore = score;
				best = candidate;
			}

			if (!best.HasValue)
			{
				airCorridorTickCache[cacheKey] = new AirCorridorTickCacheValue(false, waypoints);
				return false;
			}

			waypoints.Add(best.Value);
			waypoints.Add(to);
			airCorridorTickCache[cacheKey] = new AirCorridorTickCacheValue(true, waypoints);
			return true;
		}

		IEnumerable<CPos> BoundedAirDetourCandidates(CPos from, CPos to)
		{
			var midpoint = new CPos((from.X + to.X) / 2, (from.Y + to.Y) / 2);
			var distance = Math.Max(Math.Abs(to.X - from.X), Math.Abs(to.Y - from.Y));
			var outer = Math.Max(4, Math.Min(Info.AirTransportDetourRadius, Math.Max(4, distance / 3)));
			var inner = Math.Max(3, outer / 2);
			var seen = new HashSet<CPos>();
			var yielded = 0;

			foreach (var radius in new[] { inner, outer })
			{
				var offsets = new[]
				{
					new CPos(radius, 0), new CPos(-radius, 0), new CPos(0, radius), new CPos(0, -radius),
					new CPos(radius, radius), new CPos(radius, -radius), new CPos(-radius, radius), new CPos(-radius, -radius)
				};

				foreach (var offset in offsets)
				{
					var candidate = new CPos(midpoint.X + offset.X, midpoint.Y + offset.Y);
					if (candidate == from || candidate == to || !world.Map.Contains(candidate) || !seen.Add(candidate))
						continue;
					yield return candidate;
					if (++yielded >= Info.AirTransportMaximumDetourCandidates)
						yield break;
				}
			}
		}

		void BeginRetreat(IBot bot, TransportMission mission, string reason)
		{
			var transport = mission.Transport;
			// A run retreats while ANY engineer is aboard (the abort enters here on AnyRunPassengerLoaded); only the lead is tested for a non-run mission.
			// Ending a run here with someone still aboard would release a live craft and strand them (Sonnet review of 4c37072c).
			if (!ValidateAssignedTransport(mission) || !TransportLossRules.SomeoneAboard(mission.IsRunMission, IsPassengerLoaded(mission), mission.IsRunMission && AnyRunPassengerLoaded(mission)))
			{
				EndLostTransport(bot, mission, TransportLossRules.NoRetreat);
				return;
			}

			mission.State = MissionState.Retreat;
			mission.StartedTick = world.WorldTick;
			mission.CancelAfterDrop = true;
			mission.AirWaypoints.Clear();
			mission.AirWaypointIndex = 0;
			mission.RetreatDropCell = null;
			mission.UnloadStopOrderTransport = null;
			mission.NextRetreatPlanTick = world.WorldTick + Info.RetreatReplanInterval;
			mission.LastTransportProgressCell = transport.Location;
			mission.LastTransportProgressTick = world.WorldTick;

			var cargo = transport.TraitOrDefault<Cargo>();
			if (cargo != null && cargo.CanUnload())
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world,
						"{0}: capture transport {1} MOVE -> RETREAT for loaded {2}: {3}; current cell {4} permits native unload, so synchronized Stop -> idle -> DROP preparation begins immediately.",
						player, transport, mission.Passenger, reason, transport.Location);
				BeginDrop(bot, mission);
				return;
			}

			if (TryFindRetreatDrop(mission, requireNonCritical: true, out var safeDrop) ||
				TryFindRetreatDrop(mission, requireNonCritical: false, out safeDrop))
			{
				mission.DropTransportCell = safeDrop;
				mission.RetreatDropCell = safeDrop;
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world,
						"{0}: capture transport {1} MOVE -> RETREAT for loaded {2}: {3}; one plain native escape move is issued toward unload cell {4}. RiskModel selects the destination but never vetoes the escape route.",
						player, transport, mission.Passenger, reason, safeDrop);
				QueuePlainRetreatMove(bot, transport, safeDrop);
				return;
			}

#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world,
					"{0}: capture transport {1} enters RETREAT for loaded {2}: {3}; no legal unload cell is currently available, so it holds and retries only after the bounded RETREAT interval.",
					player, transport, mission.Passenger, reason);
			QueueStopOrder(bot, transport);
		}

		void ManageRetreat(IBot bot, TransportMission mission)
		{
			if (!ValidateAssignedTransport(mission))
			{
				EndLostTransport(bot, mission, TransportLossRules.LostRetreating);
				return;
			}

			// Run-aware, as in BeginRetreat: a run keeps retreating while any engineer is aboard, so the run drop (ManageRunDrop) unloads them.
			if (!TransportLossRules.SomeoneAboard(mission.IsRunMission, IsPassengerLoaded(mission), mission.IsRunMission && AnyRunPassengerLoaded(mission)))
			{
				if (mission.Passenger.IsInWorld)
					CompleteUnload(mission);
				return;
			}

			var transport = mission.Transport;
			var cargo = transport.TraitOrDefault<Cargo>();
			if (transport.IsIdle && cargo != null && cargo.CanUnload())
			{
				BeginDrop(bot, mission);
				return;
			}

			var stalled = IsTransportStalled(mission);
			if (!stalled || world.WorldTick < mission.NextRetreatPlanTick)
				return;

			mission.NextRetreatPlanTick = world.WorldTick + Info.RetreatReplanInterval;
			if (TryFindRetreatDrop(mission, requireNonCritical: true, out var safeDrop) ||
				TryFindRetreatDrop(mission, requireNonCritical: false, out safeDrop))
			{
				mission.DropTransportCell = safeDrop;
				mission.RetreatDropCell = safeDrop;
				QueuePlainRetreatMove(bot, transport, safeDrop);
				mission.LastTransportProgressCell = transport.Location;
				mission.LastTransportProgressTick = world.WorldTick;
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world,
						"{0}: capture transport {1} RETREAT stalled; one fresh plain escape move is issued toward unload cell {2}. No full-map route search is performed.",
						player, transport, safeDrop);
			}
		}

		void ManageRetreatTimeout(IBot bot, TransportMission mission)
		{
			var transport = mission.Transport;
			if (transport == null || transport.Disposed || !transport.IsInWorld || transport.IsDead)
			{
				EndLostTransport(bot, mission, TransportLossRules.LostRetreating);
				return;
			}

			var cargo = transport.TraitOrDefault<Cargo>();
			if (cargo == null)
			{
				ReleaseTransport(mission);
				missions.Remove(mission.Passenger);
				return;
			}

			if (cargo.CanUnload())
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world,
						"{0}: capture transport RETREAT watchdog begins synchronized Stop -> idle -> native unload preparation at {1} for {2}.",
						player, transport.Location, mission.Passenger);
				BeginDrop(bot, mission);
				return;
			}

			mission.StartedTick = world.WorldTick;
			mission.NextRetreatPlanTick = world.WorldTick + Info.RetreatReplanInterval;
			if (TryFindRetreatDrop(mission, requireNonCritical: false, out var fallback))
			{
				mission.DropTransportCell = fallback;
				mission.RetreatDropCell = fallback;
				mission.UnloadStopOrderTransport = null;
				QueuePlainRetreatMove(bot, transport, fallback);
				mission.LastTransportProgressCell = transport.Location;
				mission.LastTransportProgressTick = world.WorldTick;
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					FransBotLog.BotDebug(world,
						"{0}: capture transport RETREAT watchdog chooses nearest reachable legal unload fallback {1} for {2}; escape routing remains plain/native.",
						player, fallback, mission.Passenger);
			}
			else
				QueueStopOrder(bot, transport);
		}

		bool TryFindRetreatDrop(TransportMission mission, bool requireNonCritical, out CPos drop)
		{
			drop = default;
			var transport = mission.Transport;
			var passenger = mission.Passenger;
			if (transport == null || passenger == null || transport.Disposed || passenger.Disposed || !transport.IsInWorld || transport.IsDead || passenger.IsDead)
				return false;

			var passengerMobile = passenger.TraitOrDefault<Mobile>();
			if (passengerMobile == null)
				return false;

			if (IsAirTransport(transport))
			{
				var aircraft = transport.TraitOrDefault<Aircraft>();
				if (aircraft == null)
					return false;

				var candidates = world.Map.FindTilesInAnnulus(transport.Location, 1, Info.RetreatSearchRadius)
					.Where(world.Map.Contains)
					.Where(c => aircraft.CanLand(c, blockedByMobile: false) && HasAnyPassengerExitCell(passengerMobile, c))
					.OrderBy(c => (c - transport.Location).LengthSquared)
					.Take(Info.MaximumCellCandidates * 2)
					.Select(c => (Cell: c, Risk: riskModelService.EvaluateCell(transport, c,
						FransRiskRole.Aircraft, FransRiskTolerance.Balanced)))
					.Where(x => !requireNonCritical || !x.Risk.IsCritical)
					.OrderBy(x => x.Risk.Score)
					.ThenBy(x => (x.Cell - transport.Location).LengthSquared);

				foreach (var candidate in candidates)
				{
					drop = candidate.Cell;
					return true;
				}

				return false;
			}

			var mobile = transport.TraitOrDefault<Mobile>();
			if (mobile == null || mobile.IsTraitDisabled || mobile.IsTraitPaused || mobile.PathFinder is not PathFinder pathFinder)
				return false;

			var role = Info.LandingCraftTypes.Contains(transport.Info.Name) ? FransRiskRole.NavalTransport : FransRiskRole.SupportVehicle;
			foreach (var candidate in world.Map.FindTilesInAnnulus(transport.Location, 1, Info.RetreatSearchRadius)
				.Where(world.Map.Contains)
				.Where(c => mobile.CanEnterCell(c, check: BlockedByActor.Immovable) && mobile.CanStayInCell(c))
				.Where(c => HasAnyPassengerExitCell(passengerMobile, c))
				.OrderBy(c => (c - transport.Location).LengthSquared)
				.Take(Info.MaximumCellCandidates * 2))
			{
				var risk = riskModelService.EvaluateCell(transport, candidate, role, FransRiskTolerance.Balanced);
				if (requireNonCritical && risk.IsCritical)
					continue;
				var path = pathFinder.FindPathToTargetCell(transport, [mobile.ToCell], candidate,
					BlockedByActor.Immovable, laneBias: false);
				if (path == null || path.Count == 0)
					continue;
				drop = candidate;
				return true;
			}

			return false;
		}

		bool HasAnyPassengerExitCell(Mobile passengerMobile, CPos transportCell)
		{
			return AdjacentCells(transportCell).Any(c =>
				world.Map.Contains(c) && passengerMobile.CanEnterCell(c, check: BlockedByActor.Immovable) && passengerMobile.CanStayInCell(c));
		}

		void ReleaseTransport(TransportMission mission)
		{
			if (mission?.Transport == null)
				return;

			RestoreCaptureEscortStance(mission);
			ReleaseTransportReservation(mission.Transport, mission.Passenger);
			BotMissionLease.EndExact(BotUnitLeases.Of(player), mission.Transport, LeaseOwner, BotLeasePurpose.Mission);
		}

		void FailAssignedTransport(TransportMission mission)
		{
			if (mission.Transport != null)
			{
				if (!mission.Transport.Disposed)
					mission.FailedTransportTypes.Add(mission.Transport.Info.Name);
				ReleaseTransport(mission);
			}

			mission.Transport = null;
			mission.AirWaypoints.Clear();
			mission.AirWaypointIndex = 0;
			mission.CancelAfterDrop = false;
			mission.BoardingOrderIssued = false;
			mission.RetreatDropCell = null;
			mission.State = MissionState.Waiting;
			mission.StartedTick = world.WorldTick;
		}

		bool ValidateAssignedTransport(TransportMission mission)
		{
			return mission.Transport != null &&
				IsLiveOwnedTransport(mission.Transport) &&
				transportReservations.TryGetValue(mission.Transport, out var owner) &&
				owner == mission.Passenger;
		}

		// ---- ENGINEER-HANDOFF-CRAFT-01 (row engineer_handoff_craft_01) ---------------------------------------------------------
		bool HandoffCraftOn => Info.HandoffCraft && !IsTraitDisabled;

		// Only the hand-off asks with production allowed and no vetted route; Trigger A (vetted route, no production) never waits here.
		bool HandoffCraftWaits(bool queueProduction, bool vetted) =>
			HandoffCraftOn && queueProduction && !vetted && handoffCraft.Waiting;

		bool HandoffCraftNoRoute(bool queueProduction)
		{
			if (!HandoffCraftOn || !queueProduction || !handoffCraft.Holding)
				return false;

			HandoffCraftEnd(true);
			return true;
		}

		// Called after RequestBestTransport of a refused run: a note is left only when production was really requested in this tick.
		void HandoffCraftWanted(bool queueProduction, TransportMission mission)
		{
			if (!HandoffCraftOn || !queueProduction || !mission.IsRunMission || mission.RequestedTransportType == null ||
				mission.LastProductionRequestTick != world.WorldTick)
				return;

			handoffCraft.Want(mission.Passenger.ActorID, mission.Target.ActorID, Array.IndexOf(world.Players, mission.Target.Owner),
				mission.RequestedTransportType, world.WorldTick, Info.HandoffCraftBuildTicks);
		}

		// The pool the production cap is compared with. Row off, or not a capture run: today's number. While a note lives, or the craft this row
		// built is alive, the pool counts as full (one kept craft per bot, one built craft at most). Else only craft this module can use count.
		int HandoffCraftPool(string type, int total, int pending, int cap, TransportMission mission)
		{
			if (!HandoffCraftOn || mission == null || !mission.IsRunMission || mission.ReusableRoundTrip)
				return total;

			if (handoffCraft.Live || HandoffCraftBuiltAlive())
				return Math.Max(total, cap);

			var leases = BotUnitLeases.Of(player);
			var usable = world.Actors.Count(a => IsLiveOwnedTransport(a) && a.Info.Name == type && !BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner));
			return FransHandoffCraft.Pool(usable, pending);
		}

		bool HandoffCraftBuiltAlive()
		{
			if (handoffCraft.Built == 0)
				return false;

			if (IsLiveOwnedTransport(world.GetActorById(handoffCraft.Built)))
				return true;

			handoffCraft.BuiltGone();
			return false;
		}

		bool HandoffCraftFree(Actor a)
		{
			if (a == null || a.Owner != player || !a.IsInWorld || a.IsDead || a.Info.Name != handoffCraft.Type || transportReservations.ContainsKey(a))
				return false;

			var cargo = a.TraitOrDefault<Cargo>();
			return cargo != null && !cargo.IsTraitDisabled && cargo.IsEmpty() &&
				!BotUnitLeases.IsClaimedByOther(BotUnitLeases.Of(player), a, LeaseOwner);
		}

		bool HandoffCraftTake(Actor a) =>
			HandoffCraftFree(a) &&
			BotUnitLeases.TryClaim(BotUnitLeases.Of(player), a, LeaseOwner, BotLeasePurpose.Mission, Info.TransportLeaseTicks) &&
			handoffCraft.Got(a.ActorID, world.WorldTick, Info.HandoffCraftKeepTicks);

		// The wanted craft is leased as it enters the world, before another module adopts it. A loaded or leased unit is never taken.
		void HandoffCraftAdded(Actor a)
		{
			if (HandoffCraftOn && handoffCraft.Waiting)
				HandoffCraftTake(a);
		}

#if CAMEO_DEV_LOGGING
		// ENGINEER-HANDOFF-CRAFT-TIMING-01 (DEV only): where capture-run requests ended (index = CaptureCommitTime stage; 4 = refused while a note waits),
		// one ENG-COMMIT-STAGE-01 line per 250 ticks at most.
		readonly int[] captureStageDev = new int[7];
		int captureStageLineTick;

		bool CaptureNoteWaitDev()
		{
			captureStageDev[4]++;
			return false;
		}

		void CaptureStageLineDev()
		{
			var s = captureStageDev;
			if (world.WorldTick <= 10 || world.WorldTick - captureStageLineTick < 250 || s.Sum() == 0 || !OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				return;

			Log.Write("debug", $"ENG-COMMIT-STAGE-01 seat={player.InternalName} tick={world.WorldTick} note_wait={s[4]} validate={s[0] - s[4]} no_potential={s[1]} vet={s[2]} lease={s[3]} no_craft={s[5]} accepted={s[6]}" +
				$" note={(handoffCraft.Waiting ? "waiting" : handoffCraft.Holding ? "holding" : "none")} note_type={handoffCraft.Type ?? "-"} built={handoffCraft.Built}");
			Array.Clear(s);
			captureStageLineTick = world.WorldTick;
		}
#endif

		// Once per mission update: take a free craft that was missed, end the note for one of its reasons, or renew the lease of the kept craft.
		void HandoffCraftUpkeep(IBot bot)
		{
#if CAMEO_DEV_LOGGING
			CaptureStageLineDev();
#endif
			if (!handoffCraft.Live)
				return;

			if (!HandoffCraftOn)
			{
				HandoffCraftEnd(true);
				return;
			}

			if (handoffCraft.Waiting)
				foreach (var a in world.ActorsHavingTrait<Cargo>())
					if (HandoffCraftTake(a))
						break;

			// The production request behind the note ends after ProductionRequestCooldown. If nothing of the type is on order then, the note
			// would wait for a craft nobody builds: it ends, and the next refused hand-off asks again.
			if (handoffCraft.RequestOver(world.WorldTick, Info.ProductionRequestCooldown))
			{
				var unitBuilder = requestUnitProduction?.FirstEnabledTraitOrDefault();
				var pending = unitBuilder != null ? CountPendingProduction(bot, unitBuilder, handoffCraft.Type) : 0;
				if (handoffCraft.NothingOnOrder(world.WorldTick, Info.ProductionRequestCooldown, pending))
				{
					HandoffCraftEnd(true);
					return;
				}
			}

			var craft = handoffCraft.Holding ? world.GetActorById(handoffCraft.Craft) : null;
			if (craft != null && transportReservations.ContainsKey(craft))
			{
				// A run took the craft: its mission owns the lease now.
				handoffCraft.End();
				return;
			}

			var target = world.GetActorById(handoffCraft.Target);
			var reason = handoffCraft.Ended(world.WorldTick,
				!IsValidPassenger(world.GetActorById(handoffCraft.Engineer)),
				!IsValidCaptureTarget(target),
				target != null && Array.IndexOf(world.Players, target.Owner) != handoffCraft.TargetOwner,
				!IsLiveOwnedTransport(craft));
			if (reason != null)
			{
				HandoffCraftEnd(true);
				return;
			}

			if (handoffCraft.Holding &&
				!BotMissionLease.Renew(BotUnitLeases.Of(player), craft, LeaseOwner, BotLeasePurpose.Mission, Info.TransportLeaseTicks))
				HandoffCraftEnd(false);
		}

		// The note ends; a kept craft that no run took goes back to normal use at once.
		void HandoffCraftEnd(bool release)
		{
			if (release && handoffCraft.Holding)
			{
				var craft = world.GetActorById(handoffCraft.Craft);
				if (craft != null && !craft.Disposed && !transportReservations.ContainsKey(craft))
					BotMissionLease.EndExact(BotUnitLeases.Of(player), craft, LeaseOwner, BotLeasePurpose.Mission);
			}

			handoffCraft.End();
		}

		// ENGINEER-HANDOFF-FREE-STAMP-01: a craft a capture run could take now. The same live tests as FindAvailableTransports, without the expansion rule.
		bool AvailabilityFree(Actor a, IBotUnitLeases leases)
		{
			if (!IsConfiguredTransportType(a.Info.Name) || transportReservations.ContainsKey(a) || BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner))
				return false;

			var cargo = a.TraitOrDefault<Cargo>();
			return cargo != null && !cargo.IsTraitDisabled && cargo.IsEmpty();
		}

		bool IsConfiguredTransportType(string type)
		{
			return Info.AirTransportTypes.Contains(type) ||
				Info.GroundTransportTypes.Contains(type) ||
				Info.LandingCraftTypes.Contains(type);
		}

		bool IsLiveOwnedTransport(Actor actor)
		{
			return actor != null && !actor.Disposed && actor.IsInWorld && !actor.IsDead && actor.Owner == player &&
				IsConfiguredTransportType(actor.Info.Name);
		}

		// ---- CAMEO-LOCAL: ENGDROP ----------------------------------------------------------------------------------------------
		int runGeneration;

		static string RunIdentity(TransportMission mission) => mission.RunMissionId + "#" + mission.RunGeneration;

		/// <summary>The run's hard exclusion geometry against one planned craft: the pickup-to-drop flight (aircraft) and the drop and every
		/// target point (any craft). Violation is a refusal, with no permissive fallback.</summary>
		bool ConstraintsAllow(TransportMission mission, Actor transport, TransportPlan plan)
		{
			var constraints = mission.Constraints;
			if (constraints == null || constraints.Zones.Count == 0)
				return true;

			var air = Info.AirTransportTypes.Contains(transport.Info.Name);
			var map = world.Map;
			var pickup = map.CenterOfCell(plan.PickupTransportCell);
			var drop = map.CenterOfCell(plan.DropTransportCell);
			if (constraints.RejectsPoint(drop, air) || constraints.RejectsSegment(transport.CenterPosition, pickup, air) ||
				constraints.RejectsSegment(pickup, drop, air))
				return false;

			foreach (var leg in AllLegs(mission))
				if (constraints.RejectsPoint(leg.Target.CenterPosition, air))
					return false;

			return true;
		}

		/// <summary>ENGDROP readiness: could an EXISTING craft start this run now? Mirrors the admission checks and the craft search, and never
		/// reserves, leases, orders, requests production or draws a random number (the route memo is the only state it touches).</summary>
		bool CanStartConstrainedRun(IReadOnlyList<Actor> passengers, IReadOnlyList<Actor> targets, DropConstraints constraints) =>
			FindStartableCraft(passengers, targets, constraints, out _, out _);

		/// <summary>ENGDROP: the first existing craft whose plan starts this run now (admission checks, craft search, constraints); no side effects.</summary>
		bool FindStartableCraft(IReadOnlyList<Actor> passengers, IReadOnlyList<Actor> targets, DropConstraints constraints,
			out Actor craft, out TransportPlan craftPlan)
		{
			craft = null;
			craftPlan = default;
			using var captureScopeEnd = captureScope.Begin(Info.CaptureRequestScope); // ENGINEER-TRANSPORT-COST-01: no effect inside an open request
			if (passengers == null || targets == null || passengers.Count == 0 || passengers.Count != targets.Count)
				return false;

			for (var i = 0; i < passengers.Count; i++)
				if (!IsValidPassenger(passengers[i]) || !IsValidCaptureTarget(targets[i]) || missions.ContainsKey(passengers[i]) ||
					!IsMissionCompatibleTransportRequest(passengers[i], targets[i]) || IsWaitingTransportPairCoolingDown(passengers[i], targets[i]))
					return false;

			if (missions.Values.Distinct().Count() >= Info.MaximumActiveMissions)
				return false;

			// ENG_COST_REST_01: both walks see the same owned actors during this probe.
			// Share the type index only. Each walk still asks about leases, reservations and cargo.
			ILookup<string, Actor> byType = null;
			if (!PotentialWithLookup(passengers[0], targets[0], landPathAvailable: true, reusableRoundTrip: false, out var existing, captureCommit: false, ref byType) || existing != null)
				return false;

			var legs = new List<(Actor Passenger, Actor Target)>();
			for (var i = 0; i < passengers.Count; i++)
				legs.Add((passengers[i], targets[i]));

			var probe = new TransportMission(legs[0].Passenger, legs[0].Target, landPathAvailable: true, world.WorldTick, reusableRoundTrip: false)
			{
				RunLegs = legs,
				Constraints = constraints
			};

			var planningPass = new PassengerTargetProofPlanningPass(PreferredTransportTypesFor(probe));
			foreach (var type in planningPass.OrderedCandidateTypes)
			{
				if (!IsConfiguredTransportType(type))
					continue;

				foreach (var transport in FindAvailableTransports(type, ref byType))
					if (TryGetCachedOrPlanTransport(probe, transport, planningPass, out var plan) && ConstraintsAllow(probe, transport, plan))
					{
						craft = transport;
						craftPlan = plan;
						return true;
					}
			}

			return false;
		}

		/// <summary>ENGDROP: the journey this craft will actually make for this plan, as a polyline of cells: air craft - current position, then the
		/// bounded RiskModel corridor (detour waypoint included) to the pickup and on to the drop; ground and naval craft - the risk-aware path cells
		/// to the pickup and on to the drop, from the same path finder and cost the mission uses. Null when no route can be planned now.</summary>
		List<CPos> PlanJourney(Actor transport, TransportPlan plan)
		{
			var from = transport.Location;
			var route = new List<CPos> { from };
			if (IsAirTransport(transport))
			{
				if (!Info.EnableAirTransportRiskRouting)
				{
					route.Add(plan.PickupTransportCell);
					route.Add(plan.DropTransportCell);
					return route;
				}

				if (!TryPlanBoundedAirCorridor(transport, from, plan.PickupTransportCell, out var toPickup) ||
					!TryPlanBoundedAirCorridor(transport, plan.PickupTransportCell, plan.DropTransportCell, out var toDrop))
					return null;

				route.AddRange(toPickup);
				route.AddRange(toDrop);
				return route;
			}

			var mobile = transport.TraitOrDefault<Mobile>();
			if (mobile == null || mobile.PathFinder is not PathFinder pathFinder)
				return null;

			var role = TransportRiskRole(transport);
			int CustomCost(CPos cell) => riskModelService.GetPathCost(transport, cell, role, FransRiskTolerance.Cautious);
			foreach (var (a, b) in new[] { (from, plan.PickupTransportCell), (plan.PickupTransportCell, plan.DropTransportCell) })
			{
				if (a == b)
					continue;

				var path = pathFinder.FindPathToTargetCell(transport, [a], b, BlockedByActor.Immovable, CustomCost, laneBias: false);
				if (path == null || path.Count == 0)
					return null;

				route.AddRange(path.AsEnumerable().Reverse());
			}

			return route;
		}

		/// <summary>ENGDROP Trigger A: the planned journey of the first startable existing craft, refused when any air leg crosses an anti-air zone.</summary>
		bool TryPlanConstrainedRoute(IReadOnlyList<Actor> passengers, IReadOnlyList<Actor> targets, DropConstraints constraints, out IReadOnlyList<CPos> route)
		{
			route = null;
			if (!FindStartableCraft(passengers, targets, constraints, out var craft, out var plan))
				return false;

			var journey = PlanJourney(craft, plan);
			if (journey == null || journey.Count == 0)
				return false;

			if (constraints != null && IsAirTransport(craft))
			{
				var map = world.Map;
				for (var i = 1; i < journey.Count; i++)
					if (constraints.RejectsSegment(map.CenterOfCell(journey[i - 1]), map.CenterOfCell(journey[i]), air: true))
						return false;
			}

			route = journey;
			return true;
		}

		/// <summary>ENGDROP RequestAbort: idempotent, current owner and generation only. A loaded run takes the existing safe RETREAT path
		/// (which unloads and hands the engineers back once); a run still boarding is ended and released at once.</summary>
		bool AbortRun(IBot bot, string runIdentity, Actor passenger, string reason)
		{
			TransportMission mission = null;
			var known = bot != null && passenger != null && !string.IsNullOrEmpty(runIdentity) && missions.TryGetValue(passenger, out mission);
			var isRun = known && mission.IsRunMission;
			var step = TransportAbortRules.Decide(known, isRun, isRun && mission.AbortRequested, isRun && RunIdentity(mission) == runIdentity,
				isRun && (mission.State == MissionState.Retreat || mission.State == MissionState.Handoff), isRun && AnyRunPassengerLoaded(mission));
			if (step == TransportAbortStep.Refuse)
				return false;

			mission.AbortRequested = true;
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				FransBotLog.BotDebug(world, "{0}: capture RUN {1} abort requested by its owner: {2}.", player, mission.RunMissionId, reason);
			if (step == TransportAbortStep.Retreat)
				BeginRetreat(bot, mission, "owner abort: " + reason);
			else
				EndRunMission(bot, mission, BotMissionAttemptState.Released, "aborted");

			return true;
		}

		bool IsValidPassenger(Actor actor)
		{
			return actor != null && !actor.Disposed && !actor.IsDead && actor.Owner == player &&
				Info.PassengerTypes.Contains(actor.Info.Name) &&
				(actor.IsInWorld || actor.TraitOrDefault<Passenger>()?.Transport != null);
		}

		bool IsValidCaptureTarget(Actor actor)
		{
			if (actor == null || actor.Disposed || !actor.IsInWorld || actor.IsDead)
				return false;

			var relationship = player.RelationshipWith(actor.Owner);
			return PlayerRelationship.Enemy.HasRelationship(relationship) ||
				PlayerRelationship.Neutral.HasRelationship(relationship);
		}
	}

	/// <summary>
	/// ENG-T provider arm: neutral stand-in when no FransRiskModelBotModule is armed (genericbot).
	/// Every cell/route scores zero risk — never preferred-boosted, never critical — so routing
	/// falls back to native pathfinding with the planners' own fog-visible checks intact. It
	/// grants NO information: the absence of a risk model is honest degradation, not omniscience.
	/// </summary>
	sealed class NullFransRiskModelService : IFransRiskModelService
	{
		public static readonly NullFransRiskModelService Instance = new();

		static readonly FransRiskAssessment Neutral =
			new(0, 0, 0, 0, 0, 0, false, 0, 0, 0, 0, int.MaxValue);

		static readonly FransRouteRiskAssessment NeutralRoute =
			new(0, 0, 0, 0, default, 0, int.MaxValue);

		NullFransRiskModelService() { }

		public FransRiskAssessment EvaluateCell(Actor subject, CPos cell, FransRiskRole role, FransRiskTolerance tolerance) => Neutral;
		public FransRiskAssessment EvaluateImmediateRisk(Actor subject, CPos cell, FransRiskRole role, FransRiskTolerance tolerance) => Neutral;
		public FransRiskAssessment EvaluateStrategicCell(CPos cell, FransRiskRole role, FransRiskTolerance tolerance) => Neutral;
		public FransExpansionExposureAssessment EvaluateExpansionExposure(CPos cell) =>
			new(FransExpansionExposureLevel.Safe, 0, 0, 0, 0, 0);
		public FransRouteRiskAssessment EvaluateRoute(Actor subject, IReadOnlyList<CPos> path, FransRiskRole role, FransRiskTolerance tolerance) => NeutralRoute;
		public FransRouteRiskAssessment EvaluateDirectRoute(Actor subject, CPos from, CPos to, FransRiskRole role, FransRiskTolerance tolerance) => NeutralRoute;
		public int GetPathCost(Actor subject, CPos cell, FransRiskRole role, FransRiskTolerance tolerance) => 0;
		public T ExecuteWithPreparedPathCost<T>(Actor subject, FransRiskRole role, FransRiskTolerance tolerance,
			Func<Func<CPos, int>, T> synchronousSearch) => synchronousSearch(_ => 0);
		public void ReportRiskIncident(FransRiskRole role, CPos center, int riskScore, int radiusCells, int durationTicks) { }
		public void ReportGlobalRiskIncident(CPos center, int riskScore, int radiusCells, int durationTicks) { }
		public int SnapshotWorldTick => 0;
		public int RiskRevision => 0;
	}
}
