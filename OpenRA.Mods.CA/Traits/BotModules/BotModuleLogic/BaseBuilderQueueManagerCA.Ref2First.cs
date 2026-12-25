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

namespace OpenRA.Mods.CA.Traits
{
	// REF2-FIRST-01 (USER BINDING 11-26, Opus rulings; one switch Info.Ref2First, rows ref2_before_radar, ref2_before_prod2, ref2_floor). The one precedence gate of the second refinery:
	// while ref2 is due (Ref2First.Due) a NEW radar provider (TECH exempt) or a 2nd or later production building of a role (RUSH exempt) is not offered, and ref2 outranks the refinery
	// interval wait (not the first-war-factory wait). Nothing in flight is cancelled. The planner (ExpansionPlannerBotModule.EcoFloorLift) lifts the zone cap while fewer than two own
	// refineries stand, which is what makes a reachable field claimable for ref2 even where the law says adequate.
	partial class BaseBuilderQueueManagerCA
	{
		int ref2DueTick = -1;
		bool ref2DueValue;
		HashSet<string> ref2AirRole;

		bool Ref2AnyArmed => baseBuilder.Ref2RadarArmed || baseBuilder.Ref2Prod2Armed || baseBuilder.Ref2FloorArmed;

		// Once per tick per queue manager; the module's DueSince / Finished latches are shared by every queue and written only on a change.
		bool Ref2Due(Func<string, bool> buildable)
		{
			var now = world.WorldTick;
			if (ref2DueTick == now)
				return ref2DueValue;

			ref2DueTick = now;
			ref2DueValue = ComputeRef2Due(buildable, now, false);
			return ref2DueValue;
		}

		// Row ref2_stall_release, the stall clock sample (Haiku FIX on 7611e2cb4, Opus ruling): once per bot visit, ahead of the queue managers' rotation, while the row is armed and the gate has not
		// finished (Ref2First.SampleWindow). Single writer of the clock: the module's BotTick calls it on one building manager; the pick-time evaluations (Ref2Due) never touch the clock. Cheap by
		// construction: two flag reads and one tick compare on most visits, one evaluation per Ref2First.SampleTicks ticks, loops over frozen sets instead of LINQ, one cached delegate.
		int ref2NextSample;
		Func<string, bool> ref2SampleBuildable;

		public void Ref2StallSample()
		{
			var now = world.WorldTick;
			if (now < ref2NextSample)
				return;

			if (!Ref2First.SampleWindow(baseBuilder.Ref2StallArmed, baseBuilder.Ref2Finished, baseBuilder.Ref2DueSince, now, baseBuilder.Info.Ref2FirstBoundTicks))
				return;

			ref2NextSample = now + Ref2First.SampleTicks;
			ref2SampleBuildable ??= Ref2BuildableInAnyQueue;
			ComputeRef2Due(ref2SampleBuildable, now, true);
		}

		// The sample asks the whole building side, not one queue: a refinery buildable in any building queue of the module counts (the pick-time path keeps its per-queue view).
		bool Ref2BuildableInAnyQueue(string name)
		{
			foreach (var category in baseBuilder.Info.BuildingQueues)
				foreach (var queue in AIUtils.FindQueues(player, category))
					foreach (var item in queue.BuildableItems())
						if (item.Name == name)
							return true;

			return false;
		}

