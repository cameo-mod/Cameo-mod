#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is made available under the GNU General Public License
 * version 3 or any later version. See COPYING for details.
 */
#endregion

using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OpenRA.Mods.CA;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// PERF-UB-SHARED-LISTS-01: the actors of the world that can be captured or are a sneak base BY THEIR RULES, one list for every bot, in the order of
	/// World.Actors. It says nothing about who sees, owns or may capture them: each bot asks that itself, live, for every entry.
	/// </summary>
	static class SharedCaptureSites
	{
		public readonly struct Site
		{
			public readonly Actor Actor;
			public readonly bool HasCaptureManager;
			public readonly bool SneakBase;

			public Site(Actor actor, bool hasCaptureManager, bool sneakBase)
			{
				Actor = actor;
				HasCaptureManager = hasCaptureManager;
				SneakBase = sneakBase;
			}
		}

		static readonly ConditionalWeakTable<World, StampedList<World, Site>> Sites = new();

		public static Site[] Of(World world)
		{
			return Sites.GetValue(world, static _ => new StampedList<World, Site>(Scan)).Get(world, WorldActorStamp.Of(world));
		}

		static Site[] Scan(World world)
		{
			var sites = new List<Site>();
			foreach (var a in world.Actors)
			{
				var capturable = a.Info.HasTraitInfo<CaptureManagerInfo>();
				var sneakBase = EngineerBotModule.IsSneakBase(a.Info);
				if (capturable || sneakBase)
					sites.Add(new Site(a, capturable, sneakBase));
			}

			return sites.ToArray();
		}

#if CAMEO_DEV_LOGGING
		static int uses;

		/// <summary>DEV proof: on every 8th use the shared list must equal a fresh walk of the world. The first check writes one row, a difference always does.</summary>
		public static void Parity(World world, Site[] kept)
		{
			if (uses++ % 8 != 0)
				return;

			using var check = DevCheckClock.Check();
			var fresh = Scan(world);
			var same = fresh.Length == kept.Length;
			for (var i = 0; same && i < fresh.Length; i++)
				same = fresh[i].Actor == kept[i].Actor && fresh[i].HasCaptureManager == kept[i].HasCaptureManager && fresh[i].SneakBase == kept[i].SneakBase;

			if (!same || uses == 1)
				Log.Write("debug", $"UB-SHARED-LISTS-01 {(same ? "ok" : "MISMATCH")} list=capture_sites kept={kept.Length} fresh={fresh.Length} tick={world.WorldTick}");
		}
#endif
	}
}
