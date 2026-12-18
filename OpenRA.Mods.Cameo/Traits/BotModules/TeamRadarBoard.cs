#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Diagnostics;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 5 slice 4 (row bwm_team_radar_tracks, neutral, telemetry only): the radar picture one team shares, a <see cref="TeamBrain"/> board
	/// (<c>TeamBrain.For(world, player).Board&lt;TeamRadarBoard&gt;()</c>). Bot state, never hashed. It holds two things and no more:
	/// the FRAME (the actors in range of the team's ranged-GPS providers, walked once per refresh interval by whichever member refreshes first) and the TRACK table
	/// (a drift record per actor, folded by whichever member's dot test admitted the actor). What a member may SEE is not shared: each member keeps applying the render effect's own dot
	/// predicate for itself, so its contacts equal the dots its own human could see; only the walk and the drift bookkeeping, identical for every ally, are done once.
	/// Bounded: the track table is capped at <see cref="MaxTracks"/> and aged by the grace; the frame list is rebuilt every interval and cleared at its start.
	/// </summary>
	public sealed class TeamRadarBoard
	{
		/// <summary>Safety cap of the shared track table (a mechanical bound, not a behaviour number). A full table gives later actors zero drift until the aged-out ones free a slot.</summary>
		public const int MaxTracks = 4096;

		internal readonly Dictionary<uint, RadarContactsBotModule.Track> Tracks = new();
		internal readonly List<Actor> Candidates = new();

		/// <summary>The tick of the last frame walk; -1 = no frame yet.</summary>
		internal int FrameTick = -1;

		/// <summary>The provider count of the last frame walk, for every member's snapshot.</summary>
		internal int FrameProviders;

		/// <summary>How often a new actor was refused a track because the table was full (review N1 of slice 4: a full table must be visible). Counted always (one int), reported by the DEV line only.</summary>
		internal int FullRefusals;

		int fullReportedTick = -1;
		int fullReportedCount;

		/// <summary>DEV only: at most one debug.log line per 1500 ticks while refusals are growing. Compiled out of a release build.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		internal void ReportFullDev(int tick)
		{
			if (FullRefusals == fullReportedCount || (fullReportedTick >= 0 && tick - fullReportedTick < 1500))
				return;

			fullReportedTick = tick;
			fullReportedCount = FullRefusals;
			Log.Write("debug", "Radar track table full: refusals=" + FullRefusals + ", cap=" + MaxTracks + ", tracks=" + Tracks.Count + ", tick=" + tick);
		}

		/// <summary>True while the frame of <paramref name="frameTick"/> still serves a refresh at <paramref name="tick"/>: it is younger than one refresh interval (the staleness each bot already had on its own list).</summary>
		internal static bool FrameCurrent(int frameTick, int tick, int intervalTicks) =>
			frameTick >= 0 && tick >= frameTick && tick - frameTick < intervalTicks;

		/// <summary>Opens a new frame (and clears the candidate list) when the last one is no longer current. True = the caller walks the providers into <see cref="Candidates"/>.</summary>
		internal bool TryBeginFrame(int tick, int intervalTicks)
		{
			if (FrameCurrent(FrameTick, tick, intervalTicks))
				return false;

			FrameTick = tick;
			FrameProviders = 0;
			Candidates.Clear();
			return true;
		}

		/// <summary>Drops the tracks whose last fold is older than the grace (a dot dark that long re-enters fresh).</summary>
		internal void AgeTracks(int tick, int graceTicks)
		{
			List<uint> stale = null;
			foreach (var (id, t) in Tracks)
				if (tick - t.Tick > graceTicks)
					(stale ??= new List<uint>()).Add(id);
			if (stale != null)
				foreach (var id in stale)
					Tracks.Remove(id);
		}

		/// <summary>
		/// Folds one admitted sighting into the shared track and returns it (null = the table is full and the actor has none yet). A new track anchors at the sighting with zero drift;
		/// an older one is folded only once the anchor is at least <paramref name="minFoldTicks"/> old, so several allies sighting the same actor inside one interval do not
		/// shorten the drift baseline: the velocity always spans a full refresh interval, as it did for one bot alone.
		/// </summary>
		internal RadarContactsBotModule.Track Sample(uint id, CPos cell, int tick, int minFoldTicks)
		{
			if (!Tracks.TryGetValue(id, out var track))
			{
				if (Tracks.Count >= MaxTracks)
				{
					FullRefusals++;
					return null;
				}

				Tracks[id] = track = new RadarContactsBotModule.Track { Cell = cell, Tick = tick };
				return track;
			}

			if (tick - track.Tick >= minFoldTicks)
				RadarContactsBotModule.UpdateTrack(track, cell, tick);

			return track;
		}
	}
}