		bool ComputeRef2Due(Func<string, bool> buildable, int now, bool sampleStall)
		{
			if (!Ref2AnyArmed)
				return false;

			var b = baseBuilder.Info;
			var count = baseBuilder.RefineryCountWithQueued();
			if (baseBuilder.Ref2Finished)
			{
				Ref2Observed("not_due", "finished", count);
				return false;
			}

			if (count >= Ref2First.RefineryTarget)
			{
				baseBuilder.Ref2Finished = true;
				Ref2Observed("not_due", "two_refineries", count);
				return false;
			}

			// Row ref2_stand_clock (b): DueSince restarts once, when refinery 1 first stands, so the outer bound counts from the refinery and not from an earlier due. Sampled like the stall clock.
			if (sampleStall && baseBuilder.Ref2StandClockArmed && !baseBuilder.Ref2StandSeen && AIUtils.CountActorByCommonName(baseBuilder.RefineryBuildings) > 0)
			{
				baseBuilder.Ref2StandSeen = true;
				if (baseBuilder.Ref2DueSince >= 0)
				{
					baseBuilder.Ref2DueSince = now;
					Ref2Observed("stand_restart", "refinery_stood|due_since_" + now, count);
				}
			}

			if (Ref2First.BoundExpired(baseBuilder.Ref2DueSince, now, b.Ref2FirstBoundTicks))
			{
				baseBuilder.Ref2Finished = true;
				Ref2Observed("bound_expired", "since_" + baseBuilder.Ref2DueSince, count);
				return false;
			}

			ActorInfo refinery = null;
			foreach (var name in b.RefineryTypes)
			{
				if (buildable(name) && world.Map.Rules.Actors.TryGetValue(name, out var info))
				{
					refinery = info;
					break;
				}
			}

			// The law counts the claimable anchors (the planner's cap lift makes a field with room claimable). Without a law provider there is no field verdict and no planner cap lift either,
			// so nothing can be claimed for ref2: no field = not due (Haiku FIX on REF2-FIRST-01; a hold for a refinery that cannot be placed would only delay the radar and the 2nd production).
			var law = baseBuilder.RefineryLawProvider();
			var fieldUnderCap = law != null && law.UnclaimedAnchorsInReach > 0;
			var maxed = refinery != null && baseBuilder.HasMaxRefineriesFor(refinery);
			var due = Ref2First.Due(true, false, count, refinery != null, maxed, fieldUnderCap);
			if (due && baseBuilder.Ref2DueSince < 0)
				baseBuilder.Ref2DueSince = now;

			// Row ref2_stall_release (Opus 11-26): ref2 is startable (due, and the first-war-factory wait is over) but no refinery has started within Ref2StallTicks: the downstream blocker is
			// not ours to wait for (claim, site, spacing, reach, a refinery-pick gate or cash), so the hold ends for good and the old order runs. The clock is consecutive startable SAMPLES (one per
			// Ref2First.SampleTicks ticks from Ref2StallSample, never from the pick-time path, so a not-startable spell cannot go unseen); the 3000-tick bound above stays the outer cap. A refinery
			// that starts makes the count reach two before this point, so the gate finishes through the two_refineries branch instead.
			if (sampleStall && baseBuilder.Ref2StallArmed)
			{
				var factoryBuildable = false;
				var factoryBanned = false;
				foreach (var factory in b.VehiclesFactoryTypes)
				{
					factoryBuildable |= buildable(factory);
					if (!factoryBanned)
						factoryBanned = NoSpaceBanned(factory);
				}

				var factoryOwnedOrQueued = baseBuilder.VehicleFactoryOwnedOrQueued();
				var factoryWaitReleased = RefineryFieldGateCA.FactoryWaitReleased(factoryBanned,
					baseBuilder.RefineryGateFactoryPlacementFailed, now, baseBuilder.RefineryGateFirstStoodTick, b.RefineryFactoryWaitTicks);
				var startable = Ref2First.Startable(due, factoryBuildable, factoryOwnedOrQueued, factoryWaitReleased);
				baseBuilder.Ref2StartableSince = Ref2First.StartableSince(baseBuilder.Ref2StartableSince, startable, now);
				if (baseBuilder.Ref2StandClockArmed)
				{
					var standing = AIUtils.CountActorByCommonName(baseBuilder.RefineryBuildings);
					var queueFree = refinery != null && Ref2FreeQueueFor(refinery.Name);
					var verdict = Ref2First.StallCountVerdict(due, standing > 0, startable, queueFree);
					baseBuilder.Ref2StallCounted = Ref2First.StallCountCredit(baseBuilder.Ref2StallCounted, baseBuilder.Ref2StallLastTick, baseBuilder.Ref2StallLastCounting, now);
					baseBuilder.Ref2StallLastTick = now;
					baseBuilder.Ref2StallLastCounting = verdict == Ref2First.CountingVerdict;
					if (Ref2First.CountedStallExpired(baseBuilder.Ref2StallCounted, b.Ref2StallTicks))
					{
						baseBuilder.Ref2Finished = true;

						// DEV only (the argument is compiled out with the call): the counted ticks and the release reason.
						Ref2Observed("stall_released",
							$"counted_{baseBuilder.Ref2StallCounted}|reason_counted|due_since_{baseBuilder.Ref2DueSince}|standing_{standing}|queued_{count - standing}",
							count);
						return false;
					}

					if (verdict != baseBuilder.Ref2StallVerdict)
					{
						baseBuilder.Ref2StallVerdict = verdict;
						Ref2Observed(verdict == Ref2First.CountingVerdict ? "stall_counting" : "stall_paused", verdict + "|counted_" + baseBuilder.Ref2StallCounted, count);
					}
				}

				if (!baseBuilder.Ref2StandClockArmed && Ref2First.StallExpired(baseBuilder.Ref2StartableSince, now, b.Ref2StallTicks))
				{
					baseBuilder.Ref2Finished = true;

					// DEV only (the argument is compiled out with the call): the verdict of the downstream blocker the V08G game must name.
					Ref2Observed("stall_released",
						$"startable_since_{baseBuilder.Ref2StartableSince}|due_since_{baseBuilder.Ref2DueSince}|eco_{lastRefineryEconomyVerdict}|anchors_{law?.UnclaimedAnchorsInReach}|standing_{AIUtils.CountActorByCommonName(baseBuilder.RefineryBuildings)}|queued_{count - AIUtils.CountActorByCommonName(baseBuilder.RefineryBuildings)}|factory_{(factoryOwnedOrQueued ? "owned" : factoryWaitReleased ? "released" : "none")}",
						count);
					return false;
				}
			}

			Ref2Observed(due ? "due" : "not_due", due ? "ref2_wanted" : refinery == null ? "refinery_not_buildable" : maxed ? "refinery_max" : "no_field_with_room", count);
			return due;
		}

