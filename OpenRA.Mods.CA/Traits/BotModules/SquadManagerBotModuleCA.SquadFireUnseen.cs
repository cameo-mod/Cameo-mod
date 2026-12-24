#region Copyright & License Information
/* Copyright OpenRA Developers and Contributors. See COPYING. */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("A group hit by a shooter it cannot see attacks the cell the shot was seen from, or steps out toward the nearest own squad or defence. Needs SquadFireEnabled.")]
		public readonly bool SquadFireUnseen = false;

		[Desc("Share of the group's value lost under unseen fire above which it goes home (percent; prior of squad_fire.unseen_loss_pct).")]
		public readonly int SquadFireUnseenLossPercent = 50;
	}

	// SMART-B2 part 1 (Orchestrator 12-22; USER: a unit under fire retreats or attacks, it never idles). Fog-honest: a shooter's place, type and range are used only
	// when this player saw it fire (VisibleShotMemory). Why it is not seen now (dead, hidden, reveal over) is written to the DEV row and decides nothing.
	public partial class SquadManagerBotModuleCA
	{
		sealed class UnseenMemo
		{
			// Each unit with the value it had, by its health, when its part of this stretch of fire began.
			public readonly Dictionary<Actor, long> Start = new();
			public int HitTick = -1;
			public int MarchTick = -1;
			public int AloneTick = -1;
			public int RowTick = -1;
		}

		readonly record struct UnseenPlan(UnseenStep Step, CPos? Place, int Reach, int Loss);

		// By squad, or for a pool group by the unit that was hit (the key of its response).
		readonly ConditionalWeakTable<object, UnseenMemo> unseenMemos = new();
		readonly List<(CPos Cell, int Tick)> unseenPlaces = new();
		AblationLatch ablateSquadFireUnseen;

		bool SquadFireUnseenOn => Info.SquadFireUnseen && SquadFireOn && !ablateSquadFireUnseen.Off(Player, AblationIds.SquadFireUnseen01);

		UnseenPlan PlanUnseen(Actor unit, AttackInfo hit, CPos? shotCell, SquadCA squad, UnitWposWrapper[] members, int value, int choice, bool marching)
		{
			var now = World.WorldTick;
			var shooter = hit.Attacker;
			var memo = unseenMemos.GetValue((object)squad ?? unit, static _ => new UnseenMemo());
			var loss = UnseenLoss(memo, squad == null ? (IEnumerable<UnitWposWrapper>)members : squad.Units, unit, hit.Damage.Value, now);
			var homePercent = FireKnob("squad_fire.unseen_loss_pct", Info.SquadFireUnseenLossPercent, 10, 90);
			var step = FireKnob("squad_fire.retreat_step", Info.SquadFireRetreatStep, 1, 16);
			var stopped = marching && memo.MarchTick >= 0 && now - memo.MarchTick < SquadFireUnseenCA.WindowTicks;
			var strong = false;
			var range = 0;
			CPos? friend = null;
			if (shotCell is CPos shot)
			{
				// It was seen when it fired, so its type is known. A flying shooter has left the cell.
				range = (BotUnitProfiles.Get(World.Map.Rules, shooter.Info).MaxRange.Length + 1023) / 1024;
				strong = !stopped && !shooter.Info.HasTraitInfo<AircraftInfo>() && UnseenReaches(unit, shot)
					&& SquadFireRulesCA.Engage(true, threatProviders != null && threatProviders.Any(p => p != null && p.IsTraitEnabled()), value,
						Math.Max(threatProviders.MergedThreatAt(shot), UnitValue(shooter)), choice);
			}
			else
			{
				// Many units of a march can be hit in one tick: only a decision that can use a friend looks for one, and after "nobody found" none looks for one cooldown.
				if (SquadFireUnseenCA.LooksForFriend(stopped, loss, homePercent, memo.AloneTick, now, FireKnob(FireCooldownKey, Info.SquadFireCooldownTicks, 25, 1500)))
				{
					friend = UnseenFriend(unit, squad, step);
					memo.AloneTick = friend.HasValue ? -1 : now;
				}

				UnseenAskScout(unit.Location, now);
			}

			var plan = SquadFireUnseenCA.Choose(shotCell.HasValue, strong, friend.HasValue, loss, homePercent, marching, stopped);
			if (marching && plan is UnseenStep.Attack or UnseenStep.Avoid or UnseenStep.Join)
				memo.MarchTick = now;

			return new UnseenPlan(plan, shotCell ?? friend, shotCell.HasValue ? range : step, loss);
		}

		// The value the group lost since this stretch of unseen fire began, of the value it had then. Health that was missing before is no loss, and neither is a unit that was
		// only handed on (repair, another squad). The hits still waiting for a decision belong to the fire, so their damage is added back to the start.
		int UnseenLoss(UnseenMemo memo, IEnumerable<UnitWposWrapper> units, Actor victim, int damage, int now)
		{
			if (now - memo.HitTick > SquadFireUnseenCA.WindowTicks)
				memo.Start.Clear();

			memo.HitTick = now;
			foreach (var member in units)
				if (!memo.Start.ContainsKey(member.Actor))
					memo.Start.Add(member.Actor, UnseenValue(member.Actor,
						member.Actor == victim ? damage : fireHits.TryGetValue(member.Actor, out var waiting) ? waiting.Hit.Damage.Value : 0));

			var total = 0L;
			var lost = 0L;
			foreach (var (unit, start) in memo.Start)
			{
				total += start;
				lost += unit.IsDead ? start : Math.Max(0, start - UnseenValue(unit, 0));
			}

			return SquadFireUnseenCA.LossPercent(lost, total);
		}

		long UnseenValue(Actor unit, int addedHealth) => !unit.IsDead && unit.TraitOrDefault<IHealth>() is { } health
			? SquadFireUnseenCA.HealthValue(UnitValue(unit), health.HP + addedHealth, health.MaxHP) : UnitValue(unit);

		bool UnseenReaches(Actor unit, CPos cell)
		{
			if (!unit.Info.HasTraitInfo<AttackMoveInfo>())
				return false;

			var mobile = unit.TraitOrDefault<Mobile>();
			return mobile == null || mobile.PathFinder.PathExistsForLocomotor(mobile.Locomotor, unit.Location, cell);
		}

		// The nearest own armed ground squad or armed building beyond one step, where no more threat is remembered than here.
		CPos? UnseenFriend(Actor unit, SquadCA squad, int step)
		{
			var threat = threatProviders.MergedThreatAt(unit.Location);
			var cells = new List<CPos>();
			foreach (var other in Squads)
				if (other != squad && other.IsValid && !fireResponses.ContainsKey(other) && !unitCannotBeOrdered(other.Units[0].Actor)
					&& other.Units[0].Actor.Info.HasTraitInfo<MobileInfo>() && other.Units[0].Actor.Info.HasTraitInfo<AttackBaseInfo>())
					cells.Add(other.Units[0].Actor.Location);

			foreach (var pair in World.ActorsWithTrait<AttackBase>())
				if (pair.Actor.Owner == Player && !pair.Actor.IsDead && pair.Actor.IsInWorld && !pair.Trait.IsTraitDisabled && pair.Actor.Info.HasTraitInfo<BuildingInfo>())
					cells.Add(pair.Actor.Location);

			cells.RemoveAll(c => threatProviders.MergedThreatAt(c) > threat);
			return SquadFireUnseenCA.NearestBeyond(unit.Location, cells, step);
		}

		void UnseenAskScout(CPos cell, int now)
		{
			unseenPlaces.RemoveAll(p => now - p.Tick > SquadFireUnseenCA.WindowTicks
				|| (p.Cell - cell).LengthSquared <= SquadFireUnseenCA.PlaceCells * SquadFireUnseenCA.PlaceCells);
			if (unseenPlaces.Count >= SquadFireUnseenCA.MaxPlaces)
				unseenPlaces.RemoveAt(0);

			unseenPlaces.Add((cell, now));
		}

		// The scout request seam of the raid carries these places too (a request, no vision granted).
		IReadOnlyList<CPos> WithUnseenPlaces(IReadOnlyList<CPos> cells)
		{
			if (unseenPlaces.Count == 0)
				return cells;

			var all = new List<CPos>(cells);
			foreach (var place in unseenPlaces)
				if (World.WorldTick - place.Tick <= SquadFireUnseenCA.WindowTicks)
					all.Add(place.Cell);

			return all;
		}

		// A marching squad that does not stop: it walks on, or above the loss bar it leaves the fight as a losing attack does. The pushed blob and the breaker wave never flee.
		void UnseenMarch(SquadCA squad, Actor unit, SquadFireHit hit, UnseenPlan plan, int threat, UnseenHit unseen)
		{
			var home = plan.Step == UnseenStep.Home && !TeamLeadKeepsGoing(squad) && !StalemateDefersRetreat(squad, "fire_unseen_loss");
			if (home)
			{
				NoteRetreatStart(squad, "fire_unseen_loss");
				squad.FuzzyStateMachine.ChangeState(squad, new GroundUnitsFleeStateCA(), true);
			}

			var memo = unseenMemos.GetValue(squad, static _ => new UnseenMemo());
			if (!home && memo.RowTick >= 0 && World.WorldTick - memo.RowTick < Info.SquadFireCooldownTicks)
				return;

			memo.RowTick = World.WorldTick;
			SquadFireLog(hit, unit, squad, false, home ? "march_home" : "march_on", 0, threat, unseen);
		}

		readonly record struct UnseenHit(Actor Shooter, int SeenTick, UnseenPlan Plan);

		// DEV row (topic squad_fire, decision unseen_end): how the step ended.
		void SquadFireUnseenEnd(FireResponse response)
		{
#if CAMEO_DEV_LOGGING
			if (response.Unseen.Step == UnseenStep.None || !DecisionLogOn)
				return;

			var alive = 0;
			var done = 0;
			foreach (var member in response.Members)
			{
				if (member.Actor.IsDead || !member.Actor.IsInWorld)
					continue;

				alive++;
				if (SquadFireUnseenCA.Done(response.Unseen.Step, member.Actor.Location, response.Unseen.Place, response.Unseen.Reach, false))
					done++;
			}

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
				.Int("seat", DecisionSeat).Str("topic", "squad_fire").Str("decision", "unseen_end")
				.Int("hit_tick", response.HitTick).Long("victim_id", response.Victim.ActorID).Str("squad_type", response.Squad?.Type.ToString() ?? "pool")
				.Str("step", response.Unseen.Step.ToString()).Int("members", response.Members.Length).Int("alive", alive)
				.Int("rejoined", response.Unseen.Step == UnseenStep.Join ? done : 0).Int("done", done).Int("ticks", World.WorldTick - response.Start));
#endif
		}
	}
}
