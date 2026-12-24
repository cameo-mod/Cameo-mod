#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// REF2-FIRST-HOLD-02: the queue side, asked from Ref2Holds, so every admission path that offers a building passes it. See Ref2Hold02.
	partial class BaseBuilderQueueManagerCA
	{
		int ref2Hold02Tick = -1;
		bool ref2Hold02Wanted;
		int ref2Hold02Count;

		// The condition, once per tick per queue manager (the walk asks for every candidate). Every input is player-wide: a refinery buildable in ANY building queue counts,
		// so every queue manager gets the same answer and a queue that cannot build a refinery itself neither spends the money nor clears the shared clock.
		bool Ref2Hold02WantedNow()
		{
			var now = world.WorldTick;
			if (ref2Hold02Tick == now)
				return ref2Hold02Wanted;

			ref2Hold02Tick = now;
			ActorInfo refinery = null;
			foreach (var name in baseBuilder.Info.RefineryTypes)
			{
				if (Ref2BuildableInAnyQueue(name) && world.Map.Rules.Actors.TryGetValue(name, out var candidate))
				{
					refinery = candidate;
					break;
				}
			}

			ref2Hold02Count = baseBuilder.RefineryCountWithQueued();
			var law = baseBuilder.RefineryLawProvider();
			ref2Hold02Wanted = Ref2Hold02.Wanted(true, ref2Hold02Count, refinery != null, refinery != null && baseBuilder.HasMaxRefineriesFor(refinery),
				law != null && law.UnclaimedAnchorsInReach > 0, AIUtils.CountActorByCommonName(baseBuilder.ConstructionYardBuildings) > 0,
				CashLedger.Bank(playerResources), refinery != null ? ValuedCost(refinery) : 0);
			return ref2Hold02Wanted;
		}

		// Never held: refinery, power, defence, the first barracks or factory; and the two USER exemptions of 11-26 (TECH radar, RUSH 2nd or later production).
		bool Ref2Hold02Free(ActorInfo info)
		{
			var b = baseBuilder.Info;
			var firstCopy = (b.BarracksTypes.Contains(info.Name) && OwnedOrQueuedCount(b.BarracksTypes) == 0)
				|| (b.VehiclesFactoryTypes.Contains(info.Name) && OwnedOrQueuedCount(b.VehiclesFactoryTypes) == 0);
			if (Ref2Hold02.Exempt(b.RefineryTypes.Contains(info.Name), b.PowerTypes.Contains(info.Name), b.DefenseTypes.Contains(info.Name), firstCopy))
				return true;

			var isProduction = b.ProductionTypes.Contains(info.Name);
			return Ref2Hold02.PersonalityExempt(IsRadarProvider(info), isProduction, isProduction ? Ref2RoleCount(info.Name) : 0, Ref2Personality());
		}

		// The decision: asked on the admission paths only. Starts and clears the shared clock and reads the learned ceiling.
		bool Ref2Hold02Holds(ActorInfo info)
		{
			if (!baseBuilder.Ref2Hold02Armed)
				return false;

			if (!Ref2Hold02WantedNow())
			{
				baseBuilder.Ref2Hold02Since = -1;
				return false;
			}

			if (Ref2Hold02Free(info))
				return false;

			var now = world.WorldTick;
			baseBuilder.Ref2Hold02Since = Ref2Hold02.Since(baseBuilder.Ref2Hold02Since, true, now);
			var held = Ref2Hold02.Holds(true, false, baseBuilder.Ref2Hold02Since, now, baseBuilder.Ref2Hold02CeilingTicks());
			Ref2Observed(held ? "held_hold02" : "hold02_ceiling_pass", info.Name, ref2Hold02Count);
			return held;
		}

		// The report (QueueBusyLogEmpty runs only while the decision log is on): repeats this tick's decision and changes nothing.
		// No condition is computed, no clock is started or cleared, no knob is read, no row is written. Without a decision this tick the answer is "not held".
		bool Ref2Hold02Peek(ActorInfo info)
		{
			return baseBuilder.Ref2Hold02Armed && ref2Hold02Tick == world.WorldTick && ref2Hold02Wanted && !Ref2Hold02Free(info)
				&& Ref2Hold02.Holds(true, false, baseBuilder.Ref2Hold02Since, world.WorldTick, baseBuilder.Ref2Hold02LastCeiling);
		}
	}
}
