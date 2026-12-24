#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// PRESSURE-02 D0b (USER 12-08/12-09; design pending/PRESSURE_02_D0_API_01.md, review notes N1-N4 of R_PRESSURE_02_D0A_34BB7CFA_01). The director: ONE
	// early-pressure budget taken from the shared military allocation, a registry of plays, a damage book. It only GRANTS credits and ticks plays; units are
	// claimed and moved through the context below on the existing squad membership book, lease authority and order path (N3), never a second authority.
	// No play is registered by this file: with an empty registry the director does nothing (no behaviour change). Pure rules: Squads/PressureDirector.cs.
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablatePressureDirector;
		readonly List<IPressurePlay> pressurePlays = new();
		readonly PressureLedger pressureLedger = new();
		readonly PressureDamageBook pressureDamage = new();
		readonly Dictionary<string, SquadCA> pressureSquads = new();
		PressureContext pressureContext;
		IBot pressureBot;
		IBotEnemyAirIntelProvider[] pressureAirIntel;
		PlayerResources pressureResources;
		int pressureNextScan;
		MilitaryAllocation.Split pressureSplit;
		IBotLearnedKnobs pressureKnobs;
		bool pressureKnobsSearched;
		long pressureIncomeEarned;
		int pressureIncomeTick = -1;
		int pressureIncome;
		const int PressureIncomeWindowTicks = 300;
		const string PressureBudgetPctKnob = "pd.budget_pct";
		const string PressureBudgetFloorKnob = "pd.budget_floor";
		const string PressureMainReserveKnob = "pd.main_reserve_pct";
		readonly HashSet<string> pressureLaunched = new();

		/// <summary>The director is in force (Info switch and the DEV row pd_director).</summary>
		internal bool PressureDirectorOn => Info.PressureDirector && !ablatePressureDirector.Off(Player, AblationIds.PressureDirector);

		internal PressureLedger PressureBudgetLedger => pressureLedger;

		/// <summary>D0c: the value the main wave may count from the idle pool; the whole pool with no pressure grant held (the director inert = no change).</summary>
		internal long PressureWaveValue(long poolValue) => PressureDirectorOn && pressureLedger.Held > 0 ? MilitaryAllocation.WaveValue(poolValue, pressureSplit.WaveMain) : poolValue;

		/// <summary>The last shared split (R4): the protection need, the main reserve and the pressure budget the manager divided; read-only for the main wave and protection.</summary>
		internal MilitaryAllocation.Split PressureLastSplit => pressureSplit;

		/// <summary>Credits earned per minute over a window of at least PressureIncomeWindowTicks (the IncomeEstimate of the view); 0 before the first window closes.</summary>
		int PressureIncomeNow(int now)
		{
			var earned = pressureResources?.Earned ?? 0;
			if (pressureIncomeTick < 0)
			{
				pressureIncomeTick = now;
				pressureIncomeEarned = earned;
			}
			else if (now - pressureIncomeTick >= PressureIncomeWindowTicks)
			{
				pressureIncome = MilitaryAllocation.IncomePerMinute(earned - pressureIncomeEarned, now - pressureIncomeTick);
				pressureIncomeTick = now;
				pressureIncomeEarned = earned;
			}

			return pressureIncome;
		}

		/// <summary>The one damage book of the seat: a play credits an enemy-economy kill it SAW through it, so one target counts once (N4).</summary>
		internal PressureDamageBook PressureDamageRecord => pressureDamage;

		/// <summary>Registers a play once (by Id); the registration order is the tie-break order. Called by a play's own partial at load.</summary>
		internal void PressureRegister(IPressurePlay play)
		{
			if (play != null && !pressurePlays.Exists(p => p.Id == play.Id))
				pressurePlays.Add(play);
		}

		static bool PressureIsVehicle(Actor a) =>
			a.Info.HasTraitInfo<MobileInfo>() && a.Info.HasTraitInfo<AttackBaseInfo>() && !a.Info.HasTraitInfo<AircraftInfo>() && !a.Info.HasTraitInfo<HarvesterInfo>()
			&& !a.Info.HasTraitInfo<BuildingInfo>() && !IsRushInfantryInfo(a.Info);

		// Tank and Fast are Vehicle in D0b (a play narrows them with maxUnitValue); Any is every armed ground or air unit the squads may take.
		bool PressureMatches(Actor a, PressureUnitCategory category)
		{
			if (a.Info.HasTraitInfo<BuildingInfo>() || a.Info.HasTraitInfo<HarvesterInfo>() || !a.Info.HasTraitInfo<AttackBaseInfo>())
				return false;

			return category switch
			{
				PressureUnitCategory.Infantry => IsRushInfantryInfo(a.Info),
				PressureUnitCategory.Vehicle or PressureUnitCategory.Tank or PressureUnitCategory.Fast => PressureIsVehicle(a),
				PressureUnitCategory.Air => a.Info.HasTraitInfo<AircraftInfo>(),
				_ => true,
			};
		}

		bool PressureAirThreat()
		{
			pressureAirIntel ??= Player.PlayerActor.TraitsImplementing<IBotEnemyAirIntelProvider>().ToArray();
			foreach (var provider in pressureAirIntel)
				if (provider != null && provider.TryGetEnemyAirIntel(out var observed) && observed)
					return true;

			return false;
		}

		/// <summary>
		/// One scan (about every PressureScanTicks): measure the seat once, divide the army value in the ONE shared allocation (N2), then for each enabled play
		/// give back the grant of a Done (or refused) play, tick the Forming and Underway ones, and ask each Idle one: grant min(wanted, free) and TryStart.
		/// </summary>
		void PressureDirectorScan(IBot bot)
		{
			if (!PressureDirectorOn || pressurePlays.Count == 0)
				return;

			var now = World.WorldTick;
			if (now < pressureNextScan)
				return;

			pressureNextScan = now + Math.Max(10, Info.PressureScanTicks);
			pressureBot = bot;
			pressureContext ??= new PressureContext(this);

			long army = 0;
			foreach (var u in unitsHangingAroundTheBase)
				army += UnitValue(u.Actor);

			foreach (var q in Squads)
			{
				var kind = ArmySquadKindOf(q.Type);
				if (kind is not (ArmySquadKind.Rush or ArmySquadKind.Raid or ArmySquadKind.Protection))
					continue;

				army += SquadValueOf(q);
			}

			// R7: the three shares go through the learned-knob seam (4-value result; the Info value is the prior, the clamp the safety bound).
			if (!pressureKnobsSearched)
			{
				pressureKnobsSearched = true;
				pressureKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			}

			var mainReservePct = RefineryLearn.Resolve(pressureKnobs, PressureMainReserveKnob, Info.PressureMainReservePct, 20, 80);
			var budgetPct = RefineryLearn.Resolve(pressureKnobs, PressureBudgetPctKnob, Info.PressureBudgetPct, 5, 60);
			var budgetFloor = RefineryLearn.Resolve(pressureKnobs, PressureBudgetFloorKnob, Info.PressureBudgetFloor, 500, 4000);

			// R4: protection takes what the defence NEEDS (the observed net home threat), not what its squads hold now; with no live home threat it needs nothing.
			var urgency = StalemateUrgency;
			var protectionNeed = urgency != null && urgency.StalemateHomeThreat ? Math.Max(0, urgency.StalemateHomeThreatValue - urgency.StalemateHomeDefenceValue) : 0;
			var split = MilitaryAllocation.Divide(army, protectionNeed, army * mainReservePct / 100, budgetPct, budgetFloor, Info.PressureBudgetCap);
			pressureLedger.SetTotal(split.Pressure);
			pressureSplit = split;

			pressureResources ??= Player.PlayerActor.TraitOrDefault<PlayerResources>();
			var credits = pressureResources == null ? 0 : CashLedger.Bank(pressureResources);
			var view = new PressureView(now, credits, PressureIncomeNow(now), army, pressureLedger.Free, PressureAirThreat());
			if (DecisionLogOn)
				PressureScanRow(army, split, credits, pressureLedger.Free, pressurePlays.Count);

			foreach (var play in pressurePlays)
			{
				var phase = play.Phase;
				if (PressureDirectorRules.ReleasesGrant(phase) && pressureLedger.GrantOf(play.Id) > 0)
					pressureLedger.Release(play.Id);

				if (PressureDirectorRules.Ticks(phase, play.Enabled))
				{
					BotOrderSource.Enter("play", play.Id);
					play.Tick(view, pressureContext);
					BotOrderSource.Exit();
					if (DecisionLogOn)
						PressurePlayRow(play, "ticking", 0, 0);

					continue;
				}

				if (!PressureDirectorRules.AsksForBudget(phase, play.Enabled))
				{
					if (DecisionLogOn)
						PressurePlayRow(play, "idle", 0, 0);

					continue;
				}

				var wanted = play.BudgetWanted(view);
				var granted = pressureLedger.Grant(play.Id, wanted);
				if (granted <= 0)
				{
					if (DecisionLogOn)
						PressurePlayRow(play, "no_budget", wanted, granted);

					continue;
				}

				if (DecisionLogOn)
					PressurePlayRow(play, "start_attempt", wanted, granted, true);

				BotOrderSource.Enter("play", play.Id);
				var started = play.TryStart(view, granted, pressureContext);
				BotOrderSource.Exit();
				if (!started)
				{
					pressureLedger.Release(play.Id);
					if (DecisionLogOn)
						PressurePlayRow(play, "try_start_refused", wanted, granted, true);
				}
			}
		}

		/// <summary>The play's claimed units: N3, the squad membership book, the lease authority and the order path of the existing squads.</summary>
		sealed class PressureContext : IPressureContext
		{
			readonly SquadManagerBotModuleCA m;

			public PressureContext(SquadManagerBotModuleCA manager)
			{
				m = manager;
			}

			public IReadOnlyList<uint> Claim(string playId, PressureUnitCategory category, int count, int maxUnitValue)
			{
				var result = new List<uint>();
				if (count <= 0 || m.pressureBot == null)
					return result;

				var leases = BotUnitLeases.Of(m.Player);
				var picked = new List<UnitWposWrapper>();

				// R4: a play takes units only up to its grant (the shared split); what it already holds counts against it.
				long room = m.pressureLedger.GrantOf(playId);
				if (m.pressureSquads.TryGetValue(playId, out var held) && m.Squads.Contains(held))
					room -= m.SquadValueOf(held);

				foreach (var u in m.unitsHangingAroundTheBase)
				{
					if (picked.Count >= count)
						break;

					var a = u.Actor;
					if (a == null || a.IsDead || !a.IsInWorld || !m.PressureMatches(a, category) || m.Info.ExcludeFromSquadsTypes.Contains(a.Info.Name)
						|| m.IsNavalUnit(a) || !m.PoolLeaseOk(leases, a)
						|| !m.DutyMayTake(DutyTakeSite.Pool, ArmyDuty.StandaloneAttack, false, DutyHold.NoSeq, a, "pressure_pool"))
						continue;

					if (maxUnitValue > 0 && m.UnitValue(a) > maxUnitValue)
						continue;

					if (category == PressureUnitCategory.Any && m.tankSneakPlay != null && playId == m.tankSneakPlay.Id &&
						!m.tankSneakPlay.AcceptRaidUnit(a, room, picked.Count))
						continue;

					var unitValue = m.UnitValue(a);
					if (unitValue > room)
						continue;

					room -= unitValue;
					picked.Add(u);
				}

				if (picked.Count == 0)
					return result;

				if (!m.pressureSquads.TryGetValue(playId, out var squad) || !m.Squads.Contains(squad))
				{
					squad = m.RegisterNewSquad(m.pressureBot, SquadCAType.Guerrilla, null, false);
					squad.FuzzyStateMachine.ChangeState(squad, new PressureHoldState(), false);
					m.pressureSquads[playId] = squad;
					m.pressureLaunched.Remove(playId);
				}

				foreach (var u in picked)
				{
					squad.Units.Add(u);
					m.unitsHangingAroundTheBase.Remove(u);
					result.Add(u.Actor.ActorID);
				}

				return result;
			}

			List<UnitWposWrapper> Members(string playId, IReadOnlyList<uint> ids)
			{
				var list = new List<UnitWposWrapper>();
				if (ids == null || ids.Count == 0 || !m.pressureSquads.TryGetValue(playId, out var squad))
					return list;

				var set = new HashSet<uint>(ids);
				foreach (var u in squad.Units)
					if (u.Actor != null && set.Contains(u.Actor.ActorID) && !u.Actor.IsDead && u.Actor.IsInWorld)
						list.Add(u);

				return list;
			}

			public int Move(string playId, IReadOnlyList<uint> ids, CPos cell, bool attackMove)
			{
				var members = Members(playId, ids);
				if (members.Count == 0)
					return 0;

				// R6: the launch count, the M13 liveness wave and the launch diagnostic are noted once, when the play first moves out, not when it claims.
				if (m.pressureLaunched.Add(playId))
					m.NoteSquadLaunch(m.pressureSquads[playId]);

				var actors = members.Select(u => u.Actor).ToArray();
				SquadOrderDoor.Issue(m.pressureSquads[playId].Bot, new Order(attackMove ? "AttackMove" : "Move", null, Target.FromCell(m.World, cell), false, groupedActors: actors));
				return actors.Length;
			}

			public IReadOnlyList<uint> Alive(string playId, IReadOnlyList<uint> ids) => Members(playId, ids).Select(u => u.Actor.ActorID).ToList();

			public void Release(string playId, IReadOnlyList<uint> ids)
			{
				var members = Members(playId, ids);
				if (members.Count == 0)
					return;

				var squad = m.pressureSquads[playId];
				var leases = BotUnitLeases.Of(m.Player);
				// L5 K1 (release, adopt Idle, THEN order): the gate judges the Stop when it is drained, so each unit is released and adopted by the pool first; the grouped Stop
				// names the units that stayed ours (a unit another module claimed in the meantime is not ordered here).
				var stopActors = new List<Actor>(members.Count);
				foreach (var u in members)
				{
					var kept = m.RemoveFromSquad(squad, u, keepLease: true);
					// S1 (SQUAD-END-HELD): as the aggressive-team detach, the unit is released whether or not the claimed set names it yet (row on).
					if (leases != null && (m.claimedBySquads.Remove(u.Actor) | BotMissionLease.ReleasesUnlisted(leases)))
						if (!kept)
							BotMissionLease.EndOwned(leases, u.Actor, SquadManagerBotModuleCA.LeaseOwner, BotLeasePurpose.Squad);

					m.unitsHangingAroundTheBase.Add(u);
					if (m.PoolLeaseOkWhenOn(u.Actor))
						stopActors.Add(u.Actor);
				}

				if (stopActors.Count > 0)
					SquadOrderDoor.Issue(squad.Bot, new Order("Stop", null, false, groupedActors: stopActors.ToArray()));

				// An emptied play squad goes through the ordinary dismissal (telemetry, ledgers); the next claim makes a new one.
				if (squad.Units.Count == 0)
				{
					m.DismissSquad(squad);
					m.pressureSquads.Remove(playId);
					m.pressureLaunched.Remove(playId);
				}
			}

			// One reused list: valid until the next ObservedEconomy() call (callers read it within their own pass). The raid seam under it still builds its own list (shared with RaidHarv).
			readonly List<PressureSite> observedBuf = new();

			public IReadOnlyList<PressureSite> ObservedEconomy()
			{
				var sites = observedBuf;
				sites.Clear();
				foreach (var o in m.RaidObservedEconomy())
					sites.Add(new PressureSite(o.ActorId, o.Location, o.LastSeenTick, o.Refinery ? PressureSiteKind.EnemyRefinery : PressureSiteKind.EnemyHarvester)
					{
						ObservedOwner = o.Owner?.PlayerActor.ActorID,
						FirstSeenTick = o.FirstSeenTick
					});

				// R3: the NeutralEconomy kind (derricks) has no fog-honest provider yet; the first play that needs it adds the source (nothing is guessed here).
				return sites;
			}

			public bool TryResolve(uint actorId, out CPos cell, out bool visibleNow)
			{
				cell = default;
				visibleNow = false;
				if (m.RaidSharedTargetResolve(actorId, out var visible) != RaidSharedTargetStatus.Visible || visible == null)
					return false;

				cell = visible.Location;
				visibleNow = true;
				return true;
			}
		}
	}
}
