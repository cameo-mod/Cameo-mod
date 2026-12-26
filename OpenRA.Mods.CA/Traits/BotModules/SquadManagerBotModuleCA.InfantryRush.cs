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
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// INFANTRY-RUSH-01 (USER playtest 12-07: "no infantry rush"). Measures the seat and acts on the pure rules in InfantryRush. Owner: Sonnet.
	// One rush squad per seat, a Guerrilla squad (the existing raid authority); the three hooks in other files are FindNewUnits (admission), HarassMinHolds (exempt), FindNewTarget (hold and target).
	public partial class SquadManagerBotModuleCA
	{
		const string InfantryRushOnsetKnob = "ir.onset_tick";
		const string InfantryRushValueKnob = "ir.package_value";
		const int InfantryRushPickIntervalTicks = 250;
		const int InfantryRushRetryTicks = 50;

		AblationLatch ablateInfantryRush;
		SquadCA infantryRushSquad;
		bool infantryRushLaunched;
		bool infantryRushKnobsSearched;
		IBotLearnedKnobs infantryRushKnobs;
		ActorInfo infantryRushPick;
		int infantryRushPickTick = -InfantryRushPickIntervalTicks;
		List<CPos> infantryRushStarts;
		// Memos are keyed by (public start, locomotor): the rush members can differ (a foot soldier and a tracked unit reach different cells) and the leader changes (Workhorse N1).
		readonly Dictionary<(CPos Start, string Locomotor), int> infantryRushRejected = new();
		readonly Dictionary<(CPos Start, string Locomotor), int> infantryRushReachable = new();

		// The cell the reachability check actually validated for each (public start, locomotor) (the nearest legal cell to it): the destination issued is this cell, not the raw start (CHATGPT S6 P1).
		readonly Dictionary<(CPos Start, string Locomotor), CPos> infantryRushDestination = new();
		const int InfantryRushReachableTicks = 1500;
		int infantryRushRetryTick;

		/// <summary>The early infantry raid is in force: the Info switch, the row, and the squad pipeline's raid authority.</summary>
		internal bool InfantryRushOn => Info.InfantryRush && !ablateInfantryRush.Off(Player, AblationIds.InfantryRush);

		int InfantryRushOnset()
		{
			if (!infantryRushKnobsSearched)
			{
				infantryRushKnobsSearched = true;
				infantryRushKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			}

			return RefineryLearn.Resolve(infantryRushKnobs, InfantryRushOnsetKnob, Info.InfantryRushOnsetTick, 600, 4500);
		}

		int InfantryRushPackageValue() =>
			RefineryLearn.Resolve(infantryRushKnobs, InfantryRushValueKnob, Info.InfantryRushPackageValue, 600, 4000);

		static bool IsRushInfantryInfo(ActorInfo info) =>
			info.HasTraitInfo<MobileInfo>() && info.HasTraitInfo<AttackBaseInfo>() && !info.HasTraitInfo<AircraftInfo>() && !info.HasTraitInfo<HarvesterInfo>()
			&& !info.HasTraitInfo<BuildingInfo>() && info.GetAllTargetTypes().Overlaps(InfantryTargetTypes);

		/// <summary>The cheapest buildable armed infantry (any faction, not only guerrilla-tagged ones), looked up at most once per InfantryRushPickIntervalTicks.</summary>
		ActorInfo PickRushInfantry()
		{
			var now = World.WorldTick;
			if (now - infantryRushPickTick < InfantryRushPickIntervalTicks)
				return infantryRushPick;

			// T7: the census candidates, cheapest then ordinal name. The cache is stamped for a non-null pick in any state and for a null only on a Complete census.
			var result = CensusCheapest(ai => IsRushInfantryInfo(ai) && !Info.SupportUnitTypes.Contains(ai.Name) && !Info.ExcludeFromSquadsTypes.Contains(ai.Name) && (ai.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0) > 0,
				ai => ai.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? int.MaxValue);
			infantryRushPick = result.Item;
			if (ProductionCensusPick.ShouldCache(result))
				infantryRushPickTick = now;

			return infantryRushPick;
		}

		internal bool IsInfantryRushSquad(SquadCA s) => infantryRushSquad != null && ReferenceEquals(s, infantryRushSquad) && s.IsValid;

		int InfantryRushPresent() =>
			infantryRushSquad == null || !infantryRushSquad.IsValid ? 0 : infantryRushSquad.Units.Count(u => u.Actor.IsInWorld && !u.Actor.IsDead);

		int InfantryRushPackage()
		{
			var cost = PickRushInfantry()?.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			return InfantryRush.PackageUnits(InfantryRushPackageValue(), cost, 3, 8);
		}

		/// <summary>
		/// Once per assignment pass: while the squad forms, ask the unit builder for the missing infantry BEFORE any unit is admitted (a squad that waits for admission would never grow).
		/// Only units that exist in the squad count as present; requested and in-production units only reduce the ask.
		/// </summary>
		void InfantryRushDemand(IBot bot)
		{
#if CAMEO_DEV_LOGGING
			EarlyRushEnd(); // EARLY_PLAY_ROW_01
#endif
			if (!InfantryRushOn || infantryRushLaunched)
				return;

			var now = World.WorldTick;
			var onset = InfantryRushOnset();
			if (!InfantryRush.Forming(now, onset, Info.InfantryRushLeadTicks, Info.InfantryRushWindowTicks))
				return;

			var pick = PickRushInfantry();
			var requester = UnitBuilderPick.First(unitRequesters, pick);
			if (pick == null || requester == null)
				return;

			var asked = requester.RequestedProductionCount(bot, pick.Name)
				+ CensusInFlight(pick.Name);
			var demand = InfantryRush.Demand(InfantryRushPresent(), InfantryRushPackage(), asked);
			for (var i = 0; i < demand; i++)
				requester.RequestUnitProduction(bot, pick.Name);

			if (demand > 0 && DecisionLogOn)
				NoteRaidRefusal("rush_demand", demand, InfantryRushPresent(), InfantryRushPackage());
		}

		/// <summary>The squad a new unit joins, or null (the unit takes the ordinary path). Admits only armed infantry while the squad forms and holds fewer than its package.</summary>
		SquadCA InfantryRushAdmit(IBot bot, Actor a)
		{
			if (!InfantryRushOn || infantryRushLaunched || !IsRushInfantryInfo(a.Info) || Info.SupportUnitTypes.Contains(a.Info.Name))
				return null;

			if (!InfantryRush.Admits(World.WorldTick, InfantryRushOnset(), Info.InfantryRushLeadTicks, Info.InfantryRushWindowTicks, InfantryRushPresent(), InfantryRushPackage()))
				return null;

			if (infantryRushSquad == null || !infantryRushSquad.IsValid)
			{
				infantryRushSquad = RegisterNewSquad(bot, SquadCAType.Guerrilla);
				if (DecisionLogOn)
					InfantryRushRow("squad_formed", InfantryRushPresent());
			}

			return infantryRushSquad;
		}

		/// <summary>
		/// The hold of FindNewTarget for the rush squad: true = it stays at home (not at the onset or the package yet; an expired squad is released to the pool). False once it has
		/// launched (a mid-fight retarget is never held) and for every other squad.
		/// </summary>
		internal bool InfantryRushHolds(SquadCA owner)
		{
			if (!InfantryRushOn || !IsInfantryRushSquad(owner) || infantryRushLaunched)
				return false;

			var now = World.WorldTick;
			var onset = InfantryRushOnset();
			var present = InfantryRushPresent();
			if (InfantryRush.Ready(now, onset, present, InfantryRushPackage()))
			{
				infantryRushLaunched = true;
				if (DecisionLogOn)
					InfantryRushRow("launched", present);
#if CAMEO_DEV_LOGGING
				EarlyRushLaunch(owner); // EARLY_PLAY_ROW_01
#endif

				return false;
			}

			if (InfantryRush.Expired(now, onset, Info.InfantryRushWindowTicks))
			{
				if (DecisionLogOn)
					NoteRaidRefusal("rush_expired", present, -1, -1);

				DismissSquad(owner);
				infantryRushSquad = null;
				infantryRushLaunched = true;
			}

			return true;
		}

		// The public start positions, read once at load (TraitEnabled, before the first game tick: the PERF RULE allows no first-use spike after tick 10): the map's mpspawn actors minus every start within a few cells of an own or allied home (both fixed from the lobby on).
		List<CPos> InfantryRushStarts()
		{
			if (infantryRushStarts != null)
				return infantryRushStarts;

			var homes = World.Players.Where(p => p == Player || BotTeam.SameTeam(Player, p)).Select(p => p.HomeLocation).ToList();
			infantryRushStarts = World.Map.ActorDefinitions
				.Where(d => d.Value.Value == "mpspawn")
				.Select(d => new ActorReference(d.Value.Value, d.Value).Get<LocationInit>().Value)
				.Where(s => !homes.Any(h => (long)(h.X - s.X) * (h.X - s.X) + (long)(h.Y - s.Y) * (h.Y - s.Y) <= 100))
				.ToList();
			return infantryRushStarts;
		}

		/// <summary>
		/// The fallback target of the rush squad after the ordinary pick found nothing seen or remembered. The first raid package is also the scout (USER 12-08: "a combined raid
		/// and scout attack so that it reveals the enemy base"): it walks to the nearest reachable public start position (the map's mpspawn actors, minus every start within a few
		/// cells of an own or allied home) that the seat has not explored; when none is left it asks the scout module's stale region (the same pick as STALEMATE-SCOUT-01).
		/// A hunt cell, so the squad attack-moves there; what it sees reaches the fog memory and the region freshness by itself (they read the seat's own shroud, not who looked),
		/// and the next pick attacks the first enemy it sees or remembers. Never a non-allied player's home.
		/// </summary>
		internal bool InfantryRushTarget(SquadCA owner)
		{
			if (!InfantryRushOn || !IsInfantryRushSquad(owner) || !infantryRushLaunched || owner.Units.Count == 0)
				return false;

			var leader = owner.Units.First().Actor;
			var mobile = leader.TraitOrDefault<Mobile>();
			if (mobile == null)
				return false;

			var now = World.WorldTick;
			if (now < infantryRushRetryTick)
				return false;

			var from = leader.Location;
			var map = World.Map;
			var starts = InfantryRushStarts();
			var locomotor = mobile.Locomotor.Info.Name;

			bool Legal(CPos c) => map.Contains(c) && mobile.Locomotor.MovementCostForCell(c) != PathGraph.MovementCostForUnreachableCell;
			bool Skip(CPos c)
			{
				// Explored = seen (empty, or the ordinary pick would have found its base); an unreachable start is skipped for a while.
				if (Player.Shroud.IsExplored(c))
					return true;

				var key = (c, locomotor);
				if (infantryRushRejected.TryGetValue(key, out var refused) && StalemateScoutCA.Rejected(refused, now))
					return true;

				// A start that was found reachable is not path-checked again for a while (the squad's own position barely changes the answer).
				if (infantryRushReachable.TryGetValue(key, out var verified) && now - verified < InfantryRushReachableTicks)
					return false;

				var cell = mobile.NearestCell(c, Legal, 1, 3);
				if (Legal(cell) && mobile.PathFinder.PathExistsForLocomotor(mobile.Locomotor, from, cell))
				{
					infantryRushReachable[key] = now;
					infantryRushDestination[key] = cell;
					return false;
				}

				infantryRushRejected[key] = now;
				return true;
			}

			var start = InfantryRush.NearestUnexplored(starts, s => (long)(s.X - from.X) * (s.X - from.X) + (long)(s.Y - from.Y) * (s.Y - from.Y), Skip);
			var source = "public_start";
			// The validated cell is what was path-checked; the raw start (a cliff or a blocked cell) may not be a cell the squad can reach.
			// Fail closed (Workhorse N2): a start without its validated cell is never issued raw. Drop its reachable entry so the next pass path-checks it again, and issue nothing now.
			CPos? target = null;
			if (start != null)
			{
				var startKey = (start.Value, locomotor);
				if (!infantryRushDestination.TryGetValue(startKey, out var validated))
				{
					infantryRushReachable.Remove(startKey);
					return false;
				}

				target = validated;
			}

			if (target == null)
			{
				target = StalemateScoutCell(leader, mobile);
				source = "scout_region";
			}

			if (target == null)
			{
				// Nothing left to scout: do not scan again for a while (an unreachable start is retried after its rejection expires).
				infantryRushRetryTick = now + InfantryRushRetryTicks;
				return false;
			}

			if (DecisionLogOn)
				NoteRaidRefusal("rush_scout_" + source, target.Value.X, target.Value.Y, owner.Units.Count);

			owner.Target = Target.FromCell(World, target.Value);
			owner.HuntCell = target;
			return true;
		}
	}
}