		// REF2-FIRST-01 (row ref2_verdict), DEV only: compiled out of a release build together with its arguments; the observer dedupes. Nothing reads anything back.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void Ref2Observed(string verdict, string detail, int refineries)
		{
			foreach (var o in PickObservers)
				o.Ref2Verdict(player, world.WorldTick, verdict, detail, refineries, Category);
		}

		// Row ref2_stand_clock: the refinery can start now when a queue of a category in Info.BuildingQueues can build it and holds nothing queued. AllQueued is the queue's contents, a Ready building
		// included; AllItems is the catalogue of what the queue can ever produce and would never be empty. A queue that cannot build the refinery does not count (a disabled queue has no BuildableItems).
		// Defence is not a building category. Loops only: the sampler path runs this.
		bool Ref2FreeQueueFor(string name)
		{
			foreach (var category in baseBuilder.Info.BuildingQueues)
				foreach (var queue in AIUtils.FindQueues(player, category))
				{
					var canBuild = false;
					foreach (var item in queue.BuildableItems())
					{
						if (item.Name == name)
						{
							canBuild = true;
							break;
						}
					}

					var empty = true;
					foreach (var queued in queue.AllQueued())
					{
						empty = false;
						break;
					}

					if (canBuild && empty)
						return true;
				}

			return false;
		}

		string Ref2Personality()
		{
			if (!pipelinePersonalityResolved)
			{
				pipelinePersonality = player.PlayerActor.TraitsImplementing<IBotCurrentPersonality>().FirstOrDefault();
				pipelinePersonalityResolved = true;
			}

			return pipelinePersonality?.CurrentPersonality;
		}

