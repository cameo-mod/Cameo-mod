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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-PLAYTEST-01 (Leader GO 12-07): the 12-07 6v6 playtest BDL timing rows show 288 ms support power calls. Slice 1 (row sp_quota): the slice scan is
	// metered in work units. Pins: the switch is off in code and armed once in the generic yaml; the metered loop finds what the engine loop finds on an
	// unchanged world, whatever the quota and the per-candidate cost; the score is the engine's formula; no clock anywhere.
	[TestFixture]
	public sealed class PerfPlaytest01Test
	{
		static string SourceDir => Path.Combine(AppContext.BaseDirectory, "source");

		static string Source(string file) => File.ReadAllText(Path.Combine(SourceDir, file)).Replace("\r\n", "\n");

		static string Quota() => Source("mods/Cameo/Traits/BotModules/SupportPowerSliceBotModule.Quota.cs");

		static string MainFile() => Source("mods/Cameo/Traits/BotModules/SupportPowerSliceBotModule.cs");

		// The engine's loop, as in SupportPowerSlice01Test.
		static (bool Found, int Index, int Score) Engine(int[] scores, int minimum)
		{
			var best = 0;
			var index = -1;
			for (var i = 0; i < scores.Length; i++)
				if (scores[i] > best && scores[i] >= minimum)
				{
					best = scores[i];
					index = i;
				}

			return (index >= 0, index, index >= 0 ? best : 0);
		}

		// The score phase of QuotaTick: one candidate per step while work lasts; the work a score costs is known only after it ran.
		static (bool Found, int Index, int Score, int Ticks, int MaxTickWork) Metered(int[] scores, int[] cost, bool[] legal, int minimum, int perTick)
		{
			var scan = new SupportPowerSliceScan<int>(Enumerable(scores.Length), 0);
			var ticks = 0;
			var maxTickWork = 0;
			while (!scan.Done)
			{
				var work = Math.Max(1, perTick);
				var start = work;
				ticks++;
				while (!scan.Done && work > 0)
					scan.Step(1, i => { work--; return legal[i]; }, i => { work -= cost[i]; return scores[i]; }, minimum);

				maxTickWork = Math.Max(maxTickWork, start - work);
			}

			return (scan.HasBest, scan.HasBest ? scan.Best : -1, scan.HasBest ? scan.BestScore : 0, ticks, maxTickWork);
		}

		static int[] Enumerable(int n)
		{
			var r = new int[n];
			for (var i = 0; i < n; i++)
				r[i] = i;

			return r;
		}

		[Test]
		public void TheMeteredScanFindsTheEngineAnswerForAnyQuotaAndCost()
		{
			var rng = new Random(1207);
			for (var round = 0; round < 300; round++)
			{
				var n = rng.Next(0, 60);
				var scores = new int[n];
				var cost = new int[n];
				var legal = new bool[n];
				for (var i = 0; i < n; i++)
				{
					scores[i] = rng.Next(0, 6) * 100;
					cost[i] = rng.Next(0, 900);
					legal[i] = true;
				}

				var minimum = rng.Next(0, 4) * 100;
				var engine = Engine(scores, minimum);
				foreach (var perTick in new[] { -5, 0, 1, 7, 100, 2000, 1000000 })
				{
					var m = Metered(scores, cost, legal, minimum, perTick);
					Assert.That((m.Found, m.Index, m.Score), Is.EqualTo(engine), $"n={n} min={minimum} perTick={perTick}");

					// A tick overshoots its quota by at most one candidate (its check and its score): the cost of a tick is bounded by the quota, not by the world.
					Assert.That(m.MaxTickWork, Is.AtMost(Math.Max(1, perTick) + 1 + 900), "bounded tick");
				}
			}
		}

		[Test]
		public void ACandidateThatLeftTheLegalSetCostsOneUnitAndCannotWin()
		{
			var m = Metered([4, 9, 9, 9], [50, 50, 50, 50], [true, false, true, true], 1, 1);
			Assert.That((m.Found, m.Index, m.Score), Is.EqualTo((true, 2, 9)));
			Assert.That(m.Ticks, Is.EqualTo(4), "one candidate per tick at a quota of 1");
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedOnceInTheGenericYamlAndHasItsOwnRow()
		{
			Assert.That(AblationIds.SupportPowerQuota, Is.EqualTo("sp_quota"));
			var info = Activator.CreateInstance(typeof(SupportPowerSliceBotModuleInfo));
			Assert.That(typeof(SupportPowerSliceBotModuleInfo).GetField("WorkQuota").GetValue(info), Is.EqualTo(false));
			Assert.That(typeof(SupportPowerSliceBotModuleInfo).GetField("WorkPerTick").GetValue(info), Is.EqualTo(2000));

			var q = Quota();
			Assert.That(q, Does.Contain("bool QuotaOn => Info.WorkQuota && !ablateQuota.Off(player, AblationIds.SupportPowerQuota);"));

			// The hook sits after the Active gate and the condition grant, before the candidate-count loop, which stays as it was.
			var m = MainFile();
			var gate = m.IndexOf("\t\t\tif (!Active)\n\t\t\t\treturn;", StringComparison.Ordinal);
			var hook = m.IndexOf("\t\t\tif (QuotaOn)\n\t\t\t{\n\t\t\t\tQuotaTick(bot, world.WorldTick);\n\t\t\t\tDropStale();\n\t\t\t\treturn;\n\t\t\t}", StringComparison.Ordinal);
			var loop = m.IndexOf("var unlimited = Info.CandidatesPerTick <= 0;", StringComparison.Ordinal);
			Assert.That(gate, Is.GreaterThan(0));
			Assert.That(hook, Is.GreaterThan(gate));
			Assert.That(loop, Is.GreaterThan(hook));

			var y = Source("packaging/ai.yaml");
			Assert.That(y, Does.Contain("\tSupportPowerSliceBotModule:\n\t\tRequiresCondition: genericbot\n\t\tSliceEnabled: true\n\t\tWorkQuota: true\n"));
			Assert.That(y.Split("WorkQuota: true").Length - 1, Is.EqualTo(1), "armed once");
		}

		[Test]
		public void TheMeteredScoreIsTheEngineFormulaAndNothingIsTimed()
		{
			var q = Quota();

			// SupportPowerDecisionAS.GetAttractiveness(WPos, Player), term for term, with the work counters added.
			Assert.That(q, Does.Contain("if (!world.Map.Contains(targetTile))\n\t\t\t\treturn 0;"));
			Assert.That(q, Does.Contain("var radiusToUse = new WDist(consideration.CheckRadius.Length);"));
			Assert.That(q, Does.Contain("foreach (var scrutinized in world.FindActorsInCircle(pos, radiusToUse))"));
			Assert.That(q, Does.Contain("answer += consideration.GetAttractiveness(scrutinized, player.RelationshipWith(scrutinized.Owner), player, decision.IgnoreVisibility);"));
			Assert.That(q, Does.Contain("var delta = new WVec(radiusToUse, radiusToUse, WDist.Zero);"));
			Assert.That(q, Does.Contain("foreach (var scrutinized in player.FrozenActorLayer.FrozenActorsInRegion(new CellRegion(world.Map.Grid.Type, tl, br)))"));
			Assert.That(q, Does.Contain("answer += consideration.GetAttractiveness(scrutinized, player.RelationshipWith(scrutinized.Owner), player);"));

			// The legality filter runs in the slice, the final check is metered, and the order is the engine module's.
			Assert.That(q, Does.Contain("if (Legal(a, decision))\n\t\t\t\t\t\trun.Candidates.Add(a);"));
			Assert.That(q, Does.Not.Contain(".Where("), "no whole-world filter in one tick");
			Assert.That(q, Does.Contain("MeteredAttractiveness(decision, run.BestPos) >= decision.MinimumAttractiveness;"));
			Assert.That(q, Does.Contain("{ SuppressVisualFeedback = true, ExtraData = uint.MaxValue });"));
			Assert.That(q, Does.Contain("work = Math.Max(1, Info.WorkPerTick);"));
			Assert.That(q, Does.Not.Contain("Stopwatch"));
			Assert.That(q, Does.Not.Contain("Elapsed"));
		}
	}
}
