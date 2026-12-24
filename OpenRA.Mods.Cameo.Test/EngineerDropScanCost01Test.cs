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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ENGINEER-DROP-SCAN-COST-01 (row engineer_drop_scan_cost_01): a Trigger A drop scan without a try is not repeated while nothing it read has
	// changed, for at most DropScanSkipTicks. The rules are pure (EngineerDropScanMemo); source pins prove where the module applies them.
	[TestFixture]
	public sealed class EngineerDropScanCost01Test
	{
		const int Visit = 36; // the Trigger A scan interval seen in the 12-bot game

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
		public void WindowIsNeverLongerThanConfiguredAndDiffersBySeat()
		{
			Assert.That(EngineerDropScanMemo.WindowTicks(250, 0), Is.EqualTo(250));
			Assert.That(EngineerDropScanMemo.WindowTicks(250, 1), Is.EqualTo(240));
			Assert.That(EngineerDropScanMemo.WindowTicks(250, 4), Is.EqualTo(210));
			Assert.That(EngineerDropScanMemo.WindowTicks(250, 5), Is.EqualTo(250));
			Assert.That(EngineerDropScanMemo.WindowTicks(0, 3), Is.Zero, "0 = never skip");
			Assert.That(EngineerDropScanMemo.WindowTicks(-5, 3), Is.Zero);
			Assert.That(EngineerDropScanMemo.WindowTicks(10, 4), Is.EqualTo(10));
			for (var seat = 0; seat < 16; seat++)
				Assert.That(EngineerDropScanMemo.WindowTicks(250, seat), Is.InRange(1, 250));
		}

		static EngineerDropScanMemo Sign(int tick, int capturers = 2, int transport = 5, int window = 250) =>
			EngineerDropScanMemo.Sign(tick, window, capturers, transport);

		[Test]
		public void SkipHoldsOnlyWhileNothingChangedAndTheWindowIsOpen()
		{
			var memo = Sign(1000);
			Assert.That(memo.Holds(1036, Sign(1036), false), Is.True);
			Assert.That(memo.Holds(1249, Sign(1249), false), Is.True);
			Assert.That(memo.Reopened(1250, Sign(1250), false), Is.EqualTo("window"));
			Assert.That(memo.Reopened(1036, Sign(1036, capturers: 3), false), Is.EqualTo("capturers"));
			Assert.That(memo.Reopened(1036, Sign(1036, capturers: 1), false), Is.EqualTo("capturers"));
			Assert.That(memo.Reopened(1036, Sign(1036, transport: 6), false), Is.EqualTo("transport"));
			Assert.That(memo.Reopened(1036, Sign(1036), true), Is.EqualTo("run"), "never skipped while a drop run is under way");
			Assert.That(default(EngineerDropScanMemo).Holds(1036, Sign(1036), false), Is.False, "no memo = scan");
			Assert.That(Sign(1000, window: 0).Set, Is.False, "0 ticks = no sign");
			Assert.That(Sign(1000, window: 0).Holds(1001, Sign(1001, window: 0), false), Is.False, "0 ticks = never skip");
			Assert.That(memo.Holds(1036, Sign(1036, window: 0), false), Is.False, "switched to 0 in between = scan");
		}

		[Test]
		public void ADropStartsLessThanTenSecondsLaterThanToday()
		{
			// Today the next scan after the one at T is at T + Visit. With the memo it is the first visit that is not held.
			for (var seat = 0; seat < 12; seat++)
			{
				var window = EngineerDropScanMemo.WindowTicks(250, seat);
				var memo = Sign(5000, window: window);
				var next = 5000 + Visit;
				while (memo.Holds(next, Sign(next, window: window), false))
					next += Visit;

				Assert.That(next - (5000 + Visit), Is.LessThan(250), $"seat {seat}");
			}
		}

		[Test]
		public void ModuleSkipsBeforeTheTargetListIsBuilt()
		{
			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			var scheduled = Section(engineer, "bool TryScheduledDrop(IBot bot, bool opportunity)", "bool TryOpportunityRun(");
			var crew = scheduled.IndexOf("if (capturers.Count == 0)", StringComparison.Ordinal);
			var sign = scheduled.IndexOf("dropScanSign = DropScanSign(capturers.Count, provider.TransportAvailabilityVersion);", StringComparison.Ordinal);
			var hold = scheduled.IndexOf("if (dropScanMemo.Holds(world.WorldTick, dropScanSign, DropRunActive()))", StringComparison.Ordinal);
			var list = scheduled.IndexOf("DropTargets(capturers)", StringComparison.Ordinal);
			Assert.That(crew, Is.GreaterThan(0));
			Assert.That(sign, Is.GreaterThan(crew), "the free capturers are counted first");
			Assert.That(hold, Is.GreaterThan(sign));
			Assert.That(list, Is.GreaterThan(hold), "a held scan builds no target list");
			Assert.That(scheduled, Does.Contain("if (opportunity && DropScanCostOn)"), "Trigger A only; the regular drop is never skipped");

			// A try forgets everything; only a Trigger A scan without a try leaves a memo.
			var loop = Section(scheduled, "foreach (var first in tries)", "if (opportunity && DropScanCostOn && dropTriesMade == 0)");
			Assert.That(loop, Does.Contain("dropTriesMade++;"));
			Assert.That(loop, Does.Contain("dropScanCacheTick = -1;"));
			Assert.That(loop, Does.Contain("dropScanMemo = default;"));
			Assert.That(loop.IndexOf("dropScanMemo = default;", StringComparison.Ordinal), Is.LessThan(loop.IndexOf("TryOpportunityRun(bot, leases, crew, first, provider)", StringComparison.Ordinal)));
			Assert.That(scheduled.Split("dropScanMemo = dropScanSign;").Length - 1, Is.EqualTo(2), "empty pool, and no try");
		}

		[Test]
		public void TargetListTestsTheTypeFirstAndKeepsEveryOldTest()
		{
			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			var targets = Section(engineer, "List<Actor> DropTargets(List<Actor> capturers)", "bool TryScheduledDrop(IBot bot, bool opportunity)");
			Assert.That(targets, Does.Contain(".Where(t => !DropScanCostOn || DropTypeListed(t))\n\t\t\t\t.Where(t => Judge(t, out var judged)"));
			Assert.That(targets, Does.Contain("&& (capturableTypes.Count == 0 || capturableTypes.Contains(t.Info.Name.ToLowerInvariant()))"));
			Assert.That(targets, Does.Contain("&& !EscortEligible(t, judged) && !TargetFull(t) && !Dormant(t)"));

			var row = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.DropScanCost01.cs");
			Assert.That(row, Does.Contain("public readonly bool DropScanCost = false;"));
			Assert.That(row, Does.Contain("public readonly int DropScanSkipTicks = 250;"));
			Assert.That(row, Does.Contain("listed = capturableTypes.Contains(target.Info.Name.ToLowerInvariant());"));
			Assert.That(row, Does.Contain("bool DropScanCostOn => Info.DropScanCost;"));

			// The sign holds only what costs nothing extra: no walk over the world for it.
			var sign = Section(row, "EngineerDropScanMemo DropScanSign(int capturers, int transport)", "bool DropRunActive()");
			Assert.That(sign, Does.Not.Contain("world.Actors"));
			Assert.That(row, Does.Not.Contain("ActorsHavingTrait"));
		}
	}
}
