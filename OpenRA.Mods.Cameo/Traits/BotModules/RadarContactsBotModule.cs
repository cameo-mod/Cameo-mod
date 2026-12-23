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

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Effects;
using BotSlotPhases = OpenRA.Mods.CA.Traits.BotSlotPhases;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>The last refresh's contact picture, for the situation log. Rebuilt every refresh.</summary>
	public sealed class RadarContactsSnapshot
	{
		public int Tick, Providers;
		public BotRadarContact[] Contacts = Array.Empty<BotRadarContact>();
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("Radar contacts (RADAR-A): the bot-side equivalent of a human watching the ranged-GPS dots.",
		"Each refresh enumerates the own/allied RangedGpsWatcher provider lists (player-actor trait reads,",
		"never a world scan) and keeps the actors that pass the SAME predicate the render effect applies",
		"for a human viewer — CameoRangedGpsDotEffect.ShouldRenderDot branch-for-branch. Contacts carry",
		"only cell, tick, drift velocity, the icon class and the owner colour a human would see; no type,",
		"no health, no ActorID. A PURE PROVIDER: publishes IBotRadarContacts and the situation-log",
		"snapshot, issues no orders, and phase A has no consumers. `genericbot && radar_contacts`: off on",
		"master until the increment A/B arms it (switch group AI_radar_contacts).")]
	public class RadarContactsBotModuleInfo : ConditionalTraitInfo
	{
		[Desc("Ticks between contact refreshes — the cadence at which a human could write the radar down.")]
		public readonly int ContactsIntervalTicks = 25;

		[Desc("World ticks a contact's last sighting survives for velocity after the actor leaves every",
			"disc (a dot blinking out and back in keeps its drift; a long-gone one re-enters fresh).")]
		public readonly int TrackGraceTicks = 250;

		[Desc("ARCH-018 row radar_fog_safe (armed for generic only in ai.yaml): the dot's portrait term is the sim-side",
			"form (frozen record valid, fogged, not shrouded) in place of the render-tick FrozenActor.HasRenderables.",
			"Everything else is the renderer's own predicate, so the contact set equals the drawn dot set. Off = classic.")]
		public readonly bool FogSafeAdmission = false;

		[Desc("BOT-WORLD-MODEL-01 step 5 slice 4 (row bwm_team_radar_tracks, neutral, telemetry only): the team keeps ONE radar frame and ONE track table on its brain (TeamRadarBoard).",
			"The provider walk runs once per refresh interval for the whole team and every member's drift is read from the shared table; each member still applies the dot predicate for itself,",
			"so its contacts are exactly the dots it would see. False = every bot walks the providers and keeps its own tracks (the old path).")]
		public readonly bool TeamTracks01 = false;

		public override object Create(ActorInitializer init) { return new RadarContactsBotModule(init.Self, this); }
	}

	public class RadarContactsBotModule : ConditionalTrait<RadarContactsBotModuleInfo>, IBotTick, IBotRadarContacts
	{
		// Internal velocity memory keyed by ActorID — the key never leaves this type;
		// contacts expose drift only, no identity.
		internal sealed class Track
		{
			public CPos Cell;
			public int Tick;
			public int VXPerKilotick, VYPerKilotick;
		}

		readonly World world;
		readonly OpenRA.Player player;
		readonly Dictionary<uint, Track> tracks = new();
		readonly List<BotRadarContact> contacts = new();
		IReadOnlyList<BotRadarContact> published = Array.Empty<BotRadarContact>();
		int nextRefreshTick;
		bool phaseSeeded;
		AblationLatch ablateFogSafe; // ARCH-018 row radar_fog_safe
		AblationLatch ablateTeamTracks; // ABLATE-01 hook bwm_team_radar_tracks
		readonly List<Actor> scratch = new(); // the old path's candidate list, cleared after every refresh
		TeamRadarBoard teamBoard; // resolved at the first refresh with the row on; null = the old per-bot path
		TeamRadarBoard activeBoard; // the board of the refresh in progress (null outside Refresh and on the old path)

		// Fog-safe portrait term on: the row is armed in the yaml and not ablated for this owner.
		bool FogSafeOn => Info.FogSafeAdmission && !ablateFogSafe.Off(player, AblationIds.RadarFogSafe);

		public RadarContactsSnapshot Snapshot { get; private set; }

		public RadarContactsBotModule(Actor self, RadarContactsBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
			_ = ablateTeamTracks.Off(player, AblationIds.TeamRadarTracks); // LATCH-LOAD-01: resolved at creation, never first from the refresh
		}

		bool TeamTracksOn => Info.TeamTracks01 && !ablateTeamTracks.Off(player, AblationIds.TeamRadarTracks);

		IReadOnlyList<BotRadarContact> IBotRadarContacts.Contacts => published;

		// Pure, for tests: fixed-point drift in cells x1000 per tick (the situation
		// log's vx_per_kilotick convention).
		internal static int VelocityPerKilotick(int delta, int ticks)
		{
			return ticks > 0 ? delta * 1000 / ticks : 0;
		}

		// Pure, for tests: fold a sighting into the track — first sighting anchors
		// position with zero drift, later ones update drift from the delta. Same
		// tick updates position but keeps the older velocity (no dt to divide by).
		internal static void UpdateTrack(Track track, CPos cell, int tick)
		{
			if (tick == track.Tick)
			{
				track.Cell = cell;
				return;
			}

			track.VXPerKilotick = VelocityPerKilotick(cell.X - track.Cell.X, tick - track.Tick);
			track.VYPerKilotick = VelocityPerKilotick(cell.Y - track.Cell.Y, tick - track.Tick);
			track.Cell = cell;
			track.Tick = tick;
		}

		// Pure, for tests. The sim-side portrait term (ARCH-018 row): a frozen record that is valid, fogged and not
		// shrouded. The renderer's term is FrozenActor.HasRenderables (not shrouded and renderables present), which
		// reads render-tick state the simulation must not depend on.
		internal static bool PortraitVisibleSimSide(bool hasRecord, bool valid, bool fogged, bool shrouded)
		{
			return hasRecord && valid && fogged && !shrouded;
		}

		void IBotTick.BotTick(IBot bot)
		{
			if (IsTraitDisabled)
				return;

			// QW-B: the first refresh waits for the bot's phase (0, the old initial value, unless the bot phase-offsets its timers).
			if (!phaseSeeded)
			{
				phaseSeeded = true;
				var radarPhase = BotSlotPhases.Resolve(bot, Math.Max(1, Info.ContactsIntervalTicks), 0);
				nextRefreshTick = radarPhase <= world.WorldTick ? 0 : radarPhase; // 0 = unarmed: first visit fires, reload v + K
			}

			var tick = world.WorldTick;
			if (!BotPeriod.CarryDue(ref nextRefreshTick, tick, Info.ContactsIntervalTicks))
				return;

			Refresh(tick);
		}

		// The provider walk: the actors in range of this player's and its allies' enabled cameo providers, each once, in walk order.
		int WalkProviders(List<Actor> into)
		{
			var providerCount = 0;
			var seen = new HashSet<uint>();
			foreach (var p in world.Players)
			{
				if (p != player && !BotTeam.SameTeam(player, p))
					continue;

				var allied = p.PlayerActor?.TraitOrDefault<RangedGpsWatcher>();
				if (allied == null)
					continue;

				foreach (var provider in allied.Providers)
				{
					// Only cameo providers expose their proximity list; engine
					// providers (none in cameo rules) cannot be enumerated and
					// are skipped rather than scanned for.
					if (provider is not CameoRangedGpsProvider cp)
						continue;

					var self = cp.Self;
					if (self.IsDead || !self.IsInWorld || cp.IsTraitDisabled)
						continue;

					providerCount++;
					foreach (var a in cp.ActorsInRange)
						if (a.IsInWorld && !a.IsDead && seen.Add(a.ActorID))
							into.Add(a);
				}
			}

			return providerCount;
		}

		void Refresh(int tick)
		{
			// BWM step 5 slice 4 (row bwm_team_radar_tracks): the team's brain holds the frame and the track table when the row is on.
			TeamRadarBoard board = null;
			if (TeamTracksOn)
				board = teamBoard ??= TeamBrain.For(world, player).Board<TeamRadarBoard>();

			activeBoard = board;

			// Age out tracks whose dot has been dark too long (blinking keeps the
			// drift across TrackGraceTicks; a re-entering contact starts fresh). On the team path the frame owner ages the shared table below.
			if (board == null)
				AgeTracks(tracks, tick, Info.TrackGraceTicks);

			contacts.Clear();
			var watcher = player.PlayerActor?.TraitOrDefault<RangedGpsWatcher>();
			var anyWatcherGranted = watcher != null && (watcher.Granted || watcher.GrantedAllies);
			var providerCount = 0;

			if (board != null)
			{
				// The first member to refresh in an interval walks the providers for the whole team (whatever its own gate says, so a member without a granted watcher never leaves
				// an empty frame for the others); the rest read the frame. The admission test below stays per member.
				if (board.TryBeginFrame(tick, Info.ContactsIntervalTicks))
				{
					board.AgeTracks(tick, Info.TrackGraceTicks);
					board.FrameProviders = WalkProviders(board.Candidates);
				}

				if (anyWatcherGranted)
				{
					providerCount = board.FrameProviders;
					foreach (var a in board.Candidates)
						if (a.IsInWorld && !a.IsDead)
							AddContact(a, tick);
				}
			}
			else if (anyWatcherGranted)
			{
				providerCount = WalkProviders(scratch);
				foreach (var a in scratch)
					AddContact(a, tick);
				scratch.Clear();
			}

			contacts.Sort(static (x, y) =>
			{
				var c = x.Cell.X.CompareTo(y.Cell.X);
				if (c != 0) return c;
				c = x.Cell.Y.CompareTo(y.Cell.Y);
				if (c != 0) return c;
				c = string.CompareOrdinal(x.Owner?.InternalName, y.Owner?.InternalName);
				if (c != 0) return c;
				return string.CompareOrdinal(x.Class, y.Class);
			});

			published = contacts.ToArray();
			Snapshot = new RadarContactsSnapshot { Tick = tick, Providers = providerCount, Contacts = (BotRadarContact[])published };
			if (activeBoard != null)
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					activeBoard.ReportFullDev(tick); // DEV only, compiled out of release (a conditional call, so no ?. form)
			activeBoard = null;
		}

		// Drops the tracks whose dot has been dark longer than the grace (the old per-bot path; the board has its own).
		static void AgeTracks(Dictionary<uint, Track> table, int tick, int graceTicks)
		{
			List<uint> stale = null;
			foreach (var (id, t) in table)
				if (tick - t.Tick > graceTicks)
					(stale ??= new List<uint>()).Add(id);
			if (stale != null)
				foreach (var id in stale)
					table.Remove(id);
		}

		void AddContact(Actor a, int tick)
		{
			var dot = a.TraitOrDefault<CameoRangedGpsDot>();
			if (dot == null)
				return;

			var frozen = player.FrozenActorLayer?.FromID(a.ActorID);
			var effectiveOwner = a.EffectiveOwner != null && a.EffectiveOwner.Owner != null ? a.EffectiveOwner.Owner : a.Owner;

			// The renderer's own conjunction, branch-for-branch — one predicate on purpose, so the contacts can never
			// drift from the dots a human sees. A contact exists exactly where the renderer draws a dot (ARCH-018 ruling:
			// a drawn dot is an allowed observation). The only term the bot computes differently is the portrait: under
			// the row it is the sim-side form of the same fact, not the render-tick HasRenderables.
			var portrait = FogSafeOn
				? PortraitVisibleSimSide(frozen != null, frozen != null && frozen.IsValid,
					frozen != null && frozen.Visible, frozen != null && frozen.Shrouded)
				: frozen != null && frozen.HasRenderables;

			var visible = CameoRangedGpsDotEffect.ShouldRenderDot(
				traitDisabled: dot.IsTraitDisabled,
				anyWatcherGranted: true,
				frozenPortraitVisible: portrait,
				actorLooksAllied: a.EffectiveOwner != null && a.EffectiveOwner.Owner != null
					&& BotTeam.SameTeam(player, a.EffectiveOwner.Owner),
				visibilityModifierDenies: a.TraitsImplementing<IVisibilityModifier>().Any(m => !m.IsVisible(a, player)),
				shroudBlocks: !dot.Info.VisibleInShroud && !player.Shroud.IsExplored(a.CenterPosition),
				providerInRange: dot.Providers.Exists(p => CameoRangedGpsDotEffect.ProviderCountsForViewer(
					p.Owner == player, BotTeam.SameTeam(player, p.Owner), p.IsDead)),
				alreadyVisible: a.TraitOrDefault<IDefaultVisibility>()?.IsVisible(a, player) ?? false);
			if (!visible)
				return;

			Emit(a.ActorID, a.Location, dot.Info.Sequence, effectiveOwner, tick);
		}

		// Shared drift and contact bookkeeping. The track is keyed by ActorID, which never leaves this type.
		void Emit(uint id, CPos cell, string sequence, OpenRA.Player owner, int tick)
		{
			Track track;
			if (activeBoard != null)
				track = activeBoard.Sample(id, cell, tick, Info.ContactsIntervalTicks); // null = the shared table is full: zero drift
			else if (!tracks.TryGetValue(id, out track))
				tracks[id] = track = new Track { Cell = cell, Tick = tick };
			else
				UpdateTrack(track, cell, tick);

			contacts.Add(new BotRadarContact
			{
				Cell = cell,
				Tick = tick,
				VXPerKilotick = track?.VXPerKilotick ?? 0,
				VYPerKilotick = track?.VYPerKilotick ?? 0,
				Class = sequence,
				Owner = owner
			});
		}
	}
}
