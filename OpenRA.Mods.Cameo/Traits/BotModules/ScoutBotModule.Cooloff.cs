#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// OBSERVATION-GAP P0 (ablation row scout_region_cooloff; OBSERVATION_GAP_P0_FABLE_DELTA_02 K3, DELTA_03 0cb456df N2/N3): see ScoutRegionCooloff.
	// Fog-honest: "served" reads only the bot's own fog memory (BotSituation.Remembered: live sightings that passed CanBeViewedByPlayer plus the frozen layer);
	// no enemy actor, trait or order is read. The knob stays at its prior until a learning-signal provider lands (Fable review 0cb456df, note N2): only the resolve
	// through the learned-knob seam and the DEV signal rows are here, no training plumbing.
	public partial class ScoutBotModule
	{
		AblationLatch ablateRegionCooloff;
		bool RegionCooloffOn => Info.RegionCooloffEnabled && !ablateRegionCooloff.Off(player, AblationIds.ScoutRegionCooloff);

		readonly ScoutRegionCooloff regionCooloff = new();
		readonly HashSet<int> cooloffExcluded = new();

		IBotLearnedKnobs scoutKnobs;
		bool scoutKnobsResolved;
		IBotLearnedKnobs ScoutKnobs
		{
			get
			{
				if (!scoutKnobsResolved)
				{
					scoutKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
					scoutKnobsResolved = true;
				}

				return scoutKnobs;
			}
		}

		const int CooloffKnobRefreshTicks = 250;
		int cooloffKnobTick = int.MinValue;
		int cooloffKnobTicks;

		// The learned cool-off (knob scout.region_cooloff_ticks, bounds 750..9000, prior Info.RegionCooloffTicks): refreshed at most every 250 ticks, read through the
		// learned-knob seam the refinery and crawl knobs use. No provider or no stored value = the prior.
		int RegionCooloffTicksLearned
		{
			get
			{
				var tick = world.WorldTick;
				if (cooloffKnobTick == int.MinValue || tick - cooloffKnobTick >= CooloffKnobRefreshTicks || tick < cooloffKnobTick)
				{
					cooloffKnobTick = tick;
					cooloffKnobTicks = RefineryLearn.Resolve(ScoutKnobs, ScoutRegionCooloff.Knob, ScoutRegionCooloff.ClampTicks(Info.RegionCooloffTicks),
						ScoutRegionCooloff.MinTicks, ScoutRegionCooloff.MaxTicks);
				}

				return cooloffKnobTicks;
			}
		}

		/// <summary>
		/// K3: the region assigned at <paramref name="assignedTick"/> is served when a remembered enemy building in it was seen live after the assignment or first seen after it.
		/// <paramref name="downFirstSeen"/> is the first-seen tick of a serving building first seen inside the region's cool-off window (the N2 down signal), else -1.
		/// Cost: one pass over the remembered tables; the region lookup runs only for records that pass the tick test.
		/// </summary>
		bool RegionServed(RegionMemory regions, int region, int assignedTick, out int downFirstSeen)
		{
			downFirstSeen = -1;
			var situation = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation;
			if (situation?.Enemies == null)
				return false;

			var hasWindow = regionCooloff.TryGet(region, out var window);
			var served = false;
			foreach (var enemy in situation.Enemies.Keys)
			{
				foreach (var seen in situation.Remembered(enemy))
				{
					if (!ScoutRegionCooloff.Serves(seen.Building, seen.FirstSeenTick, seen.LastSeenTick, assignedTick))
						continue;

					if (regions.IndexOf(seen.Location) != region)
						continue;

					served = true;
					if (!hasWindow)
						return true;

					if (ScoutRegionCooloff.DownSignal(window, seen.FirstSeenTick))
					{
						downFirstSeen = seen.FirstSeenTick;
						return true;
					}
				}
			}

			return served;
		}

		/// <summary>
		/// The scout leaves its target region (served, or retargeted unserved). Served: the region's cool-off record is dropped (after the N2 down row when a serving building
		/// was first seen inside it). Not served: the N2 up row when it was re-assigned within 750 ticks after its last cool-off ended, then a new cool-off starts now.
		/// </summary>
		void EndRegionLook(int region, int assignedTick, bool served, int downFirstSeen, int tick)
		{
			var hasWindow = regionCooloff.TryGet(region, out var window);
			if (served)
			{
				if (hasWindow)
				{
					if (downFirstSeen >= 0)
						RecordCooloffSignal("down", region, window, assignedTick, downFirstSeen, tick);

					regionCooloff.Forget(region);
				}

				return;
			}

			if (hasWindow && ScoutRegionCooloff.UpSignal(window, assignedTick))
				RecordCooloffSignal("up", region, window, assignedTick, -1, tick);

			var ticks = RegionCooloffTicksLearned;
			regionCooloff.Start(region, tick, ticks);
			RecordCooloffStart(region, assignedTick, ticks, tick);
		}

#if CAMEO_DEV_LOGGING
		CameoLogHub decisionHub;
		bool decisionHubSearched;

		bool ScoutDecisionLogOn
		{
			get
			{
				if (!decisionHubSearched)
				{
					decisionHubSearched = true;
					decisionHub = world.WorldActor.TraitOrDefault<CameoLogHub>();
				}

				return decisionHub?.Decisions.Enabled == true;
			}
		}

		int ScoutSeat => System.Array.IndexOf(world.Players, player);
#endif

		// N2 outcome signal of scout.region_cooloff_ticks (DEV decision log only; observation, no training here): dir=down (looked away too long) or up (too short).
		void RecordCooloffSignal(string dir, int region, ScoutRegionCooloff.Window window, int assignedTick, int firstSeen, int tick)
		{
#if CAMEO_DEV_LOGGING
			if (!ScoutDecisionLogOn)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, "scout")
				.Int("seat", ScoutSeat)
				.Str("decision", "scout_cooloff_signal")
				.Str("knob", ScoutRegionCooloff.Knob)
				.Str("dir", dir)
				.Int("region", region)
				.Int("cooloff_start", window.Start)
				.Int("cooloff_end", window.End)
				.Int("assigned_tick", assignedTick)
				.Int("first_seen", firstSeen));
#endif
		}

		// A region left unserved starts cooling (DEV decision log only): the list is visible in the log.
		void RecordCooloffStart(int region, int assignedTick, int ticks, int tick)
		{
#if CAMEO_DEV_LOGGING
			if (!ScoutDecisionLogOn)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, "scout")
				.Int("seat", ScoutSeat)
				.Str("decision", "scout_region_cooloff")
				.Int("region", region)
				.Int("assigned_tick", assignedTick)
				.Int("cooloff_ticks", ticks)
				.Int("listed", regionCooloff.Count));
#endif
		}
	}
}
