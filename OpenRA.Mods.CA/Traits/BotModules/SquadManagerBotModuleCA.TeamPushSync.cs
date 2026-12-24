#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// TEAM-PUSH-SYNC-01 (USER 2026-12-21: "if the team gathers their units for a big push they must also be all activated at the same time so they can push together as one").
	// 1. Call: when a push is due, every seat sends its whole joinable pool to the rally, a slice per tick, and acknowledges when every unit was offered the call.
	// 2. Barrier: the push waits for the slowest seat up to a learned limit. Defending seats and units on a better-ranked duty are never waited for.
	// 3. Start: the push decision writes one world tick a little ahead into the order. Until then each seat scans and picks targets, a slice of its squads per tick. On that tick every
	//    seat orders every gathered squad. What stands at the rally goes; what is still far away returns to the pool for the next batch.
	// The call and the start run from the world tick, not from the bot visit: a gated bot is visited only every few ticks, so visits would spread the start.
	// A seat that could not start in time does not start alone: its units go back to the pool and join the next wave.
	// Far units are not taken along because a squad leader stops for members far behind it (GroundUnitsAttackMoveStateCA, leaderWaitCheck): they would hold their seat's squad back.
	public partial class SquadManagerBotModuleCA : ITick
	{
		public const string TeamPushSyncBarrierKnob = "team.push_sync_barrier_ticks";
		public const string TeamPushSyncArriveKnob = "team.push_sync_arrive_percent";

		sealed class PushSyncPlan
		{
			public SquadCA Squad;
			public Actor Contact;
			public bool Resolved;
		}

		AblationLatch ablateTeamPushSync;
		IBotLearnedKnobs teamPushSyncKnobs;
		bool teamPushSyncKnobsResolved;
		string teamPushSyncIssuer;

		// The call this seat answers (order and opening tick) and the units it already offered it to.
		TeamLeadOrder teamPushSyncCalled;
		int teamPushSyncCalledTick = -1;
		readonly HashSet<uint> teamPushSyncOffered = new();

		// The start this seat prepares, how many of its squads are prepared, the order whose start it ran, and the squads that kept members on another duty at that start.
		TeamLeadOrder teamPushSyncPlanned;
		readonly List<PushSyncPlan> teamPushSyncPlans = new();
		int teamPushSyncPrepared;
		TeamLeadOrder teamPushSyncStarted;

		// The order whose start this seat missed. Not the same as started: nothing of that wave may be sent later.
		TeamLeadOrder teamPushSyncMissed;
		readonly HashSet<SquadCA> teamPushSyncAbsent = new();

		bool TeamPushSyncArmed => Info.TeamPushSync && TeamLeadActive && !ablateTeamPushSync.Off(Player, AblationIds.TeamPushSync);

		static ArmyDuty TeamPushSyncDuty(TeamLeadOrder order) => order.AllIn ? ArmyDuty.AllIn : ArmyDuty.TeamPush;

		int TeamPushSyncKnob(string key, int prior, int min, int max)
		{
			if (!teamPushSyncKnobsResolved)
			{
				teamPushSyncKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				teamPushSyncKnobsResolved = true;
			}

			return RefineryLearn.Resolve(teamPushSyncKnobs, key, prior, min, max);
		}

		// This seat's part in the order's start is over: it started, or it missed the start.
		bool TeamPushSyncSettled(TeamLeadOrder order) => ReferenceEquals(teamPushSyncStarted, order) || ReferenceEquals(teamPushSyncMissed, order);

		// ---- the world-tick path ----

		// Every world tick, on the bot's host only (the bot is set by BotEnabled, which runs nowhere else). With no call or start open it is a few field reads and allocates nothing.
		void ITick.Tick(Actor self)
		{
#if CAMEO_DEV_LOGGING
			if (waveGroup != null)
				WaveCheck();

			if (fightGroup != null)
				FightCheck();
#endif

			if (landingPending && bot != null && !IsTraitDisabled && !World.IsLoadingGameSave && DropEnabled)
				AdvanceLanding();

			if (bot == null || !Info.TeamPushSync || IsTraitDisabled || World.IsLoadingGameSave)
				return;

			var order = teamLeadTeam?.Order;
			if (order == null || order.Cancelled || TeamPushSyncSettled(order))
				return;

			if (order.Pushed ? order.SyncEpochTick < 0 : order.SyncOpenTick < 0 || order.SyncAcknowledged(teamLeadKey))
				return;

			if (TeamPushSyncArmed && TeamLeadOn)
				TeamPushSyncRunUnsynced(order);
		}

		// The same frame as a module call: unsynced, its orders charged to this module (the lease gate reads the issuer), the shared enemy lists live for this call.
		void TeamPushSyncRunUnsynced(TeamLeadOrder order)
		{
			teamPushSyncIssuer ??= BotIssuer.Of(this, Player.PlayerActor);
			Sync.RunUnsynced(Game.Settings.Debug.SyncCheckBotModuleCode, World, () =>
			{
				BeginEnemyScanPass();
				try
				{
					using (BotIssuer.IssueAs(teamPushSyncIssuer))
						TeamPushSyncStep(order, World.WorldTick);
				}
				finally
				{
					EndEnemyScanPass();
				}
			});
		}

		void TeamPushSyncStep(TeamLeadOrder order, int now)
		{
			if (!order.Pushed)
			{
				TeamPushSyncCall(order);
				return;
			}

			switch (TeamPushSyncCA.StepAt(now, order.SyncEpochTick, TeamPushSyncCA.LateStartTicks))
			{
				case TeamPushSyncCA.Step.Prepare:
					TeamPushSyncPrepare(order, order.SyncEpochTick - now);
					break;

				case TeamPushSyncCA.Step.Start:
					// Nothing is left to prepare here, unless this module was enabled during the lead time.
					TeamPushSyncPrepare(order, 0);
					teamPushSyncStarted = order;
					TeamPushSyncStart(order, now);
					break;

				case TeamPushSyncCA.Step.Expired:
					teamPushSyncMissed = order;
					teamPushSyncPlans.Clear();
					TeamPushSyncMissed(order, now);
					break;
			}
		}

		// ---- who may be ordered ----

		// The one test of this feature for a unit, whatever its squad or order. The call, the preparation, the start and every count ask it: not leased to another module (scout, capture,
		// garrison, repair), not answering fire (asked directly, because the duty map is not kept while the rank rule is off), and not on a better-ranked duty.
		bool TeamPushSyncMayOrder(Actor unit, IBotUnitLeases leases)
		{
			if (BotUnitLeases.IsClaimedByOther(leases, unit, LeaseOwner) || FireUnitsOwn(unit))
				return false;

			return !SqRankEnforceOn || !dutyMap.TryGetValue(unit.ActorID, out var entry)
				|| TeamPushSyncCA.MayOrder(entry.Hold.Duty, entry.Hold.Core, DutyStale(unit, entry));
		}

		// Asked after the squad leases are settled and right before an order: only units that are still in the squad and leased to this module stay in the list.
		static void TeamPushSyncDropUnleased(SquadCA squad, List<UnitWposWrapper> units, IBotUnitLeases leases)
		{
			for (var i = units.Count - 1; i >= 0; i--)
				if (!squad.Units.Contains(units[i]) || (leases != null && leases.LeaseOf(units[i].Actor)?.Owner != LeaseOwner))
					units.RemoveAt(i);
		}

		// No member may be ordered: the squad is absent. It is not counted, not fed and not ordered.
		bool TeamPushSyncIsAbsent(TeamLeadOrder order, SquadCA squad)
		{
			if (order == null || !TeamPushSyncArmed || !squad.IsValid)
				return false;

			var leases = BotUnitLeases.Of(Player);
			foreach (var u in squad.Units)
				if (!unitCannotBeOrdered(u.Actor) && TeamPushSyncMayOrder(u.Actor, leases))
					return false;

			return true;
		}

		// An absent squad leaves the order's counts before the push bars read them. It reports again on its next gather tick after its duty ends.
		void TeamPushSyncDropAbsent(TeamLeadOrder order)
		{
			if (TeamPushSyncArmed)
				order.Prune(o => o is not SquadCA q || !q.SquadManager.TeamPushSyncIsAbsent(order, q));
		}

		// The home guard has a live target. Its squad is never part of an order, so nothing here holds it, and the seat's pool stays with it.
		bool TeamPushSyncDefending() => GetSquadOfType(SquadCAType.Protection) is { IsTargetValid: true };

		bool TeamPushSyncAtRally(TeamLeadOrder order, Actor unit, WPos rally) => (unit.CenterPosition - rally).HorizontalLengthSquared
			<= TeamPushSyncCA.RallyRadiusSquared(Info.TeamLeadArriveCells, order.SyncBlobUnits) * 1024L * 1024L;

		static void TeamPushSyncNoteBlob(TeamLeadOrder order) => order.SyncBlobUnits = System.Math.Max(order.SyncBlobUnits, order.CommittedTotals().Units);

		List<SquadCA> TeamPushSyncSquads(TeamLeadOrder order)
		{
			var squads = new List<SquadCA>();
			foreach (var s in Squads)
				if (s.IsValid && TeamPushSyncGathers(s, order))
					squads.Add(s);

			return squads;
		}

		static bool TeamPushSyncGathers(SquadCA squad, TeamLeadOrder order) =>
			squad.FuzzyStateMachine?.CurrentState is TeamLeadGatherStateCA gather && ReferenceEquals(gather.TeamOrder, order);

		// The seat's pool units the push may order. Stricter than the gather merge, which takes any holder but a guard lend of another order. Read only: the claim comes with the take.
		List<UnitWposWrapper> TeamPushSyncPool()
		{
			var pool = new List<UnitWposWrapper>();
			if (World.WorldTick < initialAttackDelay)
				return pool;

			var leases = BotUnitLeases.Of(Player);
			foreach (var u in unitsHangingAroundTheBase)
				if (TeamLeadJoinableShape(u) && TeamPushSyncMayOrder(u.Actor, leases))
					pool.Add(u);

			return pool;
		}

		// ---- the barrier (the seat that runs the team check) ----

		// One seat at one check, or at its start.
		sealed class PushSyncSeat
		{
			public SquadManagerBotModuleCA Manager;
			public bool Defending;
			public bool Ready;
			public bool Acknowledged;
			public int Committed;
			public long CommittedValue;
			public int Arrived;
			public long ArrivedValue;
			public int Absent;
			public int Joinable;
			public long JoinableValue;
			public int Started;
			public int LeftOut;
		}

		// Read only, also for an allied seat: what the seat committed, what stands at the rally, what is absent, and what its pool still holds.
		PushSyncSeat TeamPushSyncRead(TeamLeadOrder order, int percent)
		{
			var seat = new PushSyncSeat { Manager = this, Defending = TeamPushSyncDefending(), Acknowledged = order.SyncAcknowledged(teamLeadKey) };
			var leases = BotUnitLeases.Of(Player);
			foreach (var s in TeamPushSyncSquads(order))
			{
				var rally = TeamLeadRallyOf(s, order);
				foreach (var u in s.Units)
				{
					if (unitCannotBeOrdered(u.Actor))
						continue;

					if (!TeamPushSyncMayOrder(u.Actor, leases))
					{
						seat.Absent++;
						continue;
					}

					var value = UnitValue(u.Actor);
					seat.Committed++;
					seat.CommittedValue += value;
					if (!TeamPushSyncAtRally(order, u.Actor, rally))
						continue;

#if CAMEO_DEV_LOGGING
					if (seat.Arrived < waveRead.Length)
						waveRead[seat.Arrived] = new WaveMember(u.Actor.ActorID, u.Actor.Generation);
#endif
					seat.Arrived++;
					seat.ArrivedValue += value;
				}
			}

			foreach (var u in TeamPushSyncPool())
			{
				seat.Joinable++;
				seat.JoinableValue += UnitValue(u.Actor);
			}

			seat.Ready = TeamPushSyncCA.SeatReady(seat.Committed, seat.Arrived, percent);
			return seat;
		}

		List<PushSyncSeat> TeamPushSyncSeats(TeamLeadTeam team, TeamLeadOrder order)
		{
			var percent = TeamPushSyncKnob(TeamPushSyncArriveKnob, Info.TeamPushSyncArrivePercent, 70, 100);
			var seats = new List<PushSyncSeat>();
			foreach (var p in World.Players)
			{
				if (p != Player && !(p.IsBot && BotTeam.SameTeam(Player, p)))
					continue;

				foreach (var m in p.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>())
					if (!m.IsTraitDisabled && ReferenceEquals(m.teamLeadTeam, team) && m.TeamPushSyncArmed && m.TeamLeadOn)
						seats.Add(m.TeamPushSyncRead(order, percent));
			}

			return seats;
		}

		/// <summary>The barrier of a push that is due and passed its bars. True = do not push now (called, waiting, or the order was cancelled).</summary>
		bool TeamPushSyncHolds(TeamLeadTeam team, TeamLeadOrder order, int now)
		{
			if (!TeamPushSyncArmed)
				return false;

			var opening = order.OpenSync(now);
			if (opening)
				order.SyncDeadline = TeamPushSyncCA.Deadline(now, TeamPushSyncKnob(TeamPushSyncBarrierKnob, Info.TeamPushSyncBarrierTicks, 100, 1200),
					order.IssueTick, Info.TeamLeadOrderMaxTicks, Info.TeamLeadCheckTicks, !order.Extending);

			TeamPushSyncNoteBlob(order);
			var seats = TeamPushSyncSeats(team, order);
			var waited = 0;
			var units = 0;
			long value = 0;
			foreach (var seat in seats)
			{
				units += seat.Arrived;
				value += seat.ArrivedValue;
				if (TeamPushSyncCA.WaitsFor(seat.Defending, seat.Ready, seat.Acknowledged, seat.Joinable))
					waited++;
			}

			// FINISH-LEAD-01: far ahead and the only bot seat of the team, the push does not wait for the seat's own late units, when what stands at the rally NOW is a full wave.
			if (waited > 0 && seats.Count <= 1)
				waited = FinishLeadCA.SyncWaited(ArmyWaveMinGroup(units, value) && FinishLeadDrops(order, now, FinishLeadCA.SyncSolo, "sync_solo"), seats.Count, waited);

			// The plain WAVE-MIN bars for what stands at the rally. An all-in order, or one with the push bar off, goes at any size, but never empty.
			var (minUnits, minValue) = WaveMinActive ? WaveMinBars() : (0, 0);
			var strong = units > 0 && (order.AllIn || !TeamLeadPushBarOn || TeamLeadCA.PushBarPassed(units, value, Info.TeamLeadJoinMinUnits, minUnits, minValue));
			var verdict = TeamPushSyncCA.Decide(now, order.SyncDeadline, waited, strong);
#if CAMEO_DEV_LOGGING
			if (verdict == TeamPushSyncCA.Verdict.Go)
			{
				WaveGate(order, seats, units, minUnits);
				FightGate(order, seats, units, value);
			}
#endif
			if (verdict == TeamPushSyncCA.Verdict.Go)
				return false;

			// The wait is life of the order, as a held push is.
			order.LastReportTick = now;
			if (verdict == TeamPushSyncCA.Verdict.Cancel)
			{
				// The gathering squads see the cancelled order on their next pass and return to their pools.
				order.Cancelled = true;
				order.CancelReason = "push_sync_timeout";
				team.LastCancelTick = now;
				DiagnosticTeamEvent("team_cancel", "seq=" + order.Seq + " why=" + order.CancelReason + " age=" + (now - order.IssueTick) + " waited=" + waited);
			}

			if (opening || order.Cancelled)
				foreach (var seat in seats)
					seat.Manager.TeamPushSyncRow(order.Cancelled ? "cancel" : "open", order, seat, now);

			return true;
		}

		/// <summary>Right after a push decision: the shared start tick. PushTick stays the decision tick.</summary>
		void TeamPushSyncSchedule(TeamLeadOrder order, int now)
		{
			AttackBarRow(order, now);
			if (!TeamPushSyncArmed)
				return;

			TeamPushSyncNoteBlob(order);
			order.SyncEpochTick = now + System.Math.Max(1, Info.TeamPushSyncLeadTicks);
		}

		// ---- the call ----

		// One slice of the pool joins the seat's gathering squad, or forms one, and walks to the rally. No size floor: the barrier waits for these units, so nobody attacks alone.
		// A defending seat keeps its pool; it is not waited for, and it answers when its fight ends before the deadline.
		void TeamPushSyncCall(TeamLeadOrder order)
		{
			if (TeamPushSyncDefending())
				return;

			if (!ReferenceEquals(teamPushSyncCalled, order) || teamPushSyncCalledTick != order.SyncOpenTick)
			{
				teamPushSyncCalled = order;
				teamPushSyncCalledTick = order.SyncOpenTick;
				teamPushSyncOffered.Clear();
			}

			var batch = new List<UnitWposWrapper>();
			var done = TeamPushSyncCA.NextBatch(TeamPushSyncPool(), u => u.Actor.ActorID, teamPushSyncOffered, Info.TeamPushSyncCallUnitsPerTick, batch);
			var taken = TeamPushSyncTake(order, batch, out var squad, out var formed);
			if (taken.Count > 0)
			{
				// Entering the gather state already sent a new squad to its rally.
				if (!formed)
				{
					var cell = World.Map.CellContaining(TeamLeadRallyOf(squad, order));
					foreach (var u in taken)
						SquadOrderDoor.Issue(bot, new Order("Move", u.Actor, Target.FromCell(World, cell), false));
				}

				DiagnosticSquadEvent(squad, "team_merge", "push_sync_call seq=" + order.Seq + " units=" + taken.Count);
			}

			if (done)
				order.AcknowledgeSync(teamLeadKey);
		}

		List<UnitWposWrapper> TeamPushSyncTake(TeamLeadOrder order, List<UnitWposWrapper> units, out SquadCA squad, out bool formed)
		{
			squad = null;
			formed = false;

			// The claim comes with the take: a unit another module or a better duty holds by now is skipped.
			var leases = BotUnitLeases.Of(Player);
			var taken = units.Where(u => TeamPushSyncMayOrder(u.Actor, leases) && TeamLeadJoinable(u)).ToList();
			if (taken.Count == 0)
				return taken;

			squad = TeamLeadGatheringSquad();
			if (squad != null && !TeamPushSyncGathers(squad, order))
				squad = null;

			formed = squad == null;
			squad ??= RegisterNewSquad(bot, SquadCAType.Rush, noteLaunch: false);
			foreach (var u in taken)
			{
				squad.Units.Add(u);
				unitsHangingAroundTheBase.Remove(u);
			}

			// Lease first, order after: only the leased units are returned, and only those are ordered.
			TeamPushSyncPoolChanged();
			TeamPushSyncDropUnleased(squad, taken, leases);
			if (taken.Count == 0)
			{
				// Every unit was refused: a new squad is dropped before it counts as a launch.
				if (formed)
					Squads.Remove(squad);

				formed = false;
				return taken;
			}

			LedgerClaim(TeamPushSyncDuty(order), nameof(TeamPushSyncTake), "push_sync_seq" + order.Seq, taken);
			DutyMapClaim(TeamPushSyncDuty(order), order.Seq, false, taken);
			if (formed)
			{
				// Entering the gather state sends the squad to its rally.
				NoteSquadLaunch(squad);
				squad.FuzzyStateMachine.ChangeState(squad, new TeamLeadGatherStateCA(order), false);
			}

			return taken;
		}

		// ---- the shared start ----

		// The lead time: the target pick and the enemy scan of each squad, spread so that all of them are done before the start tick. Only squads that gathered before the push decision
		// take part; one formed after it is a WAVE-MIN reinforcement that walks from home by its own rule.
		void TeamPushSyncPrepare(TeamLeadOrder order, int ticksLeft)
		{
			if (!ReferenceEquals(teamPushSyncPlanned, order))
			{
				teamPushSyncPlanned = order;
				teamPushSyncPrepared = 0;
				teamPushSyncPlans.Clear();
				foreach (var s in TeamPushSyncSquads(order))
					if (s.FormedTick < order.PushTick)
						teamPushSyncPlans.Add(new PushSyncPlan { Squad = s });

				// Pool units that already stand at the rally go with the wave.
				var gathering = TeamLeadGatheringSquad();
				var rally = gathering != null ? TeamLeadRallyOf(gathering, order) : order.Rally;
				TeamPushSyncTake(order, TeamPushSyncPool().Where(u => TeamPushSyncAtRally(order, u.Actor, rally)).ToList(), out var joined, out var formed);
				if (formed)
					teamPushSyncPlans.Add(new PushSyncPlan { Squad = joined });
			}

			for (var n = TeamPushSyncCA.SliceSize(teamPushSyncPlans.Count - teamPushSyncPrepared, ticksLeft); n > 0; n--)
			{
				var plan = teamPushSyncPlans[teamPushSyncPrepared++];
				var s = plan.Squad;
				s.Units.RemoveAll(u => unitCannotBeOrdered(u.Actor));
				if (!s.IsValid || !TeamPushSyncGathers(s, order) || TeamPushSyncIsAbsent(order, s))
					continue;

				plan.Resolved = TeamLeadResolveTarget(s, order);
				plan.Contact = FindClosestEnemy(s.Units[0].Actor, WDist.FromCells(Info.AttackScanRadius), s);
			}
		}

		// The start tick, for this seat's squads: no scan, only liveness, duty and distance of each member, then the order.
		void TeamPushSyncStart(TeamLeadOrder order, int now)
		{
			teamPushSyncAbsent.Clear();

			// Lease first, order after: a lease that ran out is claimed again, and a unit another module holds leaves its squad.
			ReconcileSquadLeases();
			var seat = TeamPushSyncRead(order, 100);
			var leases = BotUnitLeases.Of(Player);
			foreach (var plan in teamPushSyncPlans)
				TeamPushSyncStartSquad(order, plan, seat, leases);

			teamPushSyncPlans.Clear();
			TeamPushSyncPoolChanged();
			TeamPushSyncRow("start", order, seat, now);
		}

		// Members at the rally start; far ones go back to the pool. A member that may not be ordered stays where it is.
		void TeamPushSyncStartSquad(TeamLeadOrder order, PushSyncPlan plan, PushSyncSeat seat, IBotUnitLeases leases)
		{
			var s = plan.Squad;
			s.Units.RemoveAll(u => unitCannotBeOrdered(u.Actor));
			if (!s.IsValid || !TeamPushSyncGathers(s, order))
				return;

			var rally = TeamLeadRallyOf(s, order);
			var ready = new List<UnitWposWrapper>();
			var far = new List<UnitWposWrapper>();
			foreach (var u in s.Units)
				if (TeamPushSyncMayOrder(u.Actor, leases))
					(TeamPushSyncAtRally(order, u.Actor, rally) ? ready : far).Add(u);

			seat.LeftOut += far.Count;
			TeamPushSyncToPool(order, s, far, "push_sync_far");
			TeamPushSyncDropUnleased(s, ready, leases);
			if (ready.Count == 0)
				return;

			var contact = plan.Contact is { IsDead: false, IsInWorld: true } c && c.CanBeViewedByPlayer(Player) ? c : null;
			if (TeamPushSyncLaunch(order, s, ready, contact, plan.Resolved, true))
				seat.Started += ready.Count;
		}

		// These free members go back to the pool for the next wave. With nobody left in the squad this is an intact stand-down, not a loss; else the rest stays, and the squad is
		// noted as one that missed the start.
		void TeamPushSyncToPool(TeamLeadOrder order, SquadCA squad, List<UnitWposWrapper> free, string why)
		{
			if (free.Count > 0 && free.Count == squad.Units.Count)
			{
				teamPushSyncAbsent.Remove(squad);
				order.Forget(squad);
				DiagnosticSquadEvent(squad, "team_abandon", why);
				DismissSquad(squad);
				return;
			}

			foreach (var u in free)
			{
				squad.Units.Remove(u);
				ReturnToIdlePool(u.Actor);
			}

			teamPushSyncAbsent.Add(squad);
		}

		// Sends these members to the order's target as one squad with one grouped order. Members that may not be ordered stay behind in the old squad (their duty claim ends when their
		// squad no longer lists them), so the free ones leave it for a new squad of the same wave.
		bool TeamPushSyncLaunch(TeamLeadOrder order, SquadCA squad, List<UnitWposWrapper> free, Actor contact, bool resolved, bool atStart)
		{
			var going = squad;
			if (free.Count == squad.Units.Count)
				teamPushSyncAbsent.Remove(squad);
			else
			{
				teamPushSyncAbsent.Add(squad);
				going = new SquadCA(squad.Bot, this, squad.Type, null);
				going.PriorityTags = PriorityTagsFor(squad.Type);
				going.FormedTick = World.WorldTick;
				going.M13WaveId = squad.M13WaveId;

				// One membership move, so the lease of a unit that changes squad is kept (as in TeamLeadSplitOff).
				SquadMoves.SplitOff(squadLeaseDoor, Squads, squad.Units, going, going.Units, free);
				going.Target = squad.Target;
				going.HuntCell = squad.HuntCell;
				DutyMapClaim(TeamPushSyncDuty(order), order.Seq, false, free);
				DiagnosticSquadEvent(going, "formed", "push_sync_split seq=" + order.Seq + " units=" + free.Count);
			}

			if (contact != null)
				going.TargetActor = contact;
			else if (!resolved)
			{
				TeamLeadAbandon(going, "resolve_failed");
				return false;
			}

			TeamLeadNoteGo(going, order);
			LaunchSourceRecord(going, "L12", going.Type.ToString(), going.Units.Count);
			going.FuzzyStateMachine.ChangeState(going, contact != null ? new GroundUnitsAttackState() : new GroundUnitsAttackMoveStateCA(), false);

			// The march state gives its first order only on the seat's next squad pass, so the squad is ordered here.
			var to = going.Target.Type != TargetType.Invalid ? going.Target.CenterPosition : order.Target;
			SquadOrderDoor.Issue(bot, new Order("AttackMove", null, Target.FromCell(World, World.Map.CellContaining(to)), false, groupedActors: free.Select(u => u.Actor).ToArray()));
#if CAMEO_DEV_LOGGING
			WaveDepart(order, going, atStart);
			FightDepart(order, going, atStart);
			if (atStart)
				JoinRecorder?.FollowLast(order.Seq, order.SyncEpochTick);
#endif
			return true;
		}

		// The module was disabled over the start tick. Starting now would send this seat alone, so its free units go back to the pool.
		void TeamPushSyncMissed(TeamLeadOrder order, int now)
		{
			teamPushSyncAbsent.Clear();
			var seat = TeamPushSyncRead(order, 100);
			var leases = BotUnitLeases.Of(Player);
			foreach (var s in TeamPushSyncSquads(order))
			{
				if (s.FormedTick >= order.PushTick)
					continue;

				s.Units.RemoveAll(u => unitCannotBeOrdered(u.Actor));
				if (!s.IsValid)
					continue;

				var free = s.Units.Where(u => TeamPushSyncMayOrder(u.Actor, leases)).ToList();
				seat.LeftOut += free.Count;
				TeamPushSyncToPool(order, s, free, "push_sync_late");
			}

			TeamPushSyncPoolChanged();
			TeamPushSyncRow("missed", order, seat, now);
		}

		/// <summary>
		/// Asked first by the gather state. True = the squad does nothing more on this pass: the start of its pushed order is still to come, or the squad kept members on another duty at
		/// that start. Of such a squad only the free members count and move: if the seat started and they are enough for a wave of their own (WAVE-MIN) they follow the push, else they go back to the pool.
		/// </summary>
		internal bool TeamPushSyncKeeps(SquadCA squad, TeamLeadOrder order)
		{
			if (!order.Pushed || order.SyncEpochTick < 0 || !TeamPushSyncArmed)
				return false;

			// The world tick settles the current order, by a start or by a missed start. An order that was replaced before that is never started.
			if (!TeamPushSyncSettled(order) && (World.WorldTick < order.SyncEpochTick || ReferenceEquals(teamLeadTeam?.Order, order)))
				return true;

			if (TeamPushSyncSettled(order) && !teamPushSyncAbsent.Contains(squad))
				return false;

			squad.Units.RemoveAll(u => unitCannotBeOrdered(u.Actor));
			var leases = BotUnitLeases.Of(Player);
			var free = squad.Units.Where(u => TeamPushSyncMayOrder(u.Actor, leases)).ToList();
			if (free.Count == 0)
				return true;

			ReconcileSquadLeases();
			TeamPushSyncDropUnleased(squad, free, leases);
			if (free.Count == 0)
				return true;

			var waveSized = ArmyWaveMinGroup(free.Count, free.Sum(u => (long)UnitValue(u.Actor)));
			if (TeamPushSyncCA.MayFollow(ReferenceEquals(teamPushSyncStarted, order), order.AllIn, waveSized))
				TeamPushSyncLaunch(order, squad, free, FindClosestEnemy(free[0].Actor, WDist.FromCells(Info.AttackScanRadius), squad), TeamLeadResolveTarget(squad, order), false);
			else
			{
				TeamPushSyncToPool(order, squad, free, "push_sync_late");
				TeamPushSyncPoolChanged();
			}

			return true;
		}

		void TeamPushSyncPoolChanged()
		{
			ReconcileSquadLeases();
			foreach (var n in notifyIdleBaseUnits)
				n.UpdatedIdleBaseUnits(unitsHangingAroundTheBase);
		}

		// The DEV receipt, one row per seat: open (the barrier starts), cancel, start (queue_tick = when this seat queued its start) or missed. When each start order really left the bot's
		// queue is in the issuer_join_v1 log: the push_start_* row with the same seat and team_seq.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void TeamPushSyncRow(string phase, TeamLeadOrder order, PushSyncSeat seat, int now)
		{
			if (!DecisionLogOn)
				return;

			var (minUnits, minValue) = WaveMinActive ? WaveMinBars() : (0, 0);
#if CAMEO_DEV_LOGGING
			if (phase == "start" || phase == "cancel" || phase == "missed")
				BluffClose(order, order.CancelReason ?? phase, now, minUnits, minValue);
#endif
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "team_push_sync")
				.Str("decision", phase)
				.Int("seq", order.Seq)
				.Int("generation", order.IssueTick)
				.Int("barrier_open", order.SyncOpenTick)
				.Int("barrier_deadline", order.SyncDeadline)
				.Int("push_tick", order.PushTick)
				.Int("epoch_tick", order.SyncEpochTick)
				.Int("queue_tick", phase == "start" ? now : -1)
				.Str("push_why", order.PushReason ?? "none")
				.Int("eligible_units", seat.Committed + seat.Joinable)
				.Long("eligible_value", seat.CommittedValue + seat.JoinableValue)
				.Int("committed_units", seat.Committed)
				.Long("committed_value", seat.CommittedValue)
				.Int("arrived_units", seat.Arrived)
				.Long("arrived_value", seat.ArrivedValue)
				.Int("joinable_units", seat.Joinable)
				.Long("joinable_value", seat.JoinableValue)
				.Int("offered_units", teamPushSyncOffered.Count)
				.Int("acknowledged", seat.Acknowledged ? 1 : 0)
				.Int("started_units", seat.Started)
				.Int("left_far", seat.LeftOut)
				.Int("absent_units", seat.Absent)
				.Int("ready", seat.Ready ? 1 : 0)
				.Int("defending", seat.Defending ? 1 : 0)
				.Int("bar_units", minUnits)
				.Int("bar_value", minValue)
				.Str("excluded_why", seat.Absent > 0 ? "other_duty" : seat.Defending ? "defending" : seat.LeftOut > 0 ? "far_at_start"
					: phase != "start" && !seat.Ready ? "arriving" : phase != "start" && !seat.Acknowledged && seat.Joinable > 0 ? "not_called" : "none"));
		}
	}
}