		// The role of a production type: barracks, vehicle factory, naval yard, or the rest (air); the count is owned plus in production, as the opening order counts.
		int Ref2RoleCount(string name)
		{
			var b = baseBuilder.Info;
			if (b.BarracksTypes.Contains(name))
				return OwnedOrQueuedCount(b.BarracksTypes);

			if (b.VehiclesFactoryTypes.Contains(name))
				return OwnedOrQueuedCount(b.VehiclesFactoryTypes);

			if (b.NavalProductionTypes.Contains(name))
				return OwnedOrQueuedCount(b.NavalProductionTypes);

			ref2AirRole ??= BaseFix01CA.AirRole(b.ProductionTypes, b.BarracksTypes, b.VehiclesFactoryTypes, b.NavalProductionTypes, b.ConstructionYardTypes);
			return OwnedOrQueuedCount(ref2AirRole);
		}

		/// <summary>True = this NEW start is not offered now: a radar provider (row ref2_before_radar) or a 2nd or later production building (row ref2_before_prod2) while ref2 is due.</summary>
		bool Ref2Holds(ActorInfo info, Func<string, bool> buildable, bool observe = false)
		{
			// OPENING-ALL-FACTIONS-01: the opening ban is a new-start hold too; the three admission paths ask it here.
			if (OpeningBanHolds(info))
				return true;

			// REF2-FIRST-HOLD-02: with one refinery, a claimable field and a bank below the refinery price, the money stays for the refinery (own row, own exits).
			// observe = the report path (decision log only): it repeats the decision and changes nothing.
			if (observe ? Ref2Hold02Peek(info) : Ref2Hold02Holds(info))
				return true;

			if (!Ref2AnyArmed)
				return false;

			var isRadar = baseBuilder.Ref2RadarArmed && IsRadarProvider(info);
			var isProduction = baseBuilder.Ref2Prod2Armed && baseBuilder.Info.ProductionTypes.Contains(info.Name);
			if (!isRadar && !isProduction)
				return false;

			var due = Ref2Due(buildable);
			if (!due)
				return false;

			var personality = Ref2Personality();
			var heldRadar = Ref2First.HoldsRadar(due, isRadar, personality);
			var heldProd2 = !heldRadar && Ref2First.HoldsSecondProduction(due, isProduction, isProduction ? Ref2RoleCount(info.Name) : 0, personality);
			if (heldRadar || heldProd2)
				Ref2Observed(heldRadar ? "held_radar" : "held_prod2", info.Name, baseBuilder.RefineryCountWithQueued());

			return heldRadar || heldProd2;
		}

		// Row ref2_floor: a due ref2 passes the economy gate's interval wait (the first-war-factory wait and the first-copy yield are untouched; the yield applies from the third refinery on).
		bool Ref2OutranksInterval(IEnumerable<ActorInfo> buildableThings, int refineryCount)
		{
			// Row ref2_stand_clock (R2): while the stand clock is on, ref2_floor's interval bypass follows a radar or 2nd production hold, so a hold never waits for a refinery that the interval wait blocks.
			// Only when the floor row is off or ablated; the original guard below decides otherwise, as before. With the switch off this block is skipped.
			if (baseBuilder.Ref2StandClockArmed && !baseBuilder.Ref2FloorArmed && (baseBuilder.Ref2RadarArmed || baseBuilder.Ref2Prod2Armed))
			{
				var holdNames = new HashSet<string>(buildableThings.Select(a => a.Name));
				return Ref2First.OutranksIntervalWait(Ref2Due(holdNames.Contains), refineryCount);
			}

			if (!baseBuilder.Ref2FloorArmed)
				return false;

			var names = new HashSet<string>(buildableThings.Select(a => a.Name));
			return Ref2First.OutranksIntervalWait(Ref2Due(names.Contains), refineryCount);
		}
	}
}
