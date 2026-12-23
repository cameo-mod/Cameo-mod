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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("CYCLING-COUNTER-01: use observed withdrawal speed and prefer stationary fire over chasing a wounded unit.")]
		public readonly bool CyclingCounter = false;

		[Desc("Maximum observed target HP in permille for a stationary handoff.")]
		public readonly int CyclingWithdrawHpPermille = 350;
	}

	// Only the currently observed focus candidates enter this table. Never retain enemy actors.
	internal sealed class CyclingVisit
	{
		const int Capacity = 4 * TargetPrioAllocator.MaxTargets;
		Dictionary<uint, WPos> previous = new(Capacity);
		Dictionary<uint, WPos> current = new(Capacity);
		readonly Dictionary<uint, (int Speed, int Hp, bool Leaving, bool Repeated)> motion = new(Capacity);
		readonly Dictionary<uint, (uint Target, int Group, int Band)> restricted = new(TargetPrioAllocator.MaxShooters);
		readonly uint[] stationary = new uint[TargetPrioAllocator.MaxShooters];
		readonly int[] pursuit = new int[TargetPrioAllocator.MaxShooters];
		int previousTick = -1;
		int observationGap;

		internal bool Fresh(uint id, int horizon) => Active && observationGap > 0 && observationGap <= horizon && motion.TryGetValue(id, out var sample) && sample.Repeated;
		int threshold;
		bool complete;

		internal bool Active { get; private set; }
		internal int Masked, Unreachable;
#if CAMEO_DEV_LOGGING
		internal int Releases, Substitutions, Deferred;
		internal bool OverCapacity;
#endif

		internal static int ClosingTicks(int gap, int speed, int withdrawal)
		{
			if (gap <= 0)
				return 0;

			if (speed <= withdrawal)
				return int.MaxValue;

			var closing = speed - withdrawal;
			return 1 + (gap - 1) / closing;
		}

		internal static int Band(int hp, int limit) =>
			hp > limit - 50 && hp <= limit ? -1 : hp > limit && hp <= limit + 50 ? 1 : 0;

		internal void Start()
		{
			if (!complete)
			{
				previous.Clear();
#if CAMEO_DEV_LOGGING
				SampleSide = 0;
				Own = null;
#endif
			}

			complete = false;
			Active = false;
			motion.Clear();
			current.Clear();
			restricted.Clear();
			Masked = Unreachable = 0;
#if CAMEO_DEV_LOGGING
			Releases = Substitutions = Deferred = 0;
			OverCapacity = false;
#endif
		}

		internal void Observe(uint id, WPos position, WPos centre, int now, int hp)
		{
			var delta = 0;
			var repeated = previous.TryGetValue(id, out var old) && now > previousTick;
			if (repeated)
			{
				delta = (position - centre).HorizontalLength - (old - centre).HorizontalLength;
			}

			current[id] = position;
			motion[id] = (delta > 0 ? delta / (now - previousTick) : 0, hp, delta > 0, repeated);
		}

		internal void Prepare(List<Actor> targets, WPos centre, int now, int limit)
		{
			if (targets.Count > Capacity)
			{
#if CAMEO_DEV_LOGGING
				OverCapacity = true;
#endif
				return;
			}

			foreach (var target in targets)
			{
				var h = target.TraitOrDefault<IHealth>();
				var hp = h == null || h.MaxHP <= 0 ? -1 : (int)(1000L * h.HP / h.MaxHP);
				Observe(target.ActorID, target.CenterPosition, centre, now, hp);
			}

			FinishObservations(now, limit);
		}

		internal void FinishObservations(int now, int limit)
		{
			threshold = limit;
			(previous, current) = (current, previous);
			observationGap = now - previousTick;
			previousTick = now;
			complete = Active = true;
		}

		internal int Speed(uint target) => motion.TryGetValue(target, out var m) ? m.Speed : 0;

		internal void BeginGroup(int count)
		{
			Array.Clear(stationary, 0, count);
			Array.Fill(pursuit, -1, 0, count);
		}

		internal bool Allows(uint shooter, uint target) =>
			!MaskedTarget(shooter, out var refused) || refused != target;

		internal void Pair(int i, int j, bool inRange, bool previousTarget)
		{
			if (inRange)
				stationary[i] |= 1u << j;
			else if (previousTarget)
				pursuit[i] = j;
		}

		// At most 24 target bits per group. Only the previous target can be masked.
		internal void Filter(int i, int group, TargetPrioAllocator alloc)
		{
			var j = pursuit[i];
			if (j < 0 || stationary[i] == 0 || !Restrict(alloc.ShooterId[i], alloc.TargetId[j], group))
				return;

			alloc.Volley[TargetPrioAllocator.Pair(i, j)] = 0;
		}

		// The longer secondary horizon can make a pair viable for the first time.
		internal void FilterSecondary(int i, TargetPrioSecondary sec, int evaluated)
		{
			var j = pursuit[i];
			// Only complete rows qualify. No-need targets and exhausted quota leave the secondary row partial.
			if (j < 0 || evaluated != sec.TargetCount)
				return;

			var group = sec.TargetGroup[j];
			uint alternatives = 0;
			for (var k = 0; k < evaluated; k++)
				if (sec.TargetGroup[k] == group && (stationary[i] & (1u << k)) != 0)
					alternatives |= 1u << k;

			if (alternatives == 0 || !Restrict(sec.ShooterId[i], sec.TargetId[j], group))
				return;

			sec.Volley[TargetPrioSecondary.Pair(i, j)] = 0;
		}

		bool Restrict(uint shooter, uint target, int group)
		{
			if (!motion.TryGetValue(target, out var m) || !m.Leaving || m.Hp < 0)
				return false;

			var band = Band(m.Hp, threshold);
			if (m.Hp > threshold)
			{
				if (band > 0)
					restricted[shooter] = (target, -1, band);

				return false;
			}

			restricted[shooter] = (target, group, band);
			Masked++;
			return true;
		}

		internal void CannotClose(uint shooter, uint target) => restricted[shooter] = (target, -2, 0);

		internal bool Release(uint shooter, out uint target)
		{
			var found = restricted.TryGetValue(shooter, out var r);
			target = r.Target;
			return found && r.Group != -1;
		}

		internal bool MaskedTarget(uint shooter, out uint target)
		{
			var found = restricted.TryGetValue(shooter, out var row);
			target = row.Target;
			return found && row.Group >= 0;
		}

#if CAMEO_DEV_LOGGING
		// One sample per continuous engagement. A missing observation censors the sample.
		internal bool Sampled;
		internal int SampleSide;
		internal uint Original, Chosen;
		internal Actor Own;
		internal long EnemyValue, OwnValue;

		internal static long RemainingValue(Actor a)
		{
			var h = a.TraitOrDefault<IHealth>();
			return h == null || h.MaxHP <= 0 ? 0 : (long)(a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0) * h.HP / h.MaxHP;
		}

		internal void Record(Actor shooter, Actor target, Actor prior)
		{
			if (!restricted.TryGetValue(shooter.ActorID, out var r))
				return;

			if (r.Group >= 0)
				Substitutions++;

			if (r.Band == 0 || prior == null || prior.ActorID != r.Target || (r.Band > 0) != (prior == target))
				return;

			if (Sampled)
			{
				if (SampleSide != r.Band)
				{
					SampleSide = 0;
					Own = null;
				}

				return;
			}

			Sampled = true;
			SampleSide = r.Band;
			Original = prior.ActorID;
			Chosen = target.ActorID;
			Own = shooter;
			EnemyValue = RemainingValue(target);
			OwnValue = RemainingValue(shooter);
		}
#endif
	}

	public partial class SquadManagerBotModuleCA
	{
		const string CyclingKey = "tactics.cycling.withdraw_hp_permille";
		AblationLatch ablateCycling;
		bool CyclingOn => Info.CyclingCounter && !ablateCycling.Off(Player, AblationIds.CyclingCounter);
	}

