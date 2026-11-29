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

		[Desc("ARCH-018 fog-safe admission (row radar_fog_safe, armed for generic only in ai.yaml): an actor the",
			"player cannot see now is admitted from its frozen record alone (valid, not hidden; snapshot cell,",
			"owner and class). The live actor and HasRenderables are never read there. Off = the pre-ARCH-018 predicate.")]
		public readonly bool FogSafeAdmission = false;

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

		// Fog-safe admission on: the row is armed in the yaml and not ablated for this owner.
		bool FogSafeOn => Info.FogSafeAdmission && !ablateFogSafe.Off(player, AblationIds.RadarFogSafe);

		public RadarContactsSnapshot Snapshot { get; private set; }

		public RadarContactsBotModule(Actor self, RadarContactsBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
		}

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

		void Refresh(int tick)
		{
			// Age out tracks whose dot has been dark too long (blinking keeps the
			// drift across TrackGraceTicks; a re-entering contact starts fresh).
			List<uint> stale = null;
			foreach (var (id, t) in tracks)
				if (tick - t.Tick > Info.TrackGraceTicks)
					(stale ??= new List<uint>()).Add(id);
			if (stale != null)
				foreach (var id in stale)
					tracks.Remove(id);

			contacts.Clear();
			var watcher = player.PlayerActor?.TraitOrDefault<RangedGpsWatcher>();
			var anyWatcherGranted = watcher != null && (watcher.Granted || watcher.GrantedAllies);
			var providerCount = 0;

			if (anyWatcherGranted)
			{
				var seen = new HashSet<uint>();
				foreach (var p in world.Players)
				{
					if (p != player && !player.IsAlliedWith(p))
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
						var fogSafe = FogSafeOn;
						foreach (var a in cp.ActorsInRange)
							if (fogSafe ? seen.Add(a.ActorID) : (a.IsInWorld && !a.IsDead && seen.Add(a.ActorID)))
								AddContact(a, tick);

						// ARCH-018: a remembered actor that the provider no longer lists (it died or left the world while
						// fogged) is still admitted from its frozen record, as the human's portrait keeps showing it.
						if (fogSafe && player.FrozenActorLayer != null)
							foreach (var fa in player.FrozenActorLayer.FrozenActorsInCircle(world, cp.Self.CenterPosition, cp.ProximityRange))
								if (seen.Add(fa.ID))
									AddRemembered(fa, tick);
					}
				}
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
		}

		void AddContact(Actor a, int tick)
		{
			// ARCH-018: an actor the player cannot see now is never read live. Only its frozen record may decide.
			if (FogSafeOn && !a.CanBeViewedByPlayer(player))
			{
				AddRemembered(player.FrozenActorLayer?.FromID(a.ActorID), tick);
				return;
			}

			// A visible actor is read live, which is legal. The fog-safe candidate loop skips the IsInWorld and
			// IsDead filter, so it is applied here.
			if (FogSafeOn && (!a.IsInWorld || a.IsDead))
				return;

			var dot = a.TraitOrDefault<CameoRangedGpsDot>();
			if (dot == null)
				return;

			var frozen = player.FrozenActorLayer?.FromID(a.ActorID);
			var effectiveOwner = a.EffectiveOwner != null && a.EffectiveOwner.Owner != null ? a.EffectiveOwner.Owner : a.Owner;

			// The renderer's own conjunction, branch-for-branch — one predicate on
			// purpose so the contacts can never drift from what the human sees.
			// FrozenActorLayer draws a portrait only for fogged records, so a visible actor has none: fog-safe
			// passes no portrait term for it, and HasRenderables is not read on that path.
			var visible = CameoRangedGpsDotEffect.ShouldRenderDot(
				traitDisabled: dot.IsTraitDisabled,
				anyWatcherGranted: true,
				frozenPortraitVisible: !FogSafeOn && frozen != null && frozen.HasRenderables,
				actorLooksAllied: a.EffectiveOwner != null && a.EffectiveOwner.Owner != null
					&& player.IsAlliedWith(a.EffectiveOwner.Owner),
				visibilityModifierDenies: a.TraitsImplementing<IVisibilityModifier>().Any(m => !m.IsVisible(a, player)),
				shroudBlocks: !dot.Info.VisibleInShroud && !player.Shroud.IsExplored(a.CenterPosition),
				providerInRange: dot.Providers.Exists(p => CameoRangedGpsDotEffect.ProviderCountsForViewer(
					p.Owner == player, player.IsAlliedWith(p.Owner), p.IsDead)),
				alreadyVisible: a.TraitOrDefault<IDefaultVisibility>()?.IsVisible(a, player) ?? false);
			if (!visible)
				return;

			Emit(a.ActorID, a.Location, dot.Info.Sequence, effectiveOwner, tick);
		}

		// Shared drift and contact bookkeeping for the live and the remembered path. The track is keyed by ActorID,
		// which never leaves this type.
		void Emit(uint id, CPos cell, string sequence, OpenRA.Player owner, int tick)
		{
			if (!tracks.TryGetValue(id, out var track))
				tracks[id] = track = new Track { Cell = cell, Tick = tick };
			else
				UpdateTrack(track, cell, tick);

			contacts.Add(new BotRadarContact
			{
				Cell = cell,
				Tick = tick,
				VXPerKilotick = track.VXPerKilotick,
				VYPerKilotick = track.VYPerKilotick,
				Class = sequence,
				Owner = owner
			});
		}

		// ARCH-018 fog-safe: an actor the player cannot see now is admitted from its frozen record alone. The snapshot
		// cell, owner and type are the only facts read. The live actor, its modifiers and its portrait state are not.
		// The record holds the same last-seen knowledge the human's portrait shows, so the contact is not a live blip.
		void AddRemembered(FrozenActor fa, int tick)
		{
			var dotInfo = fa?.Info.TraitInfoOrDefault<CameoRangedGpsDotInfo>();
			var admitted = RememberedContactAdmitted(
				hasRecord: fa != null,
				recordValid: fa != null && fa.IsValid,
				recordHidden: fa != null && fa.Hidden,
				hasDotInfo: dotInfo != null,
				looksAllied: fa != null && fa.Owner != null && player.IsAlliedWith(fa.Owner),
				shroudBlocks: dotInfo != null && !dotInfo.VisibleInShroud && !player.Shroud.IsExplored(fa.CenterPosition));
			if (!admitted)
				return;

			Emit(fa.ID, world.Map.CellContaining(fa.CenterPosition), dotInfo.Sequence, fa.Owner, tick);
		}

		// Pure, for tests. Each branch is ShouldRenderDot's own conjunction, except three terms the bot cannot read
		// without the live actor: the portrait term is false (the remembered record is the portrait-equivalent, so it
		// is not a second contact), the dot's disabled state is false, and provider reach is true (the provider that
		// enumerates the record is in range by construction).
		internal static bool RememberedContactAdmitted(bool hasRecord, bool recordValid, bool recordHidden,
			bool hasDotInfo, bool looksAllied, bool shroudBlocks)
		{
			return hasRecord && recordValid && hasDotInfo && CameoRangedGpsDotEffect.ShouldRenderDot(
				traitDisabled: false, anyWatcherGranted: true, frozenPortraitVisible: false,
				actorLooksAllied: looksAllied, visibilityModifierDenies: recordHidden,
				shroudBlocks: shroudBlocks, providerInRange: true, alreadyVisible: false);
		}
	}
}
