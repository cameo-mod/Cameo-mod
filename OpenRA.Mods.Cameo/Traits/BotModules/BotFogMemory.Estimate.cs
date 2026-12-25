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
		public const string KillBlindTrust = "est.kill_blind_trust_permille";
		public const string UnlocatedPlace = "est.unlocated_place_permille";
	}

	/// <summary>
	/// E1 F2 (D-3): the seam through which a kill by the bot's own unit reaches the estimate. The caller is the bot's own damage callback (CombatAnalysisBotModule); a kill
	/// is the bot's own knowledge, so no fog rule is involved. It moves to the M3-b kill event when that is on master.
	/// </summary>
	public interface IBotEnemyKillNote
	{
		void NoteEnemyKill(Actor victim);
	}

	/// <summary>The bot's own numbers for one estimate pass (design 02 section 2.4). The income priors are the yaml priors of two learned knobs (the rules derivation N7 was dropped, E1 addendum 02 R2).</summary>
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

			// ESTIMATE_EMPTY_NOT_ZERO_01: the own walk of Observe ran for this enemy in the open pass (EstimatePassBegin sets it, EstimatePublish takes it).
			public bool Walked;

			// ESTIMATE_FROM_TEAM_01: the last pass of this enemy was fed from the team table (EstimateFromTeam), and the records the core holds as placed while it is:
			// the feed's own "known to the table". Null until the board first serves this enemy.
			public bool TeamFed;
			public Dictionary<uint, ObservedActor> TeamHeld;
			public int LastCombatSightTick = -1;
			public int CoreSeenTick = -1;
			public int LastAdvanceTick;

			// E1-c: the tick this state was created (a first pass late in the game = after a load) and what this enemy's last DEV row held.
			public int CreatedTick;
			public EstimateRowCadence.Last Row;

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

			var value = RefineryLearn.Resolve(estimateKnobs, key, prior, min, max);
#if CAMEO_DEV_LOGGING
			EstimateKnobNote(key, prior, value);
