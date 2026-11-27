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
using System.Linq;
using OpenRA.Traits;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace OpenRA.Mods.Common.Traits
{
	/// <summary>
	/// Small coordination surface used by FransUnitBuilder and FransMcvExpansionManager.
	/// It replaces the older opening-only coordination service.
	/// </summary>
	public interface IFransBaseBuilderService
	{
		bool AllowAutomaticHarvesterDemand { get; }
		bool AllowExpansionMcvProduction { get; }
		bool PauseOrdinaryVehicleProduction { get; }
		bool PauseOrdinaryInfantryProduction { get; }
		bool OpeningComplete { get; }
		bool OpeningMcvCompleted { get; }
		bool OpeningLocked { get; }
		bool ReadyForFirstExpansionRefineryPrebuild { get; }
		CPos? StrategicForwardTarget { get; }
		CPos StrategicBaseCenter { get; }
		void CaptureExistingProductionForExpansionLock();
		void DrainExistingProductionForExpansionLock(IBot bot);
		bool HasExpansionLockDrainOwnership(Actor queueActor);
		bool TryGetSecureFootholdProduction(CPos securePoint, out Actor production);
		bool TryGetStrategicDefenseQueueRequest(out string actorType);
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

	/// <summary>
	/// Read-only expansion ownership signal for other planners that share production
	/// queues. It exposes state, not strategy: consumers may yield while the MCV
	/// operation owns expansion progression without inspecting its internal stage.
	/// </summary>
	public interface IFransExpansionStateService
	{
		int DesiredPermanentConstructionYards { get; }
		bool CanAcquireConstructionYardSlot { get; }
		bool FirstExpansionRefinerySuspendedForInfrastructure { get; }
		bool MissionCriticalNavalAccessRequired { get; }
		bool NavalCapabilityDemandActive { get; }
		bool NavalProductionOpportunityAvailable { get; }
		bool FirstExpansionRefineryPrebuildAllowed { get; }
		int ProtectedFirstExpansionRefineryRemainingCost { get; }
		bool CriticalMcvProductionDemandActive { get; }
		bool PioneerAirScoutDemandActive { get; }
		IReadOnlyList<CPos> SecureRequiredExpansionObjectives { get; }
		IReadOnlyList<CPos> ReconRequiredExpansionObjectives { get; }
		bool TryGetPioneerReconObjectiveNear(CPos referenceCell, out CPos objectiveCell);
		bool TryGetActiveExpansionReservation(out CPos objective, out CPos deployCell, out uint mcvActorId, out int reservationTick);
		bool TryGetMcvDeployRightOfWay(out CPos center, out int radius);
		bool TryGetNavalProductionLocation(string actorType, out CPos location);
	}

	/// <summary>Read-only state exposed to production/base modules. It does not issue orders.</summary>
	public interface IFransGroundCommanderService
	{
		bool TryGetGroundDemandPoint(out CPos objective, out FransCommanderOrder order, out int startedWorldTick);
		IReadOnlyList<CPos> GetGroundRegroupPoints();
		bool IsGroundCombatUnitOwned(Actor actor);
		bool IsGroundCombatActorType(string actorType);
		bool IsGroundVehicleCombatUnitOwned(Actor actor);
		bool IsGroundCombatUnitMissionCommitted(Actor actor);
		bool IntersectsGroundStagingReservation(CPos topLeft, int width, int height);
	}

	public interface IFransOreEconomyService
	{
		int VisibleMineCount { get; }
		int ResourceControlRadius { get; }
		IReadOnlyList<CPos> UnpairedMineLocations { get; }
	}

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
	}
}
