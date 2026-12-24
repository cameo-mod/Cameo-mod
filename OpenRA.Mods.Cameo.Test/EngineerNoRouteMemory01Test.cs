#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ENGINEER-NO-ROUTE-MEMORY-01 (row engineer_no_route_memory_01): the safety ranking runs no route search for a site whose route-retry wait
	// still runs. The rule is pure (EngineerRankHeld); source pins prove that only the ranking reads it and that the search line is unchanged.
	[TestFixture]
	public sealed class EngineerNoRouteMemory01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Section(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text[a..b];
		}

		[Test]
		public void OnlyARunningWaitSkipsTheSearch()
		{
			var memos = new Dictionary<uint, RouteRetryMemo>();
			Assert.That(EngineerRankHeld.Waiting(memos, 7, true, 100), Is.False, "no memo: searched");

			RouteRetryRules.Refuse(memos, 7, 100, 200, 1600);
			Assert.That(EngineerRankHeld.Waiting(memos, 7, true, 100), Is.True);
			Assert.That(EngineerRankHeld.Waiting(memos, 7, true, 299), Is.True);
			Assert.That(EngineerRankHeld.Waiting(memos, 7, true, 300), Is.False, "due: searched as before");
			Assert.That(EngineerRankHeld.Waiting(memos, 8, true, 150), Is.False, "another site");
			Assert.That(EngineerRankHeld.Waiting(memos, 7, false, 150), Is.False, "switch off");
		}

		[Test]
		public void ASkippedSiteIsOneTheGateWouldSkipAndNoRetryIsUsedUp()
		{
			var memos = new Dictionary<uint, RouteRetryMemo>();
			RouteRetryRules.Refuse(memos, 7, 100, 200, 1600);
			RouteRetryRules.Refuse(memos, 7, 300, 200, 1600);
			var before = memos[7].NextTick;
			for (var tick = 300; tick < before; tick += 50)
			{
				var retries = 0;
				Assert.That(EngineerRankHeld.Waiting(memos, 7, true, tick), Is.True);
				Assert.That(RouteRetryRules.Held(memos, 7, true, tick, ref retries), Is.True, "the gate skips it too");
				Assert.That(retries, Is.Zero);
			}

			Assert.That(memos[7].NextTick, Is.EqualTo(before), "the ranking never writes the memo");
			Assert.That(memos[7].Attempts, Is.EqualTo(2));
		}

		[Test]
		public void OnlyTheRankCallerAsksBeforeAnySearchAndGetsNoRoute()
		{
			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			var route = Section(engineer, "List<CPos> SafeRoute(Actor capturer, Actor target, string caller = \"\",", "// CA parent verbatim, kept for MaxExposedRouteCells < 0");
			const string Ask = "\t\t\tRouteRefused = false;\n\n\t\t\t// ENGINEER-NO-ROUTE-MEMORY-01";
			const string Skip = "\t\t\tif (!sneakRear.HasValue && caller == \"rank\" && RankSearchHeld(target))\n\t\t\t\treturn null;\n";
			Assert.That(route, Does.Contain(Ask));
			var skip = route.IndexOf(Skip, StringComparison.Ordinal);
			Assert.That(skip, Is.GreaterThan(0));
			Assert.That(skip, Is.LessThan(route.IndexOf("routes.TryMemo(", StringComparison.Ordinal)), "before the memo, the call slot and the search");

			// The ranking itself is unchanged: a null route gets the exposure of no route.
			Assert.That(engineer, Does.Contain("var route = SafeRoute(capturer, target, \"rank\");\n\t\t\t\t\tvar exposed = route == null ? int.MaxValue / 2 :"));
			Assert.That(engineer.Split("SafeRoute(capturer, target, \"rank\")").Length - 1, Is.EqualTo(1), "RankBySafety is the only rank caller");

			// Only SafeRoute asks: the gate, the recheck of a capturer under way, the sneak and the drop routes pass other callers.
			Assert.That(engineer.Split("RankSearchHeld(").Length - 1, Is.EqualTo(1));
			Assert.That(engineer.Split("EngineerRankHeld").Length - 1, Is.Zero);

			var row = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.RankHeld01.cs");
			Assert.That(row, Does.Contain("if (!Info.RankSkipsHeldSites || !RouteRetryOn)\n\t\t\t\treturn false;"));
			var sync = row.IndexOf("SyncRouteRetryTopology();", StringComparison.Ordinal);
			var read = row.IndexOf("EngineerRankHeld.Waiting(routeRetry, target.ActorID, true, world.WorldTick)", StringComparison.Ordinal);
			Assert.That(sync, Is.GreaterThan(0));
			Assert.That(read, Is.GreaterThan(sync), "a changed bridge clears the waits before they are read");
			Assert.That(row, Does.Not.Contain("NoteRouteRefused"));
			Assert.That(row, Does.Not.Contain("routeRetry["));
		}

		[Test]
		public void TheRowIsOffInCodeAndNeedsTheRetrySwitch()
		{
			var row = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.RankHeld01.cs");
			Assert.That(row, Does.Contain("public readonly bool RankSkipsHeldSites = false;"));
			Assert.That(row, Does.Contain("Needs RouteRetryEnabled."));
		}
	}
}