#endif
			return value;
		}

		/// <summary>est.own_window_ticks: the sliding window of the bot's own production figures (read by BotSituation each rebuild).</summary>
		internal int EstimateOwnWindowTicks() => EstimateKnob(EnemyEstimateKnobs.OwnWindow, info.EstOwnWindowTicks, 750, 9000);

		/// <summary>est.unlocated_place_permille: the share of the place term of UnlocatedAt that counts (read once per pass, at the frame's start).</summary>
		int EstimatePlacePermille() => EstimateKnob(EnemyEstimateKnobs.UnlocatedPlace, info.EstUnlocatedPlacePermille, 0, 1000);

		// est.kill_blind_trust_permille is resolved once per pass (AdvanceEstimate); the kill note reads the stored value. -1 = no pass yet: the first kill resolves it once.
		int killBlindTrust = -1;

		int KillBlindTrust() => killBlindTrust >= 0 ? killBlindTrust : RefreshKillBlindTrust();

		int RefreshKillBlindTrust() => killBlindTrust = EstimateKnob(EnemyEstimateKnobs.KillBlindTrust, info.EstKillBlindTrustPermille, 0, 1000);

		// E1-c: the DEV row cadence of this bot, and the duration of the last completed pass in microseconds: the estimate's own parts, and the whole enemy loop around them (-1 = not measured: release build or no pass yet).
		readonly EstimateRowCadence estimateRows = new();
		long estimatePassUs = -1;
		long estimateScopeUs = -1;
		int estimatePassRecords = -1;

		// One reused id list for the settle and prune steps of a pass, so the pass allocates nothing in the steady state. Never held across a call.
		readonly List<uint> estimateScratch = new();

		// Death evidence 2 (design 2.2 / D1): enemy units the team saw leave the world for good, noted by the hook, used by the next pass. Counted = the removal was already
		// booked (AdvanceEstimate, for a record whose cell the viewer does not see); the note stays while any table holds the id so the forget step does not book it twice.
		// Bounded by the prune in AdvanceEstimate.
		readonly Dictionary<uint, (OpenRA.Player Owner, int Tick, bool Counted)> goneInView = new();

		// Death evidence 1 (E1 F2): enemy units this bot's own units killed. Leaves = the share per mille of the value that leaves the estimate (1000 when a team member saw
		// the cell, the learned blind trust otherwise). Counted = already booked in the core. A note stays while a table holds the id; bounded by the prune.
		readonly Dictionary<uint, (OpenRA.Player Owner, int Tick, int Leaves, bool Counted)> killed = new();
		bool removalHookInstalled;

		// E1-d (Orchestrator ruling, Fable F4): the estimate is a decision input (the fog-honest unseen army), so it runs in release too. Only its timers and rows are DEV (#if blocks).
		/// <summary>The estimate runs: the yaml switch is on, in DEV and in release alike.</summary>
		internal bool EstimateOn => info.EnemyEstimate;

		// ENEMY-HARVESTER-VALUE-01: the price of one standard harvester, set once at load; 0 = the row is off and harvesters are counted by number.
		internal int HarvesterStandardPrice;

		/// <summary>The DEV/test view of one enemy's core; null while the estimate is off or the enemy has not been observed yet.</summary>
		internal EnemyArmyEstimateCore EstimateCore(OpenRA.Player enemy) =>
			estimates.TryGetValue(enemy, out var state) ? state.Core : null;

		// Called once per Observe of an enemy. Null when the estimate is off (then Observe does nothing extra).
		object EstimatePassBegin(OpenRA.Player enemy)
		{
			if (!EstimateOn)
				return null;

#if CAMEO_DEV_LOGGING
			EstimatePartStart();
#endif
			if (!removalHookInstalled)
			{
				removalHookInstalled = true;
#if CAMEO_DEV_LOGGING
				viewer.World.ActorRemoved += OnActorRemovedTimed;
				viewer.World.ActorAdded += OnActorAddedTimed;
#else
				viewer.World.ActorRemoved += OnActorRemoved;
				viewer.World.ActorAdded += OnActorAdded;
#endif
			}

			// The learned settings are applied to the core's Settings once per pass in AdvanceEstimate, the only place it reads them.
			if (!estimates.TryGetValue(enemy, out var state))
				estimates[enemy] = state = new EstimateState { Core = new EnemyArmyEstimateCore(), CreatedTick = viewer.World.WorldTick };

			state.SeenNowValue = 0;
			state.Walked = true;
			state.TeamFed = false;

			// E1 F2: a kill of a unit the core holds as Unlocated is settled first (same-pass precedence: kill, seen dying, owner change, timeout).
			if (killed.Count > 0)
			{
				estimateScratch.Clear();
				foreach (var note in killed)
					if (note.Value.Owner == enemy && state.Core.IsUnlocated(note.Key))
					{
						state.Core.KillNoted(note.Key, note.Value.Leaves);
						estimateScratch.Add(note.Key);
					}

				foreach (var done in estimateScratch)
					killed.Remove(done);
			}

			// A death the team saw for a unit the core already holds as Unlocated: the note came after the unit left the table, so only the core can settle it.
			estimateScratch.Clear();
			foreach (var pair in goneInView)
				if (pair.Value.Owner == enemy && state.Core.IsUnlocated(pair.Key))
				{
					state.Core.Removed(pair.Key, EnemyArmyEstimateCore.RemovalKind.SeenDying);
					estimateScratch.Add(pair.Key);
				}

			foreach (var id in estimateScratch)
				goneInView.Remove(id);

#if CAMEO_DEV_LOGGING
			EstimatePartStop();
#endif
			return state;
		}

		static bool EstimateUnit(ObservedActor record) => record.Combat && !record.Building && record.Value > 0;

		void EstimateSighted(object host, ObservedActor record, bool knownToTable, bool visibleNow, int tick)
		{
#if CAMEO_DEV_LOGGING
			EstimateRecordNote();
#endif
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
#if CAMEO_DEV_LOGGING
			EstimateRecordNote();
#endif
			var state = (EstimateState)host;

			// E1 F3: the record of a unit that changed owner leaves the table without becoming Unlocated and without a removal count.
			if (state.Moved.Count > 0 && state.Moved.Remove(record.ActorID))
			{
				goneInView.Remove(record.ActorID);
				return;
			}

			// E1 F2: the record of a unit the bot killed leaves the table. The kill is booked once (here, unless a pass booked it already). A full kill ends here; a blind
			// kill below full trust goes on by the normal rules with the rest of its value.
			var value = record.Value;
			if (killed.Count > 0 && killed.TryGetValue(record.ActorID, out var kill))
			{
				killed.Remove(record.ActorID);
				goneInView.Remove(record.ActorID);
				if (!EstimateUnit(record))
					return;

				if (!kill.Counted)
					state.Core.KillNoted(record.ActorID, kill.Leaves);

				if (kill.Leaves >= 1000)
					return;

				value = (int)((long)value * (1000 - kill.Leaves) / 1000);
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

			state.Core.LeftSightInView(record.ActorID, value, record.LastSeenTick, seenGone);
		}

		// D1 (addendum 01): the single place an enemy actor's death is read, at the tick of the removal. A kill disposes the actor at the end of the frame
		// (health dead, then World.Remove raises this event); a sold or deployed actor is flagged WillDispose; an owner change removes and re-adds the actor with
		// neither flag, and a unit entering a transport or garrison is removed with neither flag too. Only the first two are death evidence, and only when a team
		// member's shroud shows the cell at this tick (not CanBeViewedByPlayer: the actor is already out of the world). The other two leave the record to the
		// normal forget step (the old cell is seen empty, so the unit becomes Unlocated at once).
		/// <summary>
		/// E1 F2: this bot's own unit killed <paramref name="victim"/> (the caller checked the attacker's owner and the dead state on its own damage event). Only a unit the
		/// estimate holds for the victim's owner is noted (Located in the table, or Unlocated); a kill of anything else changes nothing (addendum 02 N5). One learned-knob
		/// read and no allocation beyond the note; nothing here scans the world.
		/// </summary>
		internal void NoteKill(Actor victim)
		{
#if CAMEO_DEV_LOGGING
			EstimateKillNoteStart();
			NoteKillBody(victim);
			EstimateKillNoteStop();
#else
			NoteKillBody(victim);
#endif
		}

		void NoteKillBody(Actor victim)
		{
			if (!EstimateOn || victim == null)
				return;

			var owner = victim.Owner;
			if (owner == null || !estimates.TryGetValue(owner, out var state))
				return;

			var id = victim.ActorID;
			if (killed.ContainsKey(id))
				return;

			var known = state.Core.IsUnlocated(id)
				|| (!state.Moved.Contains(id) && EstimatePlaced(owner, state, id, out var record) && EstimateUnit(record));
			if (!known)
				return;

			// A kill a team member saw removes the full value. A blind kill removes the learned share (prior 1000 = the plain rule).
			var seen = victim.OccupiesSpace != null && CellInTeamView(victim.Location);
			var leaves = seen ? 1000 : KillBlindTrust();
			killed[id] = (owner, viewer.World.WorldTick, leaves, false);

			// Kill before seen dying: an older note of the same id is void, and the removal hook below skips a killed id.
			goneInView.Remove(id);
		}

		void OnActorRemoved(Actor actor)
		{
			var owner = actor.Owner;
			if (owner == null || owner == viewer || !estimates.TryGetValue(owner, out var state))
				return;

			var id = actor.ActorID;

			// E1 F2: the kill note already holds this id (the removal follows the kill at the end of the same frame). It is booked once, as a kill.
			if (killed.ContainsKey(id))
				return;

			var known = (EstimatePlaced(owner, state, id, out var record) && EstimateUnit(record))
				|| state.Core.IsUnlocated(id);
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
				else if (!other.Moved.Contains(id) && EstimatePlaced(pair.Key, other, id, out var held) && EstimateUnit(held))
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
			EstimateExpect(enemy);
			if (!EstimateOn || !estimates.TryGetValue(enemy, out var state))
				return;

#if CAMEO_DEV_LOGGING
			EstimatePartStart();
#endif
			int production = 0, refineries = 0, harvesters = 0;
			long located = 0;
			long harvesterValue = 0;

			// E1-b: the centre of the remembered base buildings is the enemy's base point of the published frame (sums as long).
			long baseX = 0, baseY = 0;
			var baseCount = 0;
			foreach (var record in (state.TeamFed ? state.TeamHeld : Table(enemy)).Values)
			{
				if (record.Building)
				{
					if (record.Production)
						production++;
					if (record.Refinery)
						refineries++;
					if (record.BaseBuilding)
					{
						baseX += record.Location.X;
						baseY += record.Location.Y;
						baseCount++;
					}

					// E1 (addendum 04): the enemy's base core is seen when any team member sees the cell of a remembered base building. With no remembered base building the core
					// stays stale (the unscouted assumption stands): an empty start cell in view is no knowledge of the enemy's base.
					if (record.BaseBuilding && CellInTeamView(record.Location))
						state.CoreSeenTick = tick;
				}
				else if (record.Harvester)
				{
					harvesters++;
					harvesterValue += HarvesterValueDemandCA.ValueOf(record.Value);
				}

				if (!EstimateUnit(record))
					continue;

				// E1 F3: a unit that is another owner's now is not this enemy's army.
				if (state.Moved.Count > 0 && state.Moved.Contains(record.ActorID))
					continue;

				// E1 F2: a kill by the bot's own unit leaves the located sum at the next pass, with the cell in view or not. It is booked once; a blind kill below full
				// trust keeps the rest of the value until the record is forgotten.
				if (killed.Count > 0 && killed.TryGetValue(record.ActorID, out var kill) && kill.Owner == enemy)
				{
					if (!kill.Counted)
					{
						state.Core.KillNoted(record.ActorID, kill.Leaves);
						killed[record.ActorID] = (kill.Owner, kill.Tick, kill.Leaves, true);
					}

					located += (long)record.Value * (1000 - kill.Leaves) / 1000;
					continue;
				}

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
			RefreshKillBlindTrust();

			var coreStale = state.CoreSeenTick < 0 || tick - state.CoreSeenTick > baseStaleTicks;

			// ENEMY-HARVESTER-VALUE-01: with the row on both sides are the worth in thousandths of a standard harvester; the income of one harvester keeps its meaning.
			var byValue = HarvesterStandardPrice > 0;
			if (byValue)
				harvesters = HarvesterWorthCA.Worth(harvesterValue, HarvesterStandardPrice);

			var inputs = new EnemyArmyEstimateCore.Inputs(production, refineries, harvesters, own.ProductionBuildings, own.Refineries, own.Harvesters, coreStale,
				own.RatePerBuildingMilli, incomePerRefinery, incomePerHarvester, own.ArmySpendSharePermille, byValue ? HarvesterWorthCA.One : 1);
			var snapshot = state.Core.Advance(tick, Math.Max(0, tick - state.LastAdvanceTick), inputs);
			state.LastAdvanceTick = tick;

			// E1-b: this enemy's numbers go into the open pass's frame (published whole by EstimateFrameEnd).
			EstimatePublish(enemy, state, snapshot, located, baseX, baseY, baseCount);

			PruneGone(tick, settings.MemoryTicks);
			PruneKilled(tick, settings.MemoryTicks);
			WriteEstimateRow(enemy, tick, state, snapshot, located);
#if CAMEO_DEV_LOGGING
			EstimatePartStop();
#endif
		}

		void PruneGone(int tick, int memoryTicks)
		{
			if (goneInView.Count == 0)
				return;

			estimateScratch.Clear();
			foreach (var pair in goneInView)
				if (tick - pair.Value.Tick > memoryTicks && !EstimateHolds(pair.Value.Owner, pair.Key))
				{
					estimateScratch.Add(pair.Key);
				}

			foreach (var id in estimateScratch)
				goneInView.Remove(id);
		}

		// E1 F2: a kill note older than the memory time whose id no table holds any more (its enemy was never passed again) is dropped.
		void PruneKilled(int tick, int memoryTicks)
		{
			if (killed.Count == 0)
				return;

			estimateScratch.Clear();
			foreach (var note in killed)
				if (tick - note.Value.Tick > memoryTicks && !EstimateHolds(note.Value.Owner, note.Key))
				{
					estimateScratch.Add(note.Key);
				}

			foreach (var id in estimateScratch)
				killed.Remove(id);
		}

		// E1-c (design section 6): the row is written every EstimateRowCadence.RegularTicks per enemy, and at once on a move of more than a tenth (capped per bot).
		// `estimate` is what the seam publishes as EnemyArmy. `pass_us`, `scope_us` and `pass_records` are the last completed pass, -1 before the first one ends (DEV only). `pass_records` = the
		// per-record calls inside Observe, whose time is in scope_us and not in pass_us. `restart` marks the first row of a late-started state: after a load (the estimate
		// is not saved, D-4), for an enemy that appears late through a relation change, or when the first fogged pass comes late.
		// `income_prior` says where the two income priors came from: always yaml. The derivation from the public rules (N7) was dropped by E1 addendum 02 R2: the travel part of a harvest
		// cycle is map data, so a nominal cycle would be a hidden fixed number. The two learned income knobs carry it; the field stays so a later source is visible.
		void WriteEstimateRow(OpenRA.Player enemy, int tick, EstimateState state, EnemyArmyEstimateCore.Snapshot snapshot, long located)
		{
			var sink = viewer.World.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

#if CAMEO_DEV_LOGGING
			EstimateRowTimerStart();
			WriteEstimateKnobsRow(sink, tick);
#endif
			var first = !state.Row.Written;
			var verdict = estimateRows.Decide(ref state.Row, tick, located, snapshot.Unlocated, snapshot.Unseen);
			if (verdict != EstimateRowCadence.Verdict.None)
			{
				var core = state.Core;
				sink.Commit(BotDecisionLine.Begin("decision", tick, "fog_memory")
					.Int("seat", Array.IndexOf(viewer.World.Players, viewer))
					.Str("topic", "enemy_estimate")
					.Int("enemy_seat", Array.IndexOf(viewer.World.Players, enemy))
					.Str("why", verdict == EstimateRowCadence.Verdict.Regular ? "regular" : "change")
					.Long("estimate", EnemyEstimateFrame.SatAdd(located, EnemyEstimateFrame.SatAdd(snapshot.Unlocated, snapshot.Unseen)))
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
					.Int("kill_blind", core.KillBlind)
					.Int("relocated", core.Relocated)
					.Str("income_prior", "yaml")
					.Str("dist", "line")
					.Int("restart", first && EstimateRestart.Late(state.CreatedTick, info.SnapshotInterval) ? 1 : 0)
					.Long("pass_us", estimatePassUs)
					.Long("scope_us", estimateScopeUs)
					.Int("pass_records", estimatePassRecords)
					.Int("rows_capped", estimateRows.RowsCapped));
			}

#if CAMEO_DEV_LOGGING
			EstimateRowTimerStop();
#endif
		}
	}

	/// <summary>E1-c: a state whose first pass comes later than two rebuild intervals is late-started: a load, an enemy that appeared late, or a late first fogged pass (a new game passes every enemy within the first interval).</summary>
	internal static class EstimateRestart
	{
		public static bool Late(int createdTick, int snapshotInterval) => createdTick > 2 * Math.Max(1, snapshotInterval);
	}
}
