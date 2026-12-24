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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ENGINEER-FOOT-CAPTURE-COST-01 (row engineer_foot_capture_cost_01): the general capture pass keeps its judged target list for at most
	// FootCandidateTicks. The rules are pure (EngineerFootCandidates); source pins prove that only the list is old and every later test is live.
	[TestFixture]
	public sealed class EngineerFootCaptureCost01Test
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
		public void ListIsReadAgainForAtMostTheConfiguredTicks()
		{
			Assert.That(EngineerFootCandidates.Fresh(1000, -1, 250), Is.False, "never built");
			Assert.That(EngineerFootCandidates.Fresh(1000, 1000, 250), Is.True);
			Assert.That(EngineerFootCandidates.Fresh(1120, 1000, 250), Is.True);
			Assert.That(EngineerFootCandidates.Fresh(1250, 1000, 250), Is.True, "250 ticks old is the limit");
			Assert.That(EngineerFootCandidates.Fresh(1251, 1000, 250), Is.False);
			Assert.That(EngineerFootCandidates.Fresh(1001, 1000, 0), Is.False, "0 = judge at every visit");
			Assert.That(EngineerFootCandidates.Fresh(1000, 1000, 0), Is.False);
			Assert.That(EngineerFootCandidates.Fresh(900, 1000, 250), Is.False, "a clock that went back rebuilds");
		}

		[Test]
		public void OneOwnersLivingEntriesInKeptOrder()
		{
			var byOwner = new Dictionary<string, List<int>>
			{
				["enemy"] = [7, 3, 9, 4],
				["neutral"] = [5]
			};

			Assert.That(EngineerFootCandidates.Living(byOwner, "enemy", _ => true).ToArray(), Is.EqualTo(new[] { 7, 3, 9, 4 }), "kept order, not sorted");
			Assert.That(EngineerFootCandidates.Living(byOwner, "enemy", n => n != 3 && n != 4).ToArray(), Is.EqualTo(new[] { 7, 9 }), "gone actors drop out");
			Assert.That(EngineerFootCandidates.Living(byOwner, "neutral", _ => true).ToArray(), Is.EqualTo(new[] { 5 }));
			Assert.That(EngineerFootCandidates.Living(byOwner, "other", _ => true), Is.Empty);
			Assert.That(EngineerFootCandidates.Living(byOwner, null, _ => true), Is.Empty);
		}

		[Test]
		public void OnlyTheJudgedListIsOldEveryLaterTestIsLive()
		{
			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			var pass = Section(engineer, "var randPlayer = randPlayers.Random(", "int PriorityAllCandidates(");
			Assert.That(pass, Does.Contain("var options = world.Actors.Where(a => (!Info.PerfCapturePrefilter || a.Info.HasTraitInfo<CaptureManagerInfo>()) && Judge(a, out var judged) && judged == randPlayer);"));
			Assert.That(pass, Does.Contain("\n\t\t\tif (FootCandidateCostOn)\n\t\t\t\toptions = FootJudgedOf(randPlayer);\n\n\t\t\tvar capturable = options\n"));
			Assert.That(pass.Split("FootJudgedOf(").Length - 1, Is.EqualTo(1));

			// After the list: eligibility, order, cut, type list, claims, full, dormant, escort, retry hold, guard, route. All unchanged and read now.
			var list = pass.IndexOf("FootJudgedOf(randPlayer)", StringComparison.Ordinal);
			foreach (var live in new[]
			{
				"remaining.Any(tp => CanCapture(tp.Trait, target, captureManager))",
				".Take(maximumCaptureTargetOptions)",
				"capturable.Where(t => !ClaimedByOutrankingAlly(t)).ToList()",
				"if (!TargetFull(candidateTarget) && !Dormant(candidateTarget))",
				"availableTargets.Where(t => !BlockedByEscort(t))",
				"if (RouteRetryHeld(target, ref retriesThisPass))",
				"if (StealthTargetGuarded(capturer.Actor, target))",
				"if (!TryRoute(capturer.Actor, target, out var waypoints, out var fullRoute))"
			})
				Assert.That(pass.IndexOf(live, StringComparison.Ordinal), Is.GreaterThan(list), live);
		}

		[Test]
		public void TheKeptListUsesTheSameJudgementAndIsNotUsedElsewhere()
		{
			var row = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.FootCandidateCost01.cs");
			Assert.That(row, Does.Contain("public readonly bool FootCandidateCost = false;"));
			Assert.That(row, Does.Contain("public readonly int FootCandidateTicks = 250;"));
			Assert.That(row, Does.Contain("if ((Info.PerfCapturePrefilter && !a.Info.HasTraitInfo<CaptureManagerInfo>()) || !Judge(a, out var judged) || judged == null)"));
			Assert.That(row, Does.Contain("if (!EngineerFootCandidates.Fresh(world.WorldTick, footJudgedTick, Info.FootCandidateTicks))"));
			Assert.That(row, Does.Contain("static a => !a.IsDead && a.IsInWorld"));

			// A capturer already on its way and the danger check at its start never read the kept list.
			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			Assert.That(engineer.Split("footJudged").Length - 1, Is.Zero);
			Assert.That(engineer.Split("FootJudgedOf(").Length - 1, Is.EqualTo(1));
		}
	}
}
