#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// M5-a LOAD-BASELINE (mod side): every LoadCacheSpanDev span is DEV-only, so the default build
	// has no reference to it and no timing read. Each bot load-cache site names its cache.
	[TestFixture]
	public class LoadCacheSpanDevTest
	{
		static string Source(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static readonly string[] Sites =
		{
			"mods/Cameo/Traits/BotModules/BotOwnAssetIndex.cs",
			"mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpandFix.cs",
			"mods/Cameo/Traits/BotModules/TacticalMapBotModule.cs",
		};

		[Test]
		public void EverySpanIsUnderTheDevSymbol()
		{
			foreach (var site in Sites)
			{
				var body = Source(site);
				foreach (var marker in new[] { "LoadCacheSpanDev.Begin()", "LoadCacheSpanDev.End(" })
				{
					var at = body.IndexOf(marker, StringComparison.Ordinal);
					Assert.That(at, Is.GreaterThanOrEqualTo(0), $"{site} has no {marker}");

					var open = body.LastIndexOf("#if CAMEO_DEV_LOGGING", at, StringComparison.Ordinal);
					Assert.That(open, Is.GreaterThanOrEqualTo(0), $"{site}: {marker} is not under #if CAMEO_DEV_LOGGING");
					Assert.That(body.IndexOf("#endif", open, StringComparison.Ordinal), Is.GreaterThan(at),
						$"{site}: {marker} sits outside its #if block");
				}
			}
		}

		[Test]
		public void EachSiteNamesItsCache()
		{
			Assert.That(Source(Sites[0]), Does.Contain("LoadCacheSpanDev.End(w, \"own_asset_index\""));
			Assert.That(Source(Sites[1]), Does.Contain("LoadCacheSpanDev.End(w, \"expansion_warm_models\""));
			Assert.That(Source(Sites[2]), Does.Contain("LoadCacheSpanDev.End(w, \"tactical_map_topology\""));
		}

		[Test]
		public void HelperIsDevOnlyAndWritesOnThePerfChannel()
		{
			var body = Source("mods/Cameo/Traits/BotModules/LoadCacheSpanDev.cs");

			Assert.That(body, Does.Contain("#if CAMEO_DEV_LOGGING"), "the helper is compiled only in the DEV build");
			Assert.That(body.TrimEnd().EndsWith("#endif", StringComparison.Ordinal), Is.True, "the DEV block closes at the end of the file");
			Assert.That(body, Does.Contain("Log.Write(\"perf\""), "the row goes to the perf channel, like the other DEV rows");
		}
	}
}
