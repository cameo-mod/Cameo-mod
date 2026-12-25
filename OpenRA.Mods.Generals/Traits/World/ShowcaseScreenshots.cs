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
using OpenRA.Graphics;
using OpenRA.Traits;
using OpenRA.Widgets;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Used only by the Generals Scale Showcase map's rules. After StartDelay ticks it visits each entry of Cells in turn:",
		"centres the camera on the cell, sets the zoom, waits SettleTicks, asks the engine for a screenshot (Game.TakeScreenshot, the",
		"same function as the screenshot hotkey), waits ShotTicks, goes to the next. After the last one it waits ExitTicks and quits the game.",
		"Cells and Zooms are parallel lists; a Zoom is screen pixels per world pixel (a cell is 48 world pixels; below 1 shows more of the map).",
		"It does nothing in any other map, and a hard limit (HardLimitTicks) ends the game if a shot never completes.")]
	public class ShowcaseScreenshotsInfo : TraitInfo
	{
		[Desc("Ticks to wait after the world loads before the first shot, so every actor has been drawn once.")]
		public readonly int StartDelay = 60;

		[Desc("Ticks between moving the camera and asking for the screenshot.")]
		public readonly int SettleTicks = 12;

		[Desc("Ticks between the screenshot request and the next camera move.")]
		public readonly int ShotTicks = 12;

		[Desc("Ticks between the last shot and quitting.")]
		public readonly int ExitTicks = 30;

		[Desc("The cell each shot is centred on.")]
		public readonly CPos[] Cells = Array.Empty<CPos>();

		[Desc("The zoom of each shot, screen pixels per world pixel (the engine clamps it to the allowed range).")]
		public readonly float[] Zooms = Array.Empty<float>();

		[Desc("Quit after this many ticks whatever happened.")]
		public readonly int HardLimitTicks = 6000;

		[Desc("Select every selectable actor on the map before each shot, so the pictures show the selection boxes, health bars and pips (selection test maps only).")]
		public readonly bool SelectAll = false;

		[Desc("Keep the sidebar, minimap and command bar visible in the pictures (build tab test maps).")]
		public readonly bool KeepUI = false;

		[Desc("Per shot, an actor type: the local player's actors of that type are selected before the shot, so the sidebar shows that building's production tab. Empty or missing: no selection.")]
		public readonly string[] Select = Array.Empty<string>();

		[Desc("After the first shot, ask for a screenshot on every tick without moving the camera (one fixed camera for all shots). The engine renders at least once per logic tick, so each tick gets its own picture; the tick is in debug.log.")]
		public readonly bool EveryTick = false;

		public override object Create(ActorInitializer init) { return new ShowcaseScreenshots(this); }
	}

	public class ShowcaseScreenshots : IWorldLoaded, ITick
	{
		readonly ShowcaseScreenshotsInfo info;
		WorldRenderer worldRenderer;
		int ticks;
		int shot;
		int phaseStart;
		bool moved;
		bool requested;
		bool quitting;

		public ShowcaseScreenshots(ShowcaseScreenshotsInfo info)
		{
			this.info = info;
		}

		void IWorldLoaded.WorldLoaded(World w, WorldRenderer wr)
		{
			worldRenderer = wr;
			Log.Write("debug", "ShowcaseScreenshots: world loaded, " + info.Cells.Length + " shots planned");

			// Zoom further out than the user setting allows, so a whole faction block fits in one frame.
			// Only as far as the widest shot needs: a much larger viewport makes WeatherOverlay overflow when it sizes its particle array.
			var wanted = info.Zooms.Length > 0 ? info.Zooms.Min() * 0.9f : 1f;
			wr.Viewport.UnlockMinimumZoom(Math.Min(1f, wanted / wr.Viewport.MinZoom));
			Log.Write("debug", "ShowcaseScreenshots: min zoom " + wr.Viewport.MinZoom + ", asked " + wanted);
		}

		void ITick.Tick(Actor self)
		{
			if (worldRenderer == null)
				return;

			ticks++;
			if (ticks % 50 == 0)
				Log.Write("debug", "ShowcaseScreenshots: tick " + ticks + ", shot " + shot);

			if (ticks >= info.HardLimitTicks && !quitting)
				Quit();

			if (quitting || ticks < info.StartDelay)
				return;

			// The pictures are for judging scale: hide the sidebar, minimap, command bar and the "saved screenshot" messages.
			if (!info.KeepUI && Ui.Root != null && Ui.Root.Visible)
				Ui.Root.Visible = false;

			if (shot >= info.Cells.Length)
			{
				if (ticks - phaseStart >= info.ExitTicks)
					Quit();

				return;
			}

			if (info.EveryTick && shot > 0)
			{
				Log.Write("debug", "ShowcaseScreenshots: screenshot " + shot + " requested at tick " + ticks);
				Game.TakeScreenshot();
				shot++;
				phaseStart = ticks;
				return;
			}

			if (!moved)
			{
				var zoom = shot < info.Zooms.Length ? info.Zooms[shot] : 1f;
				var viewport = worldRenderer.Viewport;
				viewport.AdjustZoom((float)Math.Log(zoom / viewport.Zoom));
				viewport.Center(self.World.Map.CenterOfCell(info.Cells[shot]));
				if (info.SelectAll)
				{
					var all = self.World.Actors.Where(a => a.IsInWorld && !a.IsDead && a.Info.HasTraitInfo<ISelectableInfo>()).ToList();
					self.World.Selection.Combine(self.World, all, false, false);
					Log.Write("debug", "ShowcaseScreenshots: selected " + all.Count + " actors for shot " + shot);
				}

				if (shot < info.Select.Length && !string.IsNullOrEmpty(info.Select[shot]) && info.Select[shot] != "-")
				{
					var type = info.Select[shot];
					var pick = self.World.Actors.Where(a => a.IsInWorld && !a.IsDead && a.Info.Name == type && a.Owner == self.World.LocalPlayer).ToList();
					self.World.Selection.Combine(self.World, pick, false, false);
					Log.Write("debug", "ShowcaseScreenshots: selected " + pick.Count + " " + type + " for shot " + shot);
				}

				moved = true;
				requested = false;
				phaseStart = ticks;
				return;
			}

			if (!requested && ticks - phaseStart >= info.SettleTicks)
			{
				Log.Write("debug", "ShowcaseScreenshots: screenshot " + shot + " requested at tick " + ticks);
				Game.TakeScreenshot();
				requested = true;
				phaseStart = ticks;
				return;
			}

			if (requested && ticks - phaseStart >= info.ShotTicks)
			{
				shot++;
				moved = false;
				phaseStart = ticks;
			}
		}

		void Quit()
		{
			quitting = true;
			Game.Exit();
		}
	}
}
