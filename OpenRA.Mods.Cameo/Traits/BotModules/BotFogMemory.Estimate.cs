#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// The learned knobs of the estimate (design 02 section 4; rows in tools/ai/learnables.yaml). Each value is the yaml prior scaled by the learned per-mille
	/// factor, clamped to its bounds (RefineryLearn.Resolve); no provider = the prior. Nothing here is a fixed behaviour number: the bounds are safety clamps.
	/// </summary>
	internal static class EnemyEstimateKnobs
	{
		public const string Hold = "est.hold_ticks";
		public const string Memory = "est.memory_ticks";
		public const string Mirror = "est.enemy_prod_mirror_permille";
		public const string BaseStale = "est.base_stale_ticks";
		public const string UnseenCap = "est.unseen_cap_ticks";
		public const string SpendShareFloor = "est.army_spend_share_floor_permille";
		public const string IncomePerRefinery = "est.income_per_refinery_milli";
		public const string IncomePerHarvester = "est.income_per_harvester_milli";
		public const string OwnWindow = "est.own_window_ticks";
	}

	/// <summary>The bot's own numbers for one estimate pass (design 02 section 2.4). The income priors come from the yaml knobs (E1 derives them from the public rules, N7).</summary>
	internal readonly struct EstimateOwnInputs
	{
		public readonly int ProductionBuildings;
		public readonly int Refineries;
		public readonly int Harvesters;
		public readonly long RatePerBuildingMilli;
		public readonly int ArmySpendSharePermille;

		public EstimateOwnInputs(int productionBuildings, int refineries, int harvesters, long ratePerBuildingMilli, int armySpendSharePermille)
		{
			ProductionBuildings = productionBuildings;
			Refineries = refineries;
			Harvesters = harvesters;
			RatePerBuildingMilli = ratePerBuildingMilli;
			ArmySpendSharePermille = armySpendSharePermille;
		}
	}

	/// <summary>
	/// BOT_ARMY_ESTIMATE_AND_CONTEST_RAMP_DESIGN_02 slice E0: the SHADOW host of the enemy-army estimate on the bot's own fog memory. It feeds one
	/// <see cref="EnemyArmyEstimateCore"/> per enemy from what <c>Observe</c> already does and writes the DEV `enemy_estimate` row. Nothing reads the result:
	/// <c>Remembered()</c>, the tables and every place reader behave exactly as before, and with <c>EnemyEstimate</c> off (the code default) no line of this file runs.
	/// Fog honesty: the core is told about a death only by the removal hook below, which judges the event at the tick it happens from what the team could see;
	/// the memory pass itself never reads whether an enemy actor is alive.
	/// </summary>
	internal sealed partial class BotFogMemory
	{
		sealed class EstimateState
		{
			public EnemyArmyEstimateCore Core;
			public int SeenNowValue;
			public int LastCombatSightTick = -1;
			public int CoreSeenTick = -1;
			public int LastAdvanceTick;

			// E1 F3: ids this enemy's table still holds although the unit is another owner's now. Out of the located sum; an entry leaves when the forget step drops the record
			// (it never becomes Unlocated) or when the unit is sighted under this owner again. Bounded by the table.
			public readonly HashSet<uint> Moved = new();
		}

		readonly Dictionary<OpenRA.Player, EstimateState> estimates = new();
		IBotLearnedKnobs estimateKnobs;
		bool estimateKnobsResolved;

		int EstimateKnob(string key, int prior, int min, int max)
		{
			if (!estimateKnobsResolved)
			{
				estimateKnobs = viewer.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				estimateKnobsResolved = true;
			}

			return RefineryLearn.Resolve(estimateKnobs, key, prior, min, max);
		}

		/// <summary>est.own_window_ticks: the sliding window of the bot's own production figures (read by BotSituation each rebuild).</summary>
		internal int EstimateOwnWindowTicks() => EstimateKnob(EnemyEstimateKnobs.OwnWindow, info.EstOwnWindowTicks, 750, 9000);

		// Death evidence 2 (design 2.2 / D1): enemy units the team saw leave the world for good, noted by the hook, used by the next pass. Counted = the removal was already
		// booked (AdvanceEstimate, for a record whose cell the viewer does not see); the note stays while any table holds the id so the forget step does not book it twice.
		// Bounded by the prune in AdvanceEstimate.
		readonly Dictionary<uint, (OpenRA.Player Owner, int Tick, bool Counted)> goneInView = new();
		bool removalHookInstalled;

		// F4 (Fable, review 3eeb4a33): with no reader the estimate is a DEV measuring tool. A release build installs no hook and creates no core; E1 removes this gate with the first reader.
#if CAMEO_DEV_LOGGING
		const bool DevBuild = true;
#else
		const bool DevBuild = false;
#endif

		/// <summary>The estimate runs: the yaml switch is on and this is a DEV build.</summary>
		internal bool EstimateOn => DevBuild && info.EnemyEstimate;

		/// <summary>The DEV/test view of one enemy's core; null while the estimate is off or the enemy has not been observed yet.</summary>
		internal EnemyArmyEstimateCore EstimateCore(OpenRA.Player enemy) =>
			estimates.TryGetValue(enemy, out var state) ? state.Core : null;

		// Called once per Observe of an enemy. Null when the estimate is off (then Observe does nothing extra).
		object EstimatePassBegin(OpenRA.Player enemy)
		{
			if (!EstimateOn)
				return null;

			if (!removalHookInstalled)
			{
				removalHookInstalled = true;
				viewer.World.ActorRemoved += OnActorRemoved;
				viewer.World.ActorAdded += OnActorAdded;
			}

			// The learned settings are applied to the core's Settings once per pass in AdvanceEstimate, the only place it reads them.
			if (!estimates.TryGetValue(enemy, out var state))
				estimates[enemy] = state = new EstimateState { Core = new EnemyArmyEstimateCore() };

			state.SeenNowValue = 0;

			// A death the team saw for a unit the core already holds as Unlocated: the note came after the unit left the table, so only the core can settle it.
			List<uint> settled = null;
			foreach (var pair in goneInView)
				if (pair.Value.Owner == enemy && state.Core.IsUnlocated(pair.Key))
				{
					state.Core.Removed(pair.Key, EnemyArmyEstimateCore.RemovalKind.SeenDying);
					settled ??= new List<uint>();
					settled.Add(pair.Key);
				}

			if (settled != null)
				foreach (var id in settled)
					goneInView.Remove(id);

			return state;
		}

		static bool EstimateUnit(ObservedActor record) => record.Combat && !record.Building && record.Value > 0;

		void EstimateSighted(object host, ObservedActor record, bool knownToTable, bool visibleNow, int tick)
		{
			if (!EstimateUnit(record))
				return;

			var state = (EstimateState)host;

			// E1 F3: a sighting under this owner of a unit that is new to this owner's table (or that had moved away from it) is the evidence of an owner change between
			// enemies. Every other enemy lets the id go, and the sighting takes nothing out of this enemy's latent pool: the unit was already counted as seen.
			var back = state.Moved.Count > 0 && state.Moved.Remove(record.ActorID);
			var fromOther = (!knownToTable || back) && OwnerChangedFromOthers(state, record.ActorID);
			state.Core.Sighted(record.ActorID, record.Value, knownToTable || fromOther);
			if (visibleNow)
			{
				state.SeenNowValue += record.Value;
				state.LastCombatSightTick = tick;
			}
		}

		// ForgetUnseen dropped a record. A combat unit whose old cell the viewer sees empty is alive as far as the bot knows (Unlocated), unless the removal hook
		// noted its death in the team's view. Dropped by the unit timeout with its cell out of view: the old rule stands, the unit leaves the estimate.
		void EstimateForgotten(object host, ObservedActor record, bool inView)
		{
			var state = (EstimateState)host;

			// E1 F3: the record of a unit that changed owner leaves the table without becoming Unlocated and without a removal count.
			if (state.Moved.Count > 0 && state.Moved.Remove(record.ActorID))
			{
				goneInView.Remove(record.ActorID);
				return;
			}

			var seenGone = false;
			if (goneInView.TryGetValue(record.ActorID, out var note))
			{
				goneInView.Remove(record.ActorID);

				// Booked already by AdvanceEstimate while the record still sat in the table: nothing more to do.
				if (note.Counted)
					return;

				seenGone = true;
			}

			if (!EstimateUnit(record))
				return;

			// E1 N4: dropped by the unit timeout with its cell out of view. The old rule stands (the unit leaves the estimate); the drop is counted now.
			if (!inView && !seenGone)
			{
				state.Core.Removed(record.ActorID, EnemyArmyEstimateCore.RemovalKind.Timeout);
				return;
			}

			state.Core.LeftSightInView(record.ActorID, record.Value, record.LastSeenTick, seenGone);
		}

		// D1 (addendum 01): the single place an enemy actor's death is read, at the tick of the removal. A kill disposes the actor at the end of the frame
		// (health dead, then World.Remove raises this event); a sold or deployed actor is flagged WillDispose; an owner change removes and re-adds the actor with
		// neither flag, and a unit entering a transport or garrison is removed with neither flag too. Only the first two are death evidence, and only when a team
		// member's shroud shows the cell at this tick (not CanBeViewedByPlayer: the actor is already out of the world). The other two leave the record to the
		// normal forget step (the old cell is seen empty, so the unit becomes Unlocated at once).
		void OnActorRemoved(Actor actor)
		{
			var owner = actor.Owner;
			if (owner == null || owner == viewer || !tables.TryGetValue(owner, out var table))
				return;

			var id = actor.ActorID;
			var known = (table.TryGetValue(id, out var record) && EstimateUnit(record))
				|| (estimates.TryGetValue(owner, out var state) && state.Core.IsUnlocated(id));
			if (!known)
				return;

			if (!actor.IsDead && !actor.WillDispose)
				return;

			if (CellInTeamView(actor.Location))
				goneInView[id] = (owner, viewer.World.WorldTick, false);
		}

		// E1 F3 (addendum 04): an owner change removes the actor from the world and adds it again under the new owner (Actor.ChangeOwnerSync). The removal above ignores it
		// (neither flag is set), so this is the one place a capture by the viewer's team is noticed: own-team ownership is the bot's own knowledge. Any actor that is not the
		// team's returns after the ownership comparison. For a team actor the cost is O(enemies), two lookups each, and every own production spawn takes this path.
		void OnActorAdded(Actor actor)
		{
			var owner = actor.Owner;
			if (owner == null || estimates.Count == 0 || !(owner == viewer || owner.IsAlliedWith(viewer)))
				return;

			OwnerChangedFromOthers(null, actor.ActorID);
		}

		/// <summary>
		/// E1 F3: every enemy except <paramref name="current"/> lets the id go. An Unlocated record leaves the core; a record its table still holds is marked Moved, so it is
		/// out of the located sum and never becomes Unlocated. No removal count, no death-filter entry, the latent pool untouched. True when any enemy held the id.
		/// </summary>
		bool OwnerChangedFromOthers(EstimateState current, uint id)
		{
			var changed = false;
			foreach (var pair in estimates)
			{
				var other = pair.Value;
				if (other == current)
					continue;

				if (other.Core.IsUnlocated(id))
				{
					other.Core.OwnerChanged(id);
					changed = true;
				}
				else if (!other.Moved.Contains(id) && tables.TryGetValue(pair.Key, out var table) && table.TryGetValue(id, out var held) && EstimateUnit(held))
				{
					other.Moved.Add(id);
					other.Core.OwnerChanged(id);
					changed = true;
				}
			}

			return changed;
		}

		/// <summary>A member of the viewer's team (the viewer included) sees this cell right now.</summary>
		bool CellInTeamView(CPos cell)
		{
			foreach (var member in viewer.World.Players)
				if (!member.NonCombatant && member.Shroud != null && (member == viewer || member.IsAlliedWith(viewer)) && member.Shroud.IsVisible(cell))
					return true;

			return false;
		}

		/// <summary>
		/// One estimate pass for <paramref name="enemy"/>, after Observe: counts the remembered production buildings, refineries and harvesters, decides whether the
		/// enemy's base core is stale, grows the latent pool and writes the DEV row. No-op while the estimate is off.
		/// </summary>
		internal void AdvanceEstimate(OpenRA.Player enemy, int tick, in EstimateOwnInputs own)
		{
			if (!EstimateOn || !estimates.TryGetValue(enemy, out var state))
				return;

			int production = 0, refineries = 0, harvesters = 0;
			long located = 0;
			foreach (var record in Table(enemy).Values)
			{
				if (record.Building)
				{
					if (record.Production)
						production++;
					if (record.Refinery)
						refineries++;
					// E1 (addendum 04): the enemy's base core is seen when any team member sees the cell of a remembered base building. With no remembered base building the core
					// stays stale (the unscouted assumption stands): an empty start cell in view is no knowledge of the enemy's base.
					if (record.BaseBuilding && CellInTeamView(record.Location))
						state.CoreSeenTick = tick;
				}
				else if (record.Harvester)
					harvesters++;

				if (!EstimateUnit(record))
					continue;

				// E1 F3: a unit that is another owner's now is not this enemy's army.
				if (state.Moved.Count > 0 && state.Moved.Contains(record.ActorID))
					continue;

				// F1 (Fable): a death the team saw leaves the located sum at once, even when the viewer does not see the cell at the next pass. It is booked once.
				if (goneInView.TryGetValue(record.ActorID, out var gone) && gone.Owner == enemy)
				{
					if (!gone.Counted)
					{
						state.Core.Removed(record.ActorID, EnemyArmyEstimateCore.RemovalKind.SeenDying);
						goneInView[record.ActorID] = (gone.Owner, gone.Tick, true);
					}

					continue;
				}

				located += record.Value;
			}

			var settings = state.Core.Config;
			settings.HoldTicks = EstimateKnob(EnemyEstimateKnobs.Hold, info.EstHoldTicks, 750, 9000);
			settings.MemoryTicks = Math.Max(settings.HoldTicks + 1, EstimateKnob(EnemyEstimateKnobs.Memory, info.EstMemoryTicks, 3000, 30000));
			settings.UnseenCapTicks = EstimateKnob(EnemyEstimateKnobs.UnseenCap, info.EstUnseenCapTicks, 1500, 9000);
			settings.EnemyProdMirrorPermille = EstimateKnob(EnemyEstimateKnobs.Mirror, info.EstEnemyProdMirrorPermille, 400, 3000);
			settings.ArmySpendShareFloorPermille = EstimateKnob(EnemyEstimateKnobs.SpendShareFloor, info.EstArmySpendShareFloorPermille, 300, 900);
			var baseStaleTicks = EstimateKnob(EnemyEstimateKnobs.BaseStale, info.EstBaseStaleTicks, 1500, 12000);
			var incomePerRefinery = EstimateKnob(EnemyEstimateKnobs.IncomePerRefinery, info.EstIncomePerRefineryMilli, 300, 6000);
			var incomePerHarvester = EstimateKnob(EnemyEstimateKnobs.IncomePerHarvester, info.EstIncomePerHarvesterMilli, 150, 3000);

			var coreStale = state.CoreSeenTick < 0 || tick - state.CoreSeenTick > baseStaleTicks;
			var inputs = new EnemyArmyEstimateCore.Inputs(production, refineries, harvesters, own.ProductionBuildings, own.Refineries, own.Harvesters, coreStale,
				own.RatePerBuildingMilli, incomePerRefinery, incomePerHarvester, own.ArmySpendSharePermille);
			var snapshot = state.Core.Advance(tick, Math.Max(0, tick - state.LastAdvanceTick), inputs);
			state.LastAdvanceTick = tick;

			PruneGone(tick, settings.MemoryTicks);
			WriteEstimateRow(enemy, tick, state, snapshot, located);
		}

		void PruneGone(int tick, int memoryTicks)
		{
			if (goneInView.Count == 0)
				return;

			List<uint> old = null;
			foreach (var pair in goneInView)
				if (tick - pair.Value.Tick > memoryTicks && !(tables.TryGetValue(pair.Value.Owner, out var held) && held.ContainsKey(pair.Key)))
				{
					old ??= new List<uint>();
					old.Add(pair.Key);
				}

			if (old != null)
				foreach (var id in old)
					goneInView.Remove(id);
		}

		void WriteEstimateRow(OpenRA.Player enemy, int tick, EstimateState state, EnemyArmyEstimateCore.Snapshot snapshot, long located)
		{
			var sink = viewer.World.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			var core = state.Core;
			sink.Commit(BotDecisionLine.Begin("decision", tick, "fog_memory")
				.Int("seat", Array.IndexOf(viewer.World.Players, viewer))
				.Str("topic", "enemy_estimate")
				.Int("enemy_seat", Array.IndexOf(viewer.World.Players, enemy))
				.Long("located", located)
				.Long("unlocated", snapshot.Unlocated)
				.Int("unlocated_count", snapshot.UnlocatedCount)
				.Long("unseen", snapshot.Unseen)
				.Long("building_rate_milli", snapshot.BuildingRateMilli)
				.Long("econ_rate_milli", snapshot.EconRateMilli)
				.Int("p_buildings", snapshot.ProductionBuildings)
				.Int("core_stale", snapshot.CoreStale ? 1 : 0)
				.Long("seen_now", state.SeenNowValue)
				.Int("age", state.LastCombatSightTick < 0 ? -1 : tick - state.LastCombatSightTick)
				.Long("unseen_subtracted_beyond_pool", core.UnseenSubtractedBeyondPool)
				.Int("removed_kill", core.RemovedByKill)
				.Int("removed_seen_dying", core.RemovedBySeenDying)
				.Int("removed_age", core.RemovedByAge)
				.Int("removed_timeout", core.RemovedByTimeout)
				.Int("owner_changed", core.OwnerChanges)
				.Int("relocated", core.Relocated));
		}
	}
}
