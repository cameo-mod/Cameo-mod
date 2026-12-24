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

#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using OpenRA.Graphics;

namespace OpenRA.Mods.Cameo.Graphics
{
	// SPRITE-COUNT-01 (DEV, record only): what a map load holds in sprite sheets, by content pack. The measurement step of
	// SPRITE-PACK-01; nothing is filtered and nothing here is read by the game. Runs once per world, in the loading screen.
	public static class SpriteCountDev
	{
		const string PackPrefix = "ContentPacks|";

		sealed class Group
		{
			public int Files32;
			public int FilesIndexed;
			public long Pixels32;
			public long PixelsIndexed;
			public readonly HashSet<Sheet> Sheets32 = new();
			public readonly HashSet<Sheet> SheetsIndexed = new();
		}

		// The one sheet counter (the memory row uses it too). Every sheet is uploaded as a 4-byte RGBA8 texture, indexed sheets as well.
		public static void SheetTotals(SpriteCache cache, out int sheets32, out long bytes32, out int sheetsIndexed, out long bytesIndexed)
		{
			sheets32 = sheetsIndexed = 0;
			bytes32 = bytesIndexed = 0;
			foreach (var builder in cache.SheetBuilders.Values)
			{
				foreach (var sheet in builder.AllSheets)
				{
					var bytes = 4L * sheet.Size.Width * sheet.Size.Height;
					if (builder.Type == SheetType.BGRA)
					{
						sheets32++;
						bytes32 += bytes;
					}
					else
					{
						sheetsIndexed++;
						bytesIndexed += bytes;
					}
				}
			}
		}

		public static void Report(World world)
		{
			if (!OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				return;

			try
			{
				Log.Write("perf", Row(world));
			}
			catch (Exception e)
			{
				// Telemetry must never stop a world from loading.
				Log.Write("perf", "SPRITE-COUNT unavailable: " + e.GetType().Name);
			}
		}

		// Images of a content pack's sequence file belong to that pack, images of the mod's top-level files are "shared".
		static string GroupOf(string path)
		{
			if (!path.StartsWith(PackPrefix, StringComparison.Ordinal))
				return "shared";

			var end = path.IndexOf("/yaml/", StringComparison.Ordinal);
			return end > PackPrefix.Length ? path.Substring(PackPrefix.Length, end - PackPrefix.Length) : "shared";
		}

		static Dictionary<string, string> ImageGroups(ModData modData)
		{
			var groups = new Dictionary<string, string>(StringComparer.Ordinal);
			foreach (var path in modData.Manifest.Sequences)
			{
				var group = GroupOf(path);
				using (var stream = modData.DefaultFileSystem.Open(path))
				{
					foreach (var node in MiniYaml.FromStream(stream, path))
					{
						var image = node.Key;
						if (image == null || image.StartsWith(ActorInfo.AbstractActorPrefix))
							continue;

						groups[image] = groups.TryGetValue(image, out var seen) && seen != group ? "cross" : group;
					}
				}
			}

			return groups;
		}

		static string Row(World world)
		{
			var started = Stopwatch.GetTimestamp();
			var sequences = world.Map.Sequences;
			var imageGroups = ImageGroups(Game.ModData);
			var files = new Dictionary<string, (string Group, bool Rgba)>(StringComparer.Ordinal);
			var regions = new Dictionary<(Sheet Sheet, int X, int Y, int Width, int Height, TextureChannel Channel), string>();
			foreach (var image in sequences.Images)
			{
				// An image that no manifest file defines comes from the map.
				var group = imageGroups.TryGetValue(image, out var g) ? g : "map";
				foreach (var name in sequences.Sequences(image))
				{
					if (sequences.GetSequence(image, name) is not CameoSpriteSequence sequence)
						continue;

					var rgba = false;
					foreach (var sprite in sequence.PackedSprites)
					{
						if (sprite == null)
							continue;

						rgba |= sprite.Sheet.Type == SheetType.BGRA;

						// A flipped sprite has a negative size over the same texels.
						var bounds = sprite.Bounds;
						var key = (sprite.Sheet, Math.Min(bounds.Left, bounds.Right), Math.Min(bounds.Top, bounds.Bottom),
							Math.Abs(bounds.Width), Math.Abs(bounds.Height), sprite.Channel);
						regions[key] = regions.TryGetValue(key, out var seen) && seen != group ? "cross" : group;
					}

					foreach (var file in sequence.ReservedFiles)
					{
						if (files.TryGetValue(file, out var f))
							files[file] = (f.Group == group ? group : "cross", f.Rgba || rgba);
						else
							files[file] = (group, rgba);
					}
				}
			}

			var groups = new SortedDictionary<string, Group>(StringComparer.Ordinal);
			Group Of(string name)
			{
				if (!groups.TryGetValue(name, out var tally))
					groups.Add(name, tally = new Group());

				return tally;
			}

			foreach (var file in files.Values)
			{
				if (file.Rgba)
					Of(file.Group).Files32++;
				else
					Of(file.Group).FilesIndexed++;
			}

			foreach (var region in regions)
			{
				var tally = Of(region.Value);
				var pixels = (long)region.Key.Width * region.Key.Height;
				if (region.Key.Sheet.Type == SheetType.BGRA)
				{
					tally.Pixels32 += pixels;
					tally.Sheets32.Add(region.Key.Sheet);
				}
				else
				{
					tally.PixelsIndexed += pixels;
					tally.SheetsIndexed.Add(region.Key.Sheet);
				}
			}

			SheetTotals(sequences.SpriteCache, out var sheets32, out var bytes32, out var sheetsIndexed, out var bytesIndexed);
			var factions = string.Join(",", world.Players.Where(p => !p.NonCombatant).Select(p => p.Faction.InternalName));

			// A 32-bit texel takes 4 bytes, an indexed one takes one of the four channels of a texel: 1 byte.
			var rows = string.Join(";", groups.Select(kv => string.Format(CultureInfo.InvariantCulture, "{0}:{1},{2},{3},{4},{5:F2},{6:F2},{7},{8}",
				kv.Key, kv.Value.Files32, kv.Value.FilesIndexed, kv.Value.Sheets32.Count, kv.Value.SheetsIndexed.Count,
				kv.Value.Pixels32 / 1e6, kv.Value.PixelsIndexed / 1e6, 4 * kv.Value.Pixels32, kv.Value.PixelsIndexed)));

			return string.Format(CultureInfo.InvariantCulture,
				"SPRITE-COUNT map={0} factions={1} sheets32={2} bytes32={3} sheetsidx={4} bytesidx={5} files={6} count_ms={7:F1}"
				+ " fields=files32,filesidx,sheets32,sheetsidx,mp32,mpidx,bytes32,bytesidx groups={8}",
				world.Map.Uid, factions, sheets32, bytes32, sheetsIndexed, bytesIndexed, files.Count,
				(Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency, rows);
		}
	}
}
#endif
