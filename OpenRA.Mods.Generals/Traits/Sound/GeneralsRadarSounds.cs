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
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Radar;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.Generals.Traits
{
	// Zero Hour skips the first radar edge at
	// game start. It plays RadarOff (gradardn) when the player loses radar and RadarOn (gradarup) when it comes back,
	// on a brown-out and when a radar building is gained or lost, never on frame 0 (Player.cpp 3150-3236; MiscAudio.ini 8-9; SoundEffects.ini
	// 3974-3986, Volume 45, ui player). Ours plays the Sounds notification named by the radar widget's SoundUp and SoundDown on each edge the UI
	// sees, including the first one at game start, with no player and no variant, so every faction hears the same RA clips
	// (IngameRadarDisplayLogic.cs 36-40). For a local player of one of Factions this world trait clears those two widget fields after the
	// chrome is loaded (IPostWorldLoaded runs after LoadWidgetAtGameStart's WorldLoaded and before the first UI tick of the game), so the UI
	// plays nothing (Sound.PlayNotification returns on a null name), and plays SoundUp and SoundDown itself on each edge of the same radar test
	// the UI uses, taking the first world tick's state as the start (no sound for it). Other factions and spectators are untouched; nothing
	// in the simulation changes.
	[Desc("Gives a Generals local player the Zero Hour radar on and off sounds, without the edge at game start.")]
	public class GeneralsRadarSoundsInfo : TraitInfo
	{
		[Desc("Faction internal names that get the Generals sounds.")]
		public readonly HashSet<string> Factions = new();

		[Desc("Id of the radar widget in the in-game chrome.")]
		public readonly string RadarWidget = "RADAR_MINIMAP";

		[NotificationReference("Sounds")]
		[Desc("Sounds notification played when the local player gains radar.")]
		public readonly string SoundUp = null;

		[NotificationReference("Sounds")]
		[Desc("Sounds notification played when the local player loses radar.")]
		public readonly string SoundDown = null;

		public override object Create(ActorInitializer init) { return new GeneralsRadarSounds(this); }
	}

	public class GeneralsRadarSounds : IPostWorldLoaded, ITick
	{
		readonly GeneralsRadarSoundsInfo info;
		DeveloperMode devMode;
		bool active;
		bool started;
		bool last;

		public GeneralsRadarSounds(GeneralsRadarSoundsInfo info) { this.info = info; }

		void IPostWorldLoaded.PostWorldLoaded(World w, WorldRenderer wr)
		{
			var lp = w.LocalPlayer;
			if (lp == null || lp.Faction == null || !info.Factions.Contains(lp.Faction.InternalName))
				return;

			var radar = Ui.Root.GetOrNull<RadarWidget>(info.RadarWidget);
			if (radar == null)
			{
				Log.Write("debug", "GeneralsRadarSounds: no widget " + info.RadarWidget + "; the radar keeps its own sounds");
				return;
			}

			devMode = lp.PlayerActor.TraitOrDefault<DeveloperMode>();
			radar.SoundUp = null;
			radar.SoundDown = null;
			active = true;
			Log.Write("debug", "GeneralsRadarSounds: " + lp.InternalName + " (" + lp.Faction.InternalName + ") radar sounds " + info.SoundUp + " / " + info.SoundDown);
		}

		bool HasRadar(World w)
		{
			// the same test as IngameRadarDisplayLogic
			return (devMode != null && devMode.DisableShroud) || w.ActorsHavingTrait<ProvidesRadar>(r => !r.IsTraitDisabled).Any(a => a.Owner == w.LocalPlayer);
		}

		void ITick.Tick(Actor self)
		{
			if (!active)
				return;

			var w = self.World;
			var now = HasRadar(w);
			if (started && now != last)
			{
				var id = now ? info.SoundUp : info.SoundDown;
				Log.Write("debug", "GeneralsRadarSounds: tick " + w.WorldTick + " radar " + (now ? "up " : "down ") + id);
				Game.Sound.PlayNotification(w.Map.Rules, null, "Sounds", id, null);
			}

			started = true;
			last = now;
		}
	}
}