#if CAMEO_DEV_LOGGING
	public partial class SquadManagerBotModuleCA : IBotLearnSignals
	{
		double cyclingMaskValue, cyclingPursuitValue;
		int cyclingMaskCount, cyclingPursuitCount;

		void CyclingCredit(CyclingVisit visit, List<Actor> observed)
		{
			if (visit.SampleSide == 0)
				return;

			var side = visit.SampleSide;
			visit.SampleSide = 0;
			var own = visit.Own;
			visit.Own = null;
			if (visit.EnemyValue <= 0 || visit.OwnValue <= 0 || !own.IsDead && !own.IsInWorld)
				return;

			Actor chosen = null;
			var originalVisible = false;
			foreach (var actor in observed)
			{
				if (actor.ActorID == visit.Original)
					originalVisible = true;

				if (actor.ActorID == visit.Chosen)
					chosen = actor;
			}

			if (!originalVisible || chosen == null)
				return;

			// Conservative observed damage exchange at the next visit. No kill inferred from absence.
			var dealt = Math.Max(0, visit.EnemyValue - CyclingVisit.RemainingValue(chosen));
			var lost = own.IsDead ? visit.OwnValue : Math.Max(0, visit.OwnValue - CyclingVisit.RemainingValue(own));
			var value = (double)(dealt - lost) / (visit.EnemyValue + visit.OwnValue);
			if (side < 0)
			{
				cyclingMaskValue += value;
				cyclingMaskCount++;
			}
			else
			{
				cyclingPursuitValue += value;
				cyclingPursuitCount++;
			}
		}

		public void CollectLearnSignals(in LearnGameEnd end, ICollection<LearnSignal> into)
		{
			if (!IsTraitDisabled && waveChannel != null)
				waveProof.Collect(end, into, CameoTelemetry.Enabled(World) ? Player.InternalName : null);

			// SIG-RAID-01: the nine raid knobs (frozen in the registry until their rows are seen in a game).
			if (!IsTraitDisabled)
				RaidLearnCollect(end, into);

			// SIG-FIGHT-01: the engage line's end row; its signal is handed over only when the hold is lifted (FightSignalHeld).
			if (!IsTraitDisabled)
				FightCollect(end, into);

			if (IsTraitDisabled || !Info.CyclingCounter || cyclingMaskCount == 0 || cyclingPursuitCount == 0)
				return;

			var delta = cyclingMaskValue / cyclingMaskCount - cyclingPursuitValue / cyclingPursuitCount;
			into.Add(new LearnSignal(CyclingKey, delta / 2));
		}

		internal void CyclingSummary(CyclingVisit visit)
		{
			if (DecisionLogOn && visit != null && (visit.Active || visit.OverCapacity))
				decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
					.Int("seat", DecisionSeat).Str("topic", "cycling_counter")
					.Bool("over_capacity", visit.OverCapacity)
					.Int("unreachable", visit.Unreachable).Int("masked", visit.Masked)
					.Int("safe_release", visit.Releases).Int("substitutions", visit.Substitutions).Int("deferred", visit.Deferred));
		}
	}
#endif
}
