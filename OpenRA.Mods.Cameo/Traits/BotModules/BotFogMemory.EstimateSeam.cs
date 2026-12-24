#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

// BOT_ARMY_ESTIMATE E1-b (design a6f14862 section 3; addendum 03 items 2 and 4; addendum 05 items 2 and 4): the published side of the estimate.
// One pass = one rebuild of the fog memory over all enemies. The pass fills the back frame (per-enemy numbers, the total, the candidate start cells) and
// EstimateFrameEnd swaps one reference. Readers (IBotEnemyStrengthEstimate on MasterAiBotModule) see the previous pass or the new one, never a half-written one.
// Terra item 2: there is no cached candidate set and so nothing to invalidate. The candidates are written again at every pass from the relations and home
// cells of that moment, into storage that is allocated once (map spawn count) and never resized.
// Terra item 4: relations are read once, at the start of the pass; the frame is published whole.
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	internal sealed partial class BotFogMemory
	{
		EnemyEstimateFrame estimateFront;
		EnemyEstimateFrame estimateBack;
		Dictionary<OpenRA.Player, int> estimateSlots;
		CPos[] estimateSpawns;
		bool estimatePassOpen;
		bool estimatePublished;

		/// <summary>The published pass; null while the last pass did not write every living enemy (also before the first pass and after a load).</summary>
		internal EnemyEstimateFrame EstimateCurrent
		{
			get
			{

#if CAMEO_DEV_LOGGING
				EstimateSeamReads++;
#endif
				return estimatePublished ? estimateFront : null;
			}
		}

		/// <summary>The place query of the seam on the published frame; 0 while not armed. The caller clamps the cell to the map. DEV builds time and count it.</summary>
		internal long EstimateUnlocatedAt(CPos cell)
		{
			var frame = EstimateCurrent;
			if (frame == null)
				return 0;


#if CAMEO_DEV_LOGGING
			return EstimateUnlocatedAtTimed(frame, cell);
#else
			return frame.UnlocatedAt(cell);
#endif
		}

		/// <summary>The estimate runs and the last pass wrote every living enemy.</summary>
		internal bool EstimateArmed => EstimateOn && estimatePublished;

		/// <summary>The slot of a player in the frames: its index in world.Players. -1 before the first pass or for an unknown player. One dictionary read, no loop.</summary>
		internal int EstimateSlot(OpenRA.Player player) =>
			player != null && estimateSlots != null && estimateSlots.TryGetValue(player, out var slot) ? slot : -1;

		/// <summary>
		/// Start of a pass (BotSituation, before the enemy loop). The first call allocates the two frames, the slot map and the map's spawn cells: once, on the load
		/// path. Every call writes the candidate start cells again, in map spawn order: each spawn cell that is not the home cell of the viewer or of a player allied
		/// with the viewer right now. Cost: spawn count x players, integer compares, no allocation.
		/// </summary>
		internal void EstimateFrameBegin(int tick)
		{
			if (!EstimateOn)
				return;

#if CAMEO_DEV_LOGGING
			EstimatePassTimerStart(tick);
			EstimatePartStart();
#endif
			var world = viewer.World;
			if (estimateBack == null)
			{
				estimateSpawns = world.Map.ActorDefinitions.Where(d => d.Value.Value == "mpspawn")
					.Select(d => new ActorReference(d.Value.Value, d.Value).Get<LocationInit>().Value).ToArray();
				estimateSlots = new Dictionary<OpenRA.Player, int>();
				for (var i = 0; i < world.Players.Length; i++)
					estimateSlots[world.Players[i]] = i;

				estimateFront = new EnemyEstimateFrame(world.Players.Length, estimateSpawns.Length);
				estimateBack = new EnemyEstimateFrame(world.Players.Length, estimateSpawns.Length);
			}

			estimateBack.Begin(tick, viewer.HomeLocation, EstimatePlacePermille());
			foreach (var spawn in estimateSpawns)
			{
				var teamHome = false;
				foreach (var member in world.Players)
					if ((member == viewer || member.IsAlliedWith(viewer)) && member.HomeLocation == spawn)
					{
						teamHome = true;
						break;
					}

				if (!teamHome)
					estimateBack.AddCandidate(spawn);
			}

			estimatePassOpen = true;
#if CAMEO_DEV_LOGGING
			EstimatePartStop();
#endif
		}

		/// <summary>ESTIMATE_EMPTY_NOT_ZERO_01: a living enemy of the open pass (AdvanceEstimate, for every enemy, fed or not). The pass is published only when each one was written.</summary>
		void EstimateExpect(OpenRA.Player enemy)
		{
			if (estimatePassOpen && enemy.WinState != WinState.Lost)
				estimateBack.ExpectEnemy(EstimateSlot(enemy));
		}

		/// <summary>
		/// One enemy's numbers of the open pass (AdvanceEstimate, after the core advanced). A defeated enemy is not written, so it reads 0 and is not in the total.
		/// The base point is the centre of the remembered base buildings (sums as long, truncating division).
		/// </summary>
		void EstimatePublish(OpenRA.Player enemy, EstimateState state, in EnemyArmyEstimateCore.Snapshot snapshot, long located, long baseX, long baseY, int baseCount)
		{
			if (!estimatePassOpen || enemy.WinState == WinState.Lost)
				return;

			// The team board served this enemy, so the own walk fed nothing in this pass: old numbers are not an estimate of now. The enemy stays unwritten.
			if (!state.Walked)
				return;

			state.Walked = false;
			var unplaced = EnemyEstimateFrame.SatAdd(snapshot.Unlocated, snapshot.Unseen);
			var centre = baseCount > 0 ? new CPos((int)(baseX / baseCount), (int)(baseY / baseCount)) : CPos.Zero;
			estimateBack.SetEnemy(EstimateSlot(enemy), EnemyEstimateFrame.SatAdd(located, unplaced), unplaced, state.SeenNowValue, state.Core.RateMilli,
				state.LastCombatSightTick, baseCount > 0, centre);
		}

		/// <summary>End of a pass (BotSituation, after the enemy loop): the back frame becomes the published one. One reference swap. A pass that missed a living enemy is not published: every reader keeps its own value.</summary>
		internal void EstimateFrameEnd()
		{
			if (!estimatePassOpen)
				return;

#if CAMEO_DEV_LOGGING
			EstimatePartStart();
#endif
			estimatePassOpen = false;
			(estimateFront, estimateBack) = (estimateBack, estimateFront);
			estimatePublished = estimateFront.Complete();
#if CAMEO_DEV_LOGGING
			EstimatePartStop();
			EstimatePassTimerStop();
#endif
		}
	}
}
