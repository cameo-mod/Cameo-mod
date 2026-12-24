// PERF-F1 (PERF_SCAN_BURST_01 section 5): one enemy scan per bot visit instead of one per squad call.
// FindClosestEnemy (3 overloads that scan the world) and FindHighValueTarget (2) each ran World.Actors.Where(predicate).ToList()
// over every actor, then re-filtered the result. Within one IBotTick call nothing a squad does changes the world (orders only
// queue), so the owner-independent steps give the same answer on every call of the pass: the world filter, the fog filter, the
// main-target preference and the visible subset. They are built once, on first use, and dropped when the tick ends.
// Same list content in the same order (World.Actors order), so every pick, tie-break and BotRng draw is unchanged.
// Shared lists are never modified in place: the risk gate filters into a new list (it used RemoveAll on the list it owned).
// Switch: Info.UseSharedEnemyScan (default true), ablation id pf_enemy_scan (DEV only). Off = the old per-call scan.
using System.Collections.Generic;
using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("PERF-F1: build the enemy candidate lists once per bot tick and share them between squads (same lists, same order, same picks). False = every FindClosestEnemy / FindHighValueTarget call scans the world itself, as before.")]
		public readonly bool UseSharedEnemyScan = true;

		[Desc("PERF-F1 DEV check (compiled into DEV logging builds only): every shared list served from the cache is compared with a fresh scan and a PERF-F1 MISMATCH line is logged on a difference. Costs a scan per call, so keep it off in perf runs.")]
		public readonly bool VerifySharedEnemyScan = false;

		[Desc("BOT-WORLD-MODEL-01 step 4 (row team_visible_enemy_scan): with fogged scans on and the team visible-enemy set armed (BotTeamObservation), the enemy candidates are read from the team's one scan instead of a walk of every actor: the same actors, in the same order, with the same own-visibility test. False, no armed observation or fogged scans off = the per-bot scan.")]
		public readonly bool UseTeamVisibleEnemyScan = false;

		[Desc("BOT-WORLD-MODEL-01 step 4 (row team_visible_desire_scan): the squad-desire enemy list (DesireObservedEnemies, visible enemies this bot views, actor-id order) is read from the team's one scan instead of a walk of every actor. Same actors, same order. Off or no armed observation = the old walk.")]
		public readonly bool UseTeamVisibleDesireScan = false;

		[Desc("BOT-WORLD-MODEL-01 step 4 (row team_visible_seat_armies): the visible armed mobile enemy value per seat (AggTeamSeatArmies, per tick, fogged scans only) is summed over the team's one scan narrowed by this bot's own overlay instead of a walk of every actor. Same actors, same order, same sums. Left omniscient: the unfogged walk.")]
		public readonly bool UseTeamVisibleSeatArmies = false;

		[Desc("BOT-WORLD-MODEL-01 step 4 (row team_visible_m13_scan): the M13 assault candidate target (the nearest viewed legal enemy a roster unit can hit) is picked from the team's one scan narrowed by this bot's own overlay instead of a walk of every actor; the same actor wins (nearest, then actor id). Off or no armed observation = the old walk.")]
		public readonly bool UseTeamVisibleM13Scan = false;

		[Desc("BOT-WORLD-MODEL-01 step 4 (row team_visible_stalemate_scan): the stalemate breaker's per-visit observation (StalemateObserve: seat-legal sightings, observed construction yard and production sightings) reads the team's one scan narrowed by this bot's own overlay instead of a walk of every actor; same sightings, same order. Off or no armed observation = the old walk.")]
		public readonly bool UseTeamVisibleStalemateScan = false;

		[Desc("BOT-WORLD-MODEL-01 step 4 (row team_visible_air_scan): the air squads' target searches (FindClosestAirTarget, and the air-squad candidate list when the first search finds nothing) walk the team's one scan narrowed by this bot's own overlay instead of every actor; the predicates are unchanged, the order is actor id, so every pick and tie is the same. Off or no armed observation = the old walk.")]
		public readonly bool UseTeamVisibleAirScan = false;
	}

	public partial class SquadManagerBotModuleCA
	{
		sealed class EnemyScanPass
		{
			// IsPreferredEnemyUnit over World.Actors, World.Actors order.
			public List<Actor> Base;

			// FilterHiddenUnderFog(Base) then PreferOwned(main target); valid for PreferredFor.
			public List<Actor> Preferred;
			public Player PreferredFor;

			// Preferred restricted to IsNotHiddenUnit.
			public List<Actor> Visible;

			// High value targets after the fog filter and PreferOwned; valid for HighValueFor.
			public List<Actor> HighValue;
			public Player HighValueFor;

			// BOT-WORLD-MODEL-01 step 4: set when Base came from the team's visible set (every member of Base is in the set, so the per-member overlay answers the own-visibility test).
			public IBotTeamObservation Obs;

			public void Reset()
			{
				Base = Preferred = Visible = HighValue = null;
				PreferredFor = HighValueFor = null;
				Obs = null;
			}
		}

		readonly EnemyScanPass enemyScanStorage = new();

		// BOT-WORLD-MODEL-01 step 4: resolved once; the Armed test is made at every use (a trait can be disabled later).
		IBotTeamObservation teamObservation;
		bool teamObservationLooked;

		// Non-null only inside IBotTick.BotTick while the switch is on. Calls made outside a tick (none today) scan afresh.
		EnemyScanPass enemyScan;
		AblationLatch ablateEnemyScan;

		bool EnemyScanShared => Info.UseSharedEnemyScan && !ablateEnemyScan.Off(Player, AblationIds.EnemyScan);

		void BeginEnemyScanPass()
		{
			if (!EnemyScanShared)
				return;

			enemyScanStorage.Reset();
			enemyScan = enemyScanStorage;
		}

		void EndEnemyScanPass()
		{
			enemyScan = null;
			enemyScanStorage.Reset();
		}

		/// <summary>The team's observation when the switch, fogged scans and the board all allow it; null = the old per-bot scan.</summary>
		IBotTeamObservation ArmedTeamObservation() => ArmedTeamObservation(Info.UseTeamVisibleEnemyScan, true);

		/// <summary>The team's observation when this reader's switch is on, the board is armed and, for a reader whose old scan was fog-gated, fogged scans are on.
		/// A reader whose old test was an unconditional own-visibility check passes needFogged false.</summary>
		IBotTeamObservation ArmedTeamObservation(bool switchOn, bool needFogged)
		{
			if (!switchOn || (needFogged && !FoggedScans))
				return null;

			if (!teamObservationLooked)
			{
				teamObservation = Player.PlayerActor.TraitsImplementing<IBotTeamObservation>().FirstOrDefault();
				teamObservationLooked = true;
			}

			return teamObservation != null && teamObservation.Armed ? teamObservation : null;
		}

		/// <summary>Base for a pass: IsPreferredEnemyUnit over the actors, in actor-id order. With the team set armed only the enemies some member views are walked (the
		/// readers all filter by their own visibility next, so the dropped actors could never have been served).</summary>
		List<Actor> BuildScanBase(EnemyScanPass scan)
		{
			var obs = ArmedTeamObservation();
			if (obs == null)
				return World.Actors.Where(IsPreferredEnemyUnit).ToList();

			scan.Obs = obs;
			var list = new List<Actor>();
			foreach (var a in obs.VisibleEnemies)
				if (TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead) && IsPreferredEnemyUnit(a))
					list.Add(a);

#if CAMEO_DEV_LOGGING
			if (Info.VerifySharedEnemyScan)
				VerifyEnemyScan(list.Where(a => obs.IsVisibleTo(a, Player)).ToList(), World.Actors.Where(IsPreferredEnemyUnit).Where(IsNotHiddenUnit).ToList(), "team-base (known class: overlay as of the pass)");
#endif
			return list;
		}

		/// <summary>The actors an air squad's target search walks (BOT-WORLD-MODEL-01 step 4, row team_visible_air_scan): the team's one scan narrowed by this bot's own overlay, in actor-id
		/// order, or the world's actors. Every caller keeps its own predicates, so the narrowing only drops actors no predicate could accept. needFogged: the caller's old test was fog-gated
		/// (IsPreferredObservedEnemyUnit), so the team list is used only under fogged scans; a caller whose old test was unconditional visibility passes false.</summary>
		internal IEnumerable<Actor> AirTargetPool(bool needFogged)
		{
			var obs = ArmedTeamObservation(Info.UseTeamVisibleAirScan, needFogged);
			if (obs == null)
				return World.Actors;

#if CAMEO_DEV_LOGGING
			if (Info.VerifySharedEnemyScan)
				VerifyEnemyScan(TeamViewedEnemies(obs).Where(a => Player.RelationshipWith(a.Owner) == OpenRA.Traits.PlayerRelationship.Enemy).ToList(),
					World.Actors.Where(a => a.IsInWorld && !a.IsDead && Player.RelationshipWith(a.Owner) == OpenRA.Traits.PlayerRelationship.Enemy && a.CanBeViewedByPlayer(Player)).ToList(),
					"air-pool (known class: overlay as of the pass)");
#endif
			return TeamViewedEnemies(obs);
		}

		IEnumerable<Actor> TeamViewedEnemies(IBotTeamObservation obs)
		{
			foreach (var a in obs.VisibleEnemies)
				if (TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead) && obs.IsVisibleTo(a, Player))
					yield return a;
		}

		// The own-visibility test of a pass list: the overlay for a list that came from the team set, the live test otherwise.
		bool NotHiddenInScan(EnemyScanPass scan, Actor a) => scan.Obs != null ? scan.Obs.IsVisibleTo(a, Player) : IsNotHiddenUnit(a);

		// The old sequence, in one place: world filter, fog filter, main-target preference.
		List<Actor> EnemyCandidatesFresh(Player mainTarget)
		{
			var units = World.Actors.Where(IsPreferredEnemyUnit).ToList();
			units = FilterHiddenUnderFog(units, FoggedScans, IsNotHiddenUnit);
			return PreferOwned(units, mainTarget == null ? null : a => a.Owner == mainTarget);
		}

		/// <summary>The candidates every FindClosestEnemy starts from, before the squad's own tag preference. Read only: the
		/// returned list can be the shared one, so callers must not modify it.</summary>
		List<Actor> EnemyCandidates(Player mainTarget)
		{
			var scan = enemyScan;
			if (scan == null)
				return EnemyCandidatesFresh(mainTarget);

			if (scan.Preferred != null && scan.PreferredFor == mainTarget)
			{
#if CAMEO_DEV_LOGGING
				if (Info.VerifySharedEnemyScan)
					VerifyEnemyScan(scan.Preferred, EnemyCandidatesFresh(mainTarget), "candidates");
#endif
				return scan.Preferred;
			}

			scan.Base ??= BuildScanBase(scan);
			var fogged = FilterHiddenUnderFog(scan.Base, FoggedScans, a => NotHiddenInScan(scan, a));
			scan.Preferred = PreferOwned(fogged, mainTarget == null ? null : a => a.Owner == mainTarget);
			scan.PreferredFor = mainTarget;
			scan.Visible = null;
			return scan.Preferred;
		}

		/// <summary>The enemies of one player: the same list the old `World.Actors.Where(owner == player &amp;&amp; IsPreferredEnemyUnit)` gave.
		/// A new list, so the caller may modify it.</summary>
		List<Actor> EnemyUnitsOf(Player targetPlayer)
		{
			var scan = enemyScan;
			if (scan == null)
				return World.Actors.Where(a => a.Owner == targetPlayer && IsPreferredEnemyUnit(a)).ToList();

			scan.Base ??= BuildScanBase(scan);
			return scan.Base.Where(a => a.Owner == targetPlayer).ToList();
		}

		/// <summary>The visible subset of <paramref name="units"/>; cached when <paramref name="units"/> is the shared candidate list.</summary>
		List<Actor> VisibleOfCandidates(List<Actor> units)
		{
			var scan = enemyScan;
			if (scan != null && ReferenceEquals(units, scan.Preferred))
			{
#if CAMEO_DEV_LOGGING
				if (Info.VerifySharedEnemyScan && scan.Visible != null)
					VerifyEnemyScan(scan.Visible, units.Where(IsNotHiddenUnit).ToList(), "visible");
#endif
				return scan.Visible ??= units.Where(a => NotHiddenInScan(scan, a)).ToList();
			}

			return units.Where(IsNotHiddenUnit).ToList();
		}

		/// <summary>High value targets after the fog filter and the main-target preference. Read only, like <see cref="EnemyCandidates"/>.</summary>
		List<Actor> HighValueCandidates(Player mainTarget)
		{
			var scan = enemyScan;
			if (scan != null && scan.HighValue != null && scan.HighValueFor == mainTarget)
			{
#if CAMEO_DEV_LOGGING
				if (Info.VerifySharedEnemyScan)
					VerifyEnemyScan(scan.HighValue, HighValueCandidatesFresh(mainTarget), "high-value");
#endif
				return scan.HighValue;
			}

			var units = HighValueCandidatesShared(mainTarget);
			if (scan != null)
			{
				scan.HighValue = units;
				scan.HighValueFor = mainTarget;
			}

			return units;
		}

		// BOT-WORLD-MODEL-01 step 4: the same list from the team's visible set (fogged scans: only what this bot itself views), else the old walk.
		List<Actor> HighValueCandidatesShared(Player mainTarget)
		{
			var obs = ArmedTeamObservation();
			if (obs == null)
				return HighValueCandidatesFresh(mainTarget);

			var units = new List<Actor>();
			foreach (var a in obs.VisibleEnemies)
				if (TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead) && IsHighValueTarget(a) && obs.IsVisibleTo(a, Player))
					units.Add(a);

			return PreferOwned(units, mainTarget == null ? null : a => a.Owner == mainTarget);
		}

		List<Actor> HighValueCandidatesFresh(Player mainTarget)
		{
			var units = World.Actors.Where(IsHighValueTarget).ToList();
			if (FoggedScans)
				units = units.Where(IsNotHiddenUnit).ToList();

			return PreferOwned(units, mainTarget == null ? null : a => a.Owner == mainTarget);
		}

		/// <summary>The risk gate as a new list, never in place (the input can be a shared list). Same predicate calls, same order,
		/// same survivors as the old RemoveAll.</summary>
		List<Actor> WithoutRiskyTargets(List<Actor> units, int attackerValue)
		{
			var kept = new List<Actor>(units.Count);
			foreach (var u in units)
				if (PassesRiskGate(u.Location, attackerValue))
					kept.Add(u);

			return kept;
		}

#if CAMEO_DEV_LOGGING
		// Call sites test Info.VerifySharedEnemyScan BEFORE building the fresh list: the argument is a full scan.
		void VerifyEnemyScan(List<Actor> served, List<Actor> fresh, string what)
		{
			if (served.SequenceEqual(fresh))
				return;

			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(World))
				Log.Write("debug", $"PERF-F1 MISMATCH ({Player.ClientIndex}): {what} served {served.Count} actors, a fresh scan gives {fresh.Count} (tick {World.WorldTick})");
		}
#endif
	}
}
