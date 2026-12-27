#region Copyright & License Information

/*
 * Copyright 2007-2020 The OpenRA Developers (see AUTHORS)
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */

#endregion

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using OpenRA.FileSystem;
using OpenRA.Graphics;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Common.LoadScreens;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;

namespace OpenRA.Mods.Cameo.LoadScreens
{
	public sealed class FitImageLoadScreen : SheetLoadScreen, IStartupMenu
	{
		const double NewSessionGapSeconds = 5.0;

		// Hold the first full-brightness logo without delaying the work underneath it.
		const double SplashHoldSeconds = 4.0;
		readonly Stopwatch splash = new();
		bool showingSplash;
		bool drawingBackground;

		public bool SplashComplete => !showingSplash || splash.Elapsed.TotalSeconds >= SplashHoldSeconds;

		public void DrawMenuBackground(Renderer renderer)
		{
			drawingBackground = true;
			try
			{
				DisplayInner(renderer, null, 1);
			}
			finally
			{
				drawingBackground = false;
			}
		}

		public void StartMenuMusic(Ruleset rules) => MusicPlaylist.StartMenuPlaylist(rules);
		public void EndMenuMusic() => MusicPlaylist.ReleaseMenuPlaylist();

		// True once the initial shellmap (menu background) has finished loading — i.e. the first, cold load is
		// over. Re-randomization is suppressed entirely until then, because that cold load has several
		// multi-second blocking gaps (LoadSequences, LoadSprites) that the gap heuristic would otherwise mistake
		// for new sessions and flip the screen mid-load (the "two loading screens on startup" bug). Set from
		// Game.OnShellmapLoaded, which fires right after the shellmap load completes. Warm later loads re-randomize.
		bool shellmapLoaded;

		Vector2 scale;
		Vector2 logoPos;
		Sprite logo;

		Sheet lastSheet;
		int lastDensity;
		Size lastResolution;

		// Owned sheet — we bypass the base class's private sheet cache so we can swap images per session.
		string[] images;
		string splashImage;
		string currentImage;
		Sheet ownSheet;

		static bool splashShown;

		readonly Stopwatch timeSinceLastDisplay = new Stopwatch();
		readonly Stopwatch sinceLastPaint = new Stopwatch();

		[FluentReference]
		const string Loading = "loadscreen-loading";
		string[] messages = Array.Empty<string>();
		string text;

		public override void Init(Manifest manifest, IReadOnlyFileSystem fileSystem)
		{
			base.Init(manifest, fileSystem);

			// Re-apply the "random" UI colour theme on every boot, before ChromeProvider loads the
			// chrome sheets, so a fresh colour shows this session. Concrete themes are already the
			// active files (copied when chosen in Settings), so they need no per-boot work.
			if (Game.Settings.GetOrCreate<CameoSettings>(null).UITheme == CyberintelThemes.Random)
				CyberintelThemes.Apply(CyberintelThemes.Random, fileSystem);

			var info = Info;

			if (info.TryGetValue("SplashImage", out var splash))
				splashImage = splash.Trim();

			if (info.TryGetValue("Image", out var raw))
			{
				images = raw.Contains(',')
					? raw.Split(',').Select(x => x.Trim()).ToArray()
					: new[] { raw };

				// Prevent the base class from loading + caching its own sheet; we manage one ourselves.
				info.Remove("Image");

				// Show splash on the very first load ever; fall back to random if none defined or already shown.
				if (!splashShown && splashImage != null)
				{
					currentImage = splashImage;
					splashShown = true;

					showingSplash = true;
				}
				else
					currentImage = images[Game.CosmeticRandom.Next(images.Length)];
			}

			messages = FluentProvider.GetMessage(Loading).Split('$').Select(x => x.Trim()).ToArray();

			if (messages.Length > 0)
				text = messages.Random(Game.CosmeticRandom);

			// Fires once the initial shellmap finishes loading; until then we keep one loading screen (see field).
			Game.OnShellmapLoaded += MarkShellmapLoaded;
		}

		void MarkShellmapLoaded()
		{
			shellmapLoaded = true;
		}

