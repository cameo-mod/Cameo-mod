#region Copyright & License Information
/* Copyright OpenRA Developers and Contributors. See COPYING. */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{

	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("Give a hit squad or nearby idle-pool group a bounded response before normal orders resume.")]
		public readonly bool SquadFireEnabled = false;
		public readonly int SquadFireCooldownTicks = 150;
		public readonly int SquadFireEngagePercent = 100;
		public readonly int SquadFirePoolRadius = 6;
		public readonly int SquadFireRetreatStep = 4;
	}

	public partial class SquadManagerBotModuleCA : IWorldLoaded
	{
		const int FireResponseVisits = 8;
		const int FireResponseOrdersPerVisit = 4;
		const int FireHitLookups = 16;
		const int FireVisibleSearchRadius = 12;
		const int RepairHitHandoffWindow = 20; // Two REPAIR-USE B service intervals.
		const string FireCooldownKey = "squad_fire.cooldown_ticks";
		const string FireChoiceKey = "squad_fire.engage_percent";

		sealed class FireResponse
		{
			public SquadCA Squad;
			public TeamLeadGatherStateCA Gather;
			public GroundUnitsAttackMoveStateCA March;
			public UnseenPlan Unseen;
			public Dictionary<uint, (DutyHold Hold, object Squad)> GatherDuties;
			public Actor Victim;
			public Actor Attacker;
			public int HitTick;
			public int Start;
			public int Expiry;
			public UnitWposWrapper[] Members;
			public int Cursor;
			public readonly HashSet<Actor> Ordered = new();
			public CPos? ObservedShot;
			public int ObservedShotTick = -1;
			public int RetreatStep;
			public bool Engage;
		}

		readonly Dictionary<object, FireResponse> fireResponses = new();
		readonly Dictionary<Actor, FireResponse> fireUnits = new();
		readonly Dictionary<Actor, (int Tick, AttackInfo Hit)> fireHits = new();
		readonly Queue<Actor> fireHitQueue = new();
		readonly Queue<object> fireVisits = new();
		IBotLearnedKnobs fireKnobs;
		AblationLatch ablateSquadFire;
		VisibleShotMemory visibleShotMemory;

		bool SquadFireOn => Info.SquadFireEnabled && !ablateSquadFire.Off(Player, AblationIds.SquadFire);

		void IWorldLoaded.WorldLoaded(World world, WorldRenderer renderer)
		{
			if (Info.SquadFireEnabled)
				visibleShotMemory = VisibleShotMemory.AtLoad(world);
		}

		partial void NoteFireRepairHit(Actor unit);
		partial void TryFireRepairDispatch(SquadCA squad, Actor unit, ref bool dispatched);

		static bool FirePriorityAsset(Actor unit) => unit.Info.HasTraitInfo<HarvesterInfo>()
			|| unit.Info.HasTraitInfo<BuildingInfo>() || unit.Info.HasTraitInfo<BaseBuildingInfo>();

		int FireKnob(string key, int prior, int min, int max)
		{
			fireKnobs ??= Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			return RefineryLearn.Resolve(fireKnobs, key, prior, min, max);
		}

		// SQUAD-FIRE-ENEMY-01: both hit paths (squad fire and the repair queue) ask this.
		bool FireEnemyHit(AttackInfo hit) =>
			!DisguiseFools(hit.Attacker, Player.PlayerActor) &&
			SquadFireRulesCA.IsEnemyHit(hit.Attacker?.Owner is { } owner ? Player.RelationshipWith(owner) : null);

		void RecordFireHit(Actor victim, AttackInfo hit)
		{
			if (victim.Owner != Player || hit?.Damage == null || hit.Damage.Value <= 0 || !FireEnemyHit(hit) || FireUnitsOwn(victim) || fireHits.ContainsKey(victim))
				return;

			var context = BotHitContextCA.Current;
			var tick = context.VictimId == victim.ActorID && context.HitTick >= 0 ? context.HitTick : World.WorldTick;
			fireHits.Add(victim, (tick, hit));
			fireHitQueue.Enqueue(victim);
		}

		bool FireUnitsOwn(Actor unit) => fireUnits.TryGetValue(unit, out var response) && World.WorldTick < response.Expiry;

		bool FireTakeBlocks(Actor unit, ArmyDuty claimant, bool core) =>
			unit != null && FireUnitsOwn(unit) && SquadFireRulesCA.RankBlocks(claimant, core);

		bool FireSquadHeld(SquadCA squad, ArmyDuty claimant = ArmyDuty.StandaloneAttack) =>
			fireResponses.Count > 0 && squad.Units.Any(u => FireTakeBlocks(u.Actor, claimant, false));

		bool FireEligible(Actor unit, IBotUnitLeases leases) =>
			!unitCannotBeOrdered(unit) && unit.Owner == Player && !BotUnitLeases.IsClaimedByOther(leases, unit, LeaseOwner)
				&& !fireUnits.ContainsKey(unit) && (!dutyMap.TryGetValue(unit.ActorID, out var hold) || DutyStale(unit, hold)
					|| DutyArbiter.EffectiveRank(hold.Hold.Duty, hold.Hold.Core) >= ArmyDutyLedger.Rank(ArmyDuty.FireResponse));

		void FireResponseTick(IBot bot)
		{
			if (!SquadFireOn)
				return;

			var now = World.WorldTick;
			var leases = BotUnitLeases.Of(Player);
			var oldCount = Math.Min(FireResponseVisits, fireVisits.Count);
			for (var i = 0; i < oldCount; i++)
			{
				var key = fireVisits.Dequeue();
				if (!fireResponses.TryGetValue(key, out var response))
					continue;

				if (now >= response.Expiry || response.Squad is { IsValid: false } || !response.Members.Any(u => FireUnitsOwn(u.Actor)))
				{
					EndFireResponse(key, response);
					continue;
				}

				RunFireResponse(bot, response, leases);
				fireVisits.Enqueue(key);
			}

			var hits = Math.Min(FireHitLookups, fireHitQueue.Count);
			var starts = FireResponseVisits - oldCount + 1;
			for (var i = 0; i < hits && starts > 0; i++)
			{
				var unit = fireHitQueue.Dequeue();
				var hit = fireHits[unit];
				if (!SquadFireRulesCA.DecisionDue(now, hit.Tick))
				{
					fireHitQueue.Enqueue(unit);
					continue;
				}

				if (leases?.LeaseOf(unit) is { Purpose: BotLeasePurpose.Repair } && now - hit.Tick <= RepairHitHandoffWindow)
				{
					fireHitQueue.Enqueue(unit);
					continue;
				}

				fireHits.Remove(unit);
				if (StartFireResponse(bot, unit, hit.Tick, hit.Hit, leases))
					starts--;
			}
		}

		static bool FireMayInterrupt(SquadCA squad) =>
			squad.FuzzyStateMachine?.CurrentState is TeamLeadGatherStateCA { CanFireRespond: true }
			|| squad.FuzzyStateMachine?.CurrentState is GroundUnitsIdleStateCA or GroundUnitsStageStateCA
				or SupportUnitsIdleStateCA or FireSupportUnitsIdleStateCA
				or ArtilleryUnitsIdleStateCA or HarasserUnitsIdleStateCA or StealthUnitsIdleStateCA
				or NavyUnitsIdleState or AirIdleStateCA or FighterIdleStateCA or BomberIdleStateCA;

		bool StartFireResponse(IBot bot, Actor unit, int hitTick, AttackInfo hit, IBotUnitLeases leases)
		{
			if (!FireEligible(unit, leases))
				return false;

			var attacker = FireVisible(hit.Attacker) ? hit.Attacker : null;
			var remembered = visibleShotMemory?.Read(Player, hit.Attacker, World.WorldTick);
			var squad = SquadFireRulesCA.FirstValidOwner(Squads, s => s.IsValid, s => s.Units.Any(u => u.Actor == unit));
			var key = (object)squad ?? unit;
			// SMART-B2: a marching squad answers an unseen shooter too; a seen one is its own state's work.
			var unseen = attacker == null && SquadFireUnseenOn;
			var march = unseen ? squad?.FuzzyStateMachine?.CurrentState as GroundUnitsAttackMoveStateCA : null;
			if (fireResponses.ContainsKey(key) || (squad != null && march == null && !FireMayInterrupt(squad)))
				return false;

			var pool = squad == null;
			if (pool && !unitsHangingAroundTheBase.Any(u => u.Actor == unit))
				return false;

			var radius = FireKnob("squad_fire.pool_radius", Info.SquadFirePoolRadius, 1, 24);
			var claimedEarlier = new HashSet<Actor>();
			foreach (var earlier in Squads)
			{
				if (earlier == squad)
					break;
				if (earlier.IsValid)
					foreach (var member in earlier.Units)
						claimedEarlier.Add(member.Actor);
			}

			var members = pool
				? unitsHangingAroundTheBase.Where(u => !claimedEarlier.Contains(u.Actor) && FireEligible(u.Actor, leases)
					&& (u.Actor.Location - unit.Location).LengthSquared <= radius * radius && PoolLeaseOk(leases, u.Actor)).ToArray()
				: squad.Units.Where(u => !claimedEarlier.Contains(u.Actor) && FireEligible(u.Actor, leases)).ToArray();
			if (members.Length == 0)
				return false;

			var now = World.WorldTick;
			var choice = FireKnob(FireChoiceKey, Info.SquadFireEngagePercent, 1, 400);
			var defence = threatProviders.MergedThreatAt(unit.Location);
			var threatKnown = threatProviders != null && threatProviders.Any(p => p != null && p.IsTraitEnabled());
			var value = 0;
			foreach (var member in members)
				value += UnitValue(member.Actor);

			var engage = SquadFireRulesCA.Engage(attacker != null, threatKnown, value, defence, choice);
			var plan = unseen ? PlanUnseen(unit, hit, remembered?.Cell, squad, members, value, choice, march != null) : default;
			var unseenHit = new UnseenHit(attacker == null ? hit.Attacker : null, remembered?.Tick ?? -1, plan);
			if (march != null && plan.Step is UnseenStep.MarchOn or UnseenStep.Home)
			{
				march.EndRejoin(squad, RejoinExit.StateLeft);
				UnseenMarch(squad, unit, new SquadFireHit(hitTick, null, hit.Damage.Value), plan, defence, unseenHit);
				return false;
			}

			engage |= plan.Step == UnseenStep.Attack;
			var response = new FireResponse
			{
				Squad = squad, Gather = squad?.FuzzyStateMachine?.CurrentState as TeamLeadGatherStateCA, March = march, Unseen = plan,
				Victim = unit, Attacker = attacker, HitTick = hitTick, Start = now,
				Expiry = now + FireKnob(FireCooldownKey, Info.SquadFireCooldownTicks, 25, 1500),
				Members = members, Engage = engage,
				ObservedShot = remembered?.Cell, ObservedShotTick = remembered?.Tick ?? -1,
				RetreatStep = FireKnob("squad_fire.retreat_step", Info.SquadFireRetreatStep, 1, 16),
			};
			fireResponses.Add(key, response);
			fireVisits.Enqueue(key);
			foreach (var member in members)
			{
				var id = member.Actor.ActorID;
				if ((response.Gather != null || march != null) && dutyMap.TryGetValue(id, out var previous) && !DutyStale(member.Actor, previous))
					(response.GatherDuties ??= new()).Add(id, previous);

				fireUnits.Add(member.Actor, response);
				dutyMap[id] = (new DutyHold(ArmyDuty.FireResponse, DutyHold.NoSeq, false, now), squad?.Units);
			}

			// Pool units remain discoverable for defence, whose higher duty can take them.
			SquadFireLog(new SquadFireHit(hitTick, attacker, hit.Damage.Value), unit, squad, attacker != null,
				engage ? "engage" : "retreat", attacker == null ? 0 : SquadFireObservedRangeCells(attacker), defence, unseenHit);
			RunFireResponse(bot, response, leases);
			return true;
		}

		bool FireVisible(Actor attacker) => attacker != null && attacker.CanBeViewedByPlayer(Player)
			&& !DisguiseFools(attacker, Player.PlayerActor)
			&& attacker.IsInWorld && !attacker.IsDead && Player.RelationshipWith(attacker.Owner) == PlayerRelationship.Enemy;

		static bool CanFireAt(Actor unit, Actor targetActor)
		{
			if (targetActor == null)
				return false;

			var target = Target.FromActor(targetActor);
			if (DisguiseFools(targetActor, unit))
				return false;

			return target.IsValidFor(unit) && unit.TraitsImplementing<AttackBase>()
				.Any(a => !a.IsTraitDisabled && !a.IsTraitPaused && a.HasAnyValidWeapons(target));
		}

		Actor OtherFireTarget(Actor actor)
		{
			foreach (var target in World.FindActorsInCircle(actor.CenterPosition, WDist.FromCells(FireVisibleSearchRadius)).Take(16))
				if (FireVisible(target) && CanFireAt(actor, target))
					return target;

			return null;
		}

		void ReturnFireMember(FireResponse response, UnitWposWrapper member)
		{
			var unit = member.Actor;
			if (ReleaseFireMember(response, unit))
				return;

			// If this member's squad still has response orders, hand the member back to
			// the pool now. Otherwise the normal squad FSM can own this unit again.
			if (response.Squad is { } squad && squad.Units.Any(u => FireUnitsOwn(u.Actor)) && squad.Units.Remove(member))
				ReturnToIdlePool(unit);
		}

		void RunFireResponse(IBot bot, FireResponse response, IBotUnitLeases leases)
		{
			var visible = FireVisible(response.Attacker);
			var target = visible ? response.Attacker : null;
			var range = visible && !response.Engage ? SquadFireObservedRangeCells(target) : response.Unseen.Step == UnseenStep.Avoid ? response.Unseen.Reach : 0;
			var count = Math.Min(FireResponseOrdersPerVisit, response.Members.Length);
			for (var i = 0; i < count; i++)
			{
				var member = response.Members[response.Cursor];
				var actor = member.Actor;
				response.Cursor = (response.Cursor + 1) % response.Members.Length;
				var first = !response.Ordered.Contains(actor);

				if (!fireUnits.TryGetValue(actor, out var owner) || owner != response || unitCannotBeOrdered(actor)
					|| BotUnitLeases.IsClaimedByOther(leases, actor, LeaseOwner)
					|| !dutyMap.TryGetValue(actor.ActorID, out var duty) || duty.Hold.Duty != ArmyDuty.FireResponse
					|| !SquadFireRulesCA.CanVisitResponseUnit(first, actor.IsIdle))
					continue;

				if (response.Squad == null && IdlePoolOn(leases) && leases.LeaseOf(actor)?.Owner != LeaseOwner)
				{
					ReturnFireMember(response, member);
					continue;
				}

				// M2E-ORDER-SITE-01: a squad response can outlive the lease of a member (it left the squad, the squad stood down). It fights on, so its lease is taken again before the order.
				if (response.Squad != null && !PoolLeaseOk(leases, actor))
				{
					ReturnFireMember(response, member);
					continue;
				}

				// The step is done: the response ends on its next visit, and the next hit gets a new decision.
				if (!first && SquadFireUnseenCA.Done(response.Unseen.Step, actor.Location, response.Unseen.Place, response.Unseen.Reach, response.March != null))
				{
					if (Info.SquadFireRejoin && response.March != null)
						BeginRejoin(response, actor.Location);

					response.Expiry = World.WorldTick;
					return;
				}

				if (response.Engage)
				{
					var attack = CanFireAt(actor, target) ? target : OtherFireTarget(actor);
					if (attack != null)
						FireOrder(bot, response, actor, "Attack", Target.FromActor(attack));
					else if (response.Unseen is { Step: UnseenStep.Attack, Place: CPos shot } && UnseenReaches(actor, shot))
						FireOrder(bot, response, actor, "AttackMove", Target.FromCell(World, shot));
					else
						ReturnFireMember(response, member);

					continue;
				}

				var dispatched = false;
				if (response.Squad != null && actor.TraitOrDefault<IHealth>() is { DamageState: > DamageState.Undamaged })
					TryFireRepairDispatch(response.Squad, actor, ref dispatched);

				if (dispatched)
				{
					DetachFireMember(actor);
					continue;
				}

				var observed = target?.Location ?? (World.WorldTick - response.ObservedShotTick <= VisibleShotMemory.MaxAgeTicks ? response.ObservedShot : null);
				var cell = SquadFireRetreat(actor, observed, range, response.RetreatStep, response.Unseen.Step == UnseenStep.Join ? response.Unseen.Place : null);
				if (cell.HasValue)
					FireOrder(bot, response, actor, "Move", Target.FromCell(World, cell.Value));
				else
				{
					var attack = CanFireAt(actor, target) ? target : OtherFireTarget(actor);
					if (attack != null)
						FireOrder(bot, response, actor, "Attack", Target.FromActor(attack));
					else
						ReturnFireMember(response, member);
				}
			}
		}

		static void FireOrder(IBot bot, FireResponse response, Actor actor, string order, Target target)
		{
			SquadOrderDoor.Issue(bot, new Order(order, actor, target, false));
			response.Ordered.Add(actor);
		}

		void EndFireResponse(object key, FireResponse response)
		{
			fireResponses.Remove(key);
			SquadFireUnseenEnd(response);
			var gatherMembers = response.Gather == null ? null : response.Squad.Units.Select(member => member.Actor).ToHashSet();
			foreach (var member in response.Members)
				if (fireUnits.TryGetValue(member.Actor, out var owner) && owner == response)
					ReleaseFireMember(response, member.Actor, gatherMembers);

			// The march gives its orders again.
			response.March?.ForgetMarchOrders();
		}

		bool DetachFireMember(Actor unit)
		{
			if (!fireUnits.Remove(unit, out var response))
				return false;

			var leases = response.Squad == null ? BotUnitLeases.Of(Player) : null;
			if (IdlePoolOn(leases) && leases.LeaseOf(unit) is { Purpose: BotLeasePurpose.Idle } held && held.Owner == LeaseOwner)
				BotMissionLease.EndExact(leases, unit, LeaseOwner, BotLeasePurpose.Idle);

			return true;
		}

		bool ReleaseFireMember(FireResponse response, Actor unit, HashSet<Actor> gatherMembers = null)
		{
			DetachFireMember(unit);
			var id = unit.ActorID;
			if (!dutyMap.TryGetValue(id, out var duty) || duty.Hold.Duty != ArmyDuty.FireResponse)
				return false;

			dutyMap.Remove(id);
			var squad = response.Squad;
			var gather = response.Gather;
			if (response.March != null)
			{
				// The unit marches on with its squad and the duty it had.
				if (response.GatherDuties != null && response.GatherDuties.TryGetValue(id, out var marched) && !DutyStale(unit, marched))
					dutyMap[id] = marched;

				return true;
			}

			if (gather == null || !gather.CanResumeAfterFire || !TeamLeadOn
				|| !ReferenceEquals(squad?.FuzzyStateMachine?.CurrentState, gather)
				|| unitCannotBeOrdered(unit) || BotUnitLeases.IsClaimedByOther(BotUnitLeases.Of(Player), unit, LeaseOwner)
				|| !(gatherMembers?.Contains(unit) ?? squad.Units.Any(member => member.Actor == unit)))
				return false;

			if (response.GatherDuties != null && response.GatherDuties.TryGetValue(id, out var previous) && !DutyStale(unit, previous))
				dutyMap[id] = previous;

			gather.ResumeMemberAfterFire(squad, unit);
			return true;
		}

		readonly record struct SquadFireHit(int HitTick, Actor Attacker, int Damage);

		int SquadFireObservedRangeCells(Actor visibleAttacker)
		{
			var length = 0;
			foreach (var attack in visibleAttacker.TraitsImplementing<AttackBase>())
				foreach (var armament in attack.Armaments)
					length = Math.Max(length, armament.Weapon.Range.Length);
			return (length + 1023) / 1024;
		}

		CPos? SquadFireRetreat(Actor victim, CPos? observedSource, int range, int learnedStep, CPos? friend = null)
		{
			var home = friend ?? Player.HomeLocation;
			var mobile = victim.TraitOrDefault<Mobile>();
			if (mobile == null)
				return victim.TraitsImplementing<IMove>().Any() && World.Map.Contains(home) ? home : null;

			var from = victim.Location;
			var distance = observedSource == null ? learnedStep : Math.Max(learnedStep, range + 1);
			var choices = new List<SquadFireRulesCA.Candidate>(24);
			for (var radius = distance; radius >= 1; radius = radius > learnedStep ? learnedStep : radius / 2)
			for (var dy = -1; dy <= 1; dy++)
				for (var dx = -1; dx <= 1; dx++)
				{
					if (dx == 0 && dy == 0)
						continue;

					var c = new CPos(from.X + dx * radius, from.Y + dy * radius);
					var legal = World.Map.Contains(c) && mobile.Locomotor.MovementCostForCell(c) != PathGraph.MovementCostForUnreachableCell
						&& mobile.PathFinder.PathExistsForLocomotor(mobile.Locomotor, from, c);
					var hx = (long)c.X - home.X;
					var hy = (long)c.Y - home.Y;
					var outside = false;
					if (observedSource is CPos last)
					{
						var ex = (long)c.X - last.X;
						var ey = (long)c.Y - last.Y;
						outside = ex * ex + ey * ey > (long)range * range;
					}

					choices.Add(new SquadFireRulesCA.Candidate(c, legal, legal ? threatProviders.MergedThreatAt(c) : int.MaxValue, hx * hx + hy * hy, outside));
				}

			var pick = SquadFireRulesCA.SelectRetreat(choices, observedSource != null);
			if (pick >= 0)
				return choices[pick].Cell;

			return home != from && World.Map.Contains(home)
				&& mobile.PathFinder.PathExistsForLocomotor(mobile.Locomotor, from, home) ? home : null;
		}

		void SquadFireLog(SquadFireHit hit, Actor victim, SquadCA squad, bool visible, string decision, int range, int threat, UnseenHit unseen)
		{
#if CAMEO_DEV_LOGGING
			if (!DecisionLogOn)
				return;

			var row = BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
				.Int("seat", DecisionSeat).Str("topic", "squad_fire")
				.Int("hit_tick", hit.HitTick).Long("victim_id", victim.ActorID)
				.Str("victim_type", victim.Info.Name).Str("squad_type", squad?.Type.ToString() ?? "pool")
				.Str("provenance", visible ? "visible_at_decision" : "unknown")
				.Str("decision", decision).Int("observed_range_cells", visible ? range : -1)
				.Int("observed_threat", threat).Int("damage", hit.Damage);
			if (unseen.Shooter != null)
				row.Str("unseen", unseen.Shooter.IsDead ? "dead" : !unseen.Shooter.IsInWorld ? "gone" : unseen.SeenTick >= 0 ? "reveal_ended" : "hidden")
					.Int("seen_tick", unseen.SeenTick).Str("step", unseen.Plan.Step.ToString()).Int("loss_percent", unseen.Plan.Loss)
					.Int("stepped_out", unseen.Plan.Step is UnseenStep.Avoid or UnseenStep.Join ? 1 : 0)
					.Int("place_x", unseen.Plan.Place?.X ?? -1).Int("place_y", unseen.Plan.Place?.Y ?? -1);
			if (visible)
				row.Long("attacker_id", hit.Attacker.ActorID).Str("attacker_type", hit.Attacker.Info.Name)
					.Int("attacker_x", hit.Attacker.Location.X).Int("attacker_y", hit.Attacker.Location.Y);
			decisionHub.Decisions.Commit(row);
#endif
		}
	}
}
