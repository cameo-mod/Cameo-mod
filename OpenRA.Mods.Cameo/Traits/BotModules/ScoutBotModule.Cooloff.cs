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
	// no enemy actor, trait or order is read. DEV records only completed follow-ups.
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
		/// K3 + R_OBS_GAP_01 47cb4f3a C2: the region assigned at <paramref name="assignedTick"/> is served when a remembered enemy building in it was seen live after the
		/// assignment or first seen after it, AND lies within the scout's own vision reach (a building another unit keeps in view does not serve a far scout). Asked only
		/// at the scout's retarget, so served never shortens RetargetTicks. <paramref name="downFirstSeen"/> = the first-seen tick of a serving building first seen inside the
		/// region's learned cool-off (N2 down), else -1. Cost: one pass over the remembered tables; the distance and region tests run only after the tick test.
		/// </summary>
		bool RegionServed(RegionMemory regions, Actor scout, int region, int assignedTick, out int downFirstSeen)
		{
			downFirstSeen = -1;
			var situation = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation;
			if (situation?.Enemies == null)
			{
#if CAMEO_DEV_LOGGING
				cooloffCredit?.Invalidate();
#endif
				return false;
			}

			var hasWindow = regionCooloff.TryGet(region, out var window);
			var served = false;
			var scoutCell = scout.Location;
			var vision = VisionCells(scout);
			System.Func<CPos, int> indexOf = regions.IndexOf;
			foreach (var enemy in situation.Enemies.Keys)
				if (ScoutRegionCooloff.ScanServed(situation.Remembered(enemy), indexOf, region, assignedTick, scoutCell, vision, hasWindow, window, ref served, ref downFirstSeen))
					break;

			return served;
		}

		/// <summary>
		/// The scout leaves its target region at its retarget (ScoutRegionCooloff.EndLook): served = a short cool-off of RetargetTicks (no bounce back, C2) and the N2 down
		/// row; not served = the N2 up row, then the learned cool-off.
		/// </summary>
		void EndRegionLook(int region, int assignedTick, bool served, int downFirstSeen, int tick)
		{
			var ticks = served ? Info.RetargetTicks : RegionCooloffTicksLearned;
			var signal = regionCooloff.EndLook(region, assignedTick, served, downFirstSeen, tick, ticks, Info.RetargetTicks, out var previous);
#if CAMEO_DEV_LOGGING
			cooloffCredit?.Finish(region, assignedTick, tick, previous, signal);
#endif
			if (signal == ScoutRegionCooloff.Signal.Down)
				RecordCooloffSignal("down", region, previous, assignedTick, downFirstSeen, tick);
			else if (signal == ScoutRegionCooloff.Signal.Up)
				RecordCooloffSignal("up", region, previous, assignedTick, -1, tick);

			if (!served)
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

#if CAMEO_DEV_LOGGING
	public partial class ScoutBotModule : IBotLearnSignals
	{
		readonly ScoutCooloffCredit cooloffCredit;

		void IBotLearnSignals.CollectLearnSignals(in LearnGameEnd end, ICollection<LearnSignal> into)
		{
			cooloffCredit?.Collect(end, into, CameoTelemetry.Enabled(world) ? player.InternalName : null);
		}
	}

	internal sealed class ScoutCooloffCredit
	{
		readonly LearnEpisodes<ScoutRegionCooloff.Window> episodes = new();
		readonly LearnEpisodes<ScoutRegionCooloff.Window>.Channel cooldown;

		public ScoutCooloffCredit()
		{
			cooldown = episodes.Register(ScoutRegionCooloff.Knob, 3);
		}

		public long Censored => cooldown.Censored;
		public void ObserveGate(bool on) => cooldown.Observe(on);
		public void Invalidate() => cooldown.Observe(false);
		public void ResetPending() => episodes.Expire(long.MaxValue);

		public void Assign(int region, int tick, long deadline, ScoutRegionCooloff.Window previous)
		{
			if (previous.Learned)
				episodes.Start(region, cooldown, tick, deadline, previous);
			else
				episodes.Close(region, tick, 0);
		}

		public void Finish(int region, int assigned, int tick, ScoutRegionCooloff.Window previous, ScoutRegionCooloff.Signal outcome)
		{
			if (!episodes.TryRead(region, out var start, out var saved))
				return;

			var same = start == assigned && previous.Learned && saved.Start == previous.Start && saved.End == previous.End;
			episodes.Close(region, tick, !same ? 0 : outcome == ScoutRegionCooloff.Signal.Up ? 1 :
				outcome == ScoutRegionCooloff.Signal.Down ? -1 : 0);
		}

		public void Collect(in LearnGameEnd end, ICollection<LearnSignal> into, string seat = null) => episodes.Collect(end, into, seat);
	}
#endif
}