		public override void Display()
		{
			if (Game.Renderer == null)
				return;

			if (SplashComplete && Game.PumpStartupMenu())
				return;

			if (sinceLastPaint.IsRunning && sinceLastPaint.Elapsed.TotalSeconds < 0.2)
				return;

			sinceLastPaint.Restart();

			Game.Renderer.BeginUI();
			DisplayInner(Game.Renderer, null, 1);
			Game.Renderer.EndFrame(new NullInputHandler());
		}

		public override void DisplayInner(Renderer r, Sheet s, int density)
		{
			// Re-randomize when DisplayInner hasn't fired for a while — i.e. the player was at the menu between loads.
			// Only after the first shellmap: the first (cold) load has several multi-second blocking gaps
			// (LoadSequences, LoadSprites) that would otherwise look like new sessions and flip the screen mid-load,
			// so we suppress re-randomization entirely until the initial shellmap has loaded (see shellmapLoaded).
			// Warm later loads re-randomize normally.
			var isNewSession = !showingSplash && !drawingBackground && shellmapLoaded && timeSinceLastDisplay.Elapsed.TotalSeconds > NewSessionGapSeconds;
			timeSinceLastDisplay.Restart();

			if (isNewSession)
			{
				if (messages.Length > 0)
					text = messages.Random(Game.CosmeticRandom);

				if (images != null && images.Length > 0)
				{
					var pick = images[Game.CosmeticRandom.Next(images.Length)];

					// Only churn the sheet when the pick actually changes — same image = zero I/O, zero GPU upload.
					if (pick != currentImage)
					{
						// Dispose first to keep peak GPU memory at exactly 1 sheet (no brief 2-sheet overlap).
						ownSheet?.Dispose();
						ownSheet = null;
						currentImage = pick;
					}
				}
			}

			if (showingSplash && !splash.IsRunning)
				splash.Start();

			if (showingSplash && SplashComplete)
			{
				ownSheet?.Dispose();
				ownSheet = null;
				if (images is { Length: > 0 })
					currentImage = images[Game.CosmeticRandom.Next(images.Length)];

				showingSplash = false;
			}

			if (ownSheet == null && currentImage != null)
			{
				using (var stream = fileSystem.Open(Platform.ResolvePath(currentImage)))
				{
					ownSheet = new Sheet(SheetType.BGRA, stream);
					ownSheet.GetTexture().ScaleFilter = TextureScaleFilter.Linear;
				}
			}

			var sheet = ownSheet ?? s;
			if (sheet == null)
				return;

			if (sheet != lastSheet || density != lastDensity)
			{
				lastSheet = sheet;
				lastDensity = density;

				var rect = new Rectangle(0, 0, sheet.Size.Width, sheet.Size.Height);
				scale = new Vector2(r.Resolution.Width / (float)sheet.Size.Width,
					(float)r.Resolution.Height / (float)sheet.Size.Height);

				logo = scale.X > scale.Y
					? new Sprite(sheet, rect, TextureChannel.RGBA, scale.Y)
					: new Sprite(sheet, rect, TextureChannel.RGBA, scale.X);

				// Force logo position recompute now that the sheet (and therefore size) may have changed.
				lastResolution = default;
			}

			if (r.Resolution != lastResolution)
			{
				lastResolution = r.Resolution;

				logoPos = scale.X > scale.Y
					? new Vector2((r.Resolution.Width - sheet.Size.Width * scale.Y) / 2, 0)
					: new Vector2(0, (-sheet.Size.Height * scale.X + r.Resolution.Height) / 2);
			}

			if (logo != null)
			{
				// A constant tint keeps the live menu readable over the brighter loading art.
				// The splash and regular loading screens always use the original colours.
				var tint = drawingBackground && !showingSplash ? new Vector3(0.55f) : Vector3.One;
				r.RgbaSpriteRenderer.DrawSprite(logo, new Vector3(logoPos, 0), 1f, tint, 1f);
			}

			if (r.Fonts != null && messages.Length > 0 && !showingSplash && !drawingBackground)
			{
				var textSize = r.Fonts["Bold"].Measure(text);
				r.Fonts["Bold"].DrawTextWithContrast(text,
					new Vector2(r.Resolution.Width - textSize.X - 20, r.Resolution.Height - textSize.Y - 20),
					Color.White, Color.Black, 2);
			}
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				Game.OnShellmapLoaded -= MarkShellmapLoaded;
				EndMenuMusic();
				ownSheet?.Dispose();
			}

			base.Dispose(disposing);
		}
	}
}
