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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-PLAYTEST-01 (Leader GO 12-07): the 12-07 6v6 playtest BDL timing rows show 288 ms support power calls. Slice 1 (row sp_quota): the slice scan is
	// metered in work units. Fix round (ChatGPT S5 section 5, Fable N1/N3): the run never spends more than its quota, not even inside one candidate's score, and it
	// resumes where it stopped. The behavioural tests drive SupportPowerQuotaRun itself (the class QuotaTick runs) through a world of plain values.
	// Pins: the switch is off in code and armed once in the generic yaml; the module's queries and terms are the engine's; the engine formula is unchanged; no clock.
	[TestFixture]
	public sealed class PerfPlaytest01Test
	{
		static string SourceDir => Path.Combine(AppContext.BaseDirectory, "source");

		static string Source(string file) => File.ReadAllText(Path.Combine(SourceDir, file)).Replace("\r\n", "\n");

		static string Quota() => Source("mods/Cameo/Traits/BotModules/SupportPowerSliceBotModule.Quota.cs");

		static string MainFile() => Source("mods/Cameo/Traits/BotModules/SupportPowerSliceBotModule.cs");

		// A world of plain values. Candidates are 0..n-1 and stand where their number says; an item is an int whose term is Term[item].
		sealed class World : ISupportPowerQuotaWorld<int, int, int>
		{
			public int ConsiderationCount = 1;
			public int MinimumScore = 1;
			public bool[] LegalNow;
			public bool[] OffMap;
			public bool CanAfford = true;

			// Items[(pos, consideration, frozen)] = the item ids a query finds there.
			public readonly Dictionary<(int, int, bool), int[]> Items = [];
			public readonly Dictionary<int, int> Term = [];
			public readonly HashSet<int> Gone = [];
			public int Queries;
			public int ScoredItems;

			// SP-QUOTA-FIX-01: 0 = whole queries (the interface default). Otherwise a query comes in parts of ChunkSize items, and each part after the first
			// repeats the first item of the part before it (as a frozen building across two engine bins does).
			public int ChunkSize;
			public int ChunkFetches;

			// SP-QUOTA-FIX-01: null = snapshot mode. Otherwise the candidate parts the world hands out (a candidate may repeat across parts).
			public List<int[]> CollectParts;

			int[] Found(int pos, int consideration, bool frozen)
			{
				var list = new List<int>();
				if (Items.TryGetValue((pos, consideration, frozen), out var found))
					foreach (var item in found)
						if (!Gone.Contains(item))
							list.Add(item);

				return list.ToArray();
			}

			public int QueryChunks(int pos, int consideration, bool frozen)
			{
				if (ChunkSize <= 0)
					return 1;

				var n = Found(pos, consideration, frozen).Length;
				return (n + ChunkSize - 1) / ChunkSize;
			}

			public void QueryChunk(int pos, int consideration, bool frozen, int chunk, List<int> into)
			{
				if (ChunkSize <= 0)
				{
					Query(pos, consideration, frozen, into);
					return;
				}

				ChunkFetches++;
				var found = Found(pos, consideration, frozen);
				if (chunk > 0 && (chunk - 1) * ChunkSize < found.Length)
					into.Add(found[(chunk - 1) * ChunkSize]);

				for (var k = chunk * ChunkSize; k < Math.Min(found.Length, (chunk + 1) * ChunkSize); k++)
					into.Add(found[k]);
			}

			public int CollectChunks => CollectParts?.Count ?? 0;

			public void CollectChunk(int chunk, List<int> into) => into.AddRange(CollectParts[chunk]);

			public int Considerations => ConsiderationCount;
			public int Minimum => MinimumScore;
			public bool Legal(int candidate) => LegalNow[candidate];
			public bool Affordable() => CanAfford;
			public int PositionOf(int candidate) => candidate;
			public bool OnMap(int pos) => OffMap == null || !OffMap[pos];

			public void Query(int pos, int consideration, bool frozen, List<int> into)
			{
				Queries++;
				// Like the engine queries, a query finds only what is in the world now.
				if (Items.TryGetValue((pos, consideration, frozen), out var found))
					foreach (var item in found)
						if (!Gone.Contains(item))
							into.Add(item);
			}

			public int Score(int item, int consideration, bool frozen, bool resumed)
			{
				ScoredItems++;
				return resumed && Gone.Contains(item) ? 0 : Term[item];
			}

			// SupportPowerDecisionAS.GetAttractiveness(WPos, Player) on this world, in one go.
			public int EngineScore(int pos)
			{
				if (!OnMap(pos))
					return 0;

				var answer = 0;
				for (var c = 0; c < ConsiderationCount; c++)
					foreach (var frozen in new[] { false, true })
						if (Items.TryGetValue((pos, c, frozen), out var found))
							foreach (var item in found)
								answer += Term[item];

				return answer;
			}

			// FindAttackLocationToSupportPower: the engine's loop over the legal candidates in order.
			public (bool Found, int Best, int Score) Engine(int n)
			{
				var best = 0;
				var index = -1;
				for (var i = 0; i < n; i++)
				{
					if (!LegalNow[i])
						continue;

					var s = EngineScore(i);
					if (s > best && s >= MinimumScore)
					{
						best = s;
						index = i;
					}
				}

				return (index >= 0, index, index >= 0 ? best : 0);
			}
		}

		static int[] Range(int n)
		{
			var r = new int[n];
			for (var i = 0; i < n; i++)
				r[i] = i;

			return r;
		}

		// Ticks the run like QuotaTick does (a fresh budget each tick, never less than one unit) until it is done. `between` runs after each tick but the last.
		static (int Ticks, int MaxTickWork, int TotalWork) Drive(SupportPowerQuotaRun<int, int, int> run, World world, int perTick, Action<int> between = null)
		{
			var ticks = 0;
			var maxTickWork = 0;
			var total = 0;
			for (var tick = run.StartTick; !run.Done; tick++)
			{
				var budget = Math.Max(1, perTick);
				var work = budget;
				run.Step(world, ref work, tick);
				Assert.That(work, Is.InRange(0, budget), "a tick spends from its budget and never more");
				var spent = budget - work;
				Assert.That(spent > 0 || run.Done, Is.True, "every tick makes progress");
				maxTickWork = Math.Max(maxTickWork, spent);
				total += spent;
				ticks++;
				Assert.That(ticks, Is.LessThan(1000000), "the run ends");
				if (!run.Done)
					between?.Invoke(tick);
			}

			return (ticks, maxTickWork, total);
		}

		static World RandomWorld(Random rng, int n, int maxItems)
		{
			var w = new World
			{
				ConsiderationCount = rng.Next(1, 4),
				MinimumScore = rng.Next(0, 4) * 100,
				LegalNow = new bool[n],
				OffMap = new bool[n],
			};

			var nextItem = 0;
			for (var i = 0; i < n; i++)
			{
				w.LegalNow[i] = rng.Next(0, 5) > 0;
				w.OffMap[i] = rng.Next(0, 20) == 0;
				for (var c = 0; c < w.ConsiderationCount; c++)
					foreach (var frozen in new[] { false, true })
					{
						var items = new int[rng.Next(0, maxItems)];
						for (var k = 0; k < items.Length; k++)
						{
							items[k] = nextItem;
							w.Term[nextItem++] = rng.Next(-2, 6) * 25;
						}

						w.Items[(i, c, frozen)] = items;
					}
			}

			return w;
		}

		[Test]
		public void OnAnUnchangedWorldTheRunFindsTheEngineAnswerAndNoTickSpendsMoreThanItsQuota()
		{
			var rng = new Random(1208);
			for (var round = 0; round < 200; round++)
			{
				var n = rng.Next(0, 40);
				var maxItems = rng.Next(1, 80);
				foreach (var perTick in new[] { -5, 0, 1, 7, 100, 2000, 1000000 })
				{
					var w = RandomWorld(new Random(round), n, maxItems);
					var engine = w.Engine(n);
					var run = new SupportPowerQuotaRun<int, int, int>(Range(n), 0);
					var d = Drive(run, w, perTick);

					Assert.That((run.Found, run.Found ? run.Best : -1, run.Found ? run.BestScore : 0), Is.EqualTo(engine), $"round={round} n={n} perTick={perTick}");
					Assert.That(d.MaxTickWork, Is.AtMost(Math.Max(1, perTick)), "the quota is a hard limit");
				}
			}
		}

		[Test]
		public void OneHugeCandidateIsScoredOverManyTicksWithinTheQuota()
		{
			// One candidate, three considerations, 5000 actors and 5000 frozen actors each: 30000 terms, far more than a tick's 100 units.
			var w = new World { ConsiderationCount = 3, MinimumScore = 1, LegalNow = [true] };
			var item = 0;
			for (var c = 0; c < 3; c++)
				foreach (var frozen in new[] { false, true })
				{
					var items = new int[5000];
					for (var k = 0; k < items.Length; k++)
					{
						items[k] = item;
						w.Term[item++] = 1;
					}

					w.Items[(0, c, frozen)] = items;
				}

			var run = new SupportPowerQuotaRun<int, int, int>([0], 0);
			var d = Drive(run, w, 100);

			Assert.That(d.MaxTickWork, Is.AtMost(100));
			Assert.That(run.Found && run.Best == 0 && run.BestScore == 30000, Is.True, "the score is whole after resuming");

			// Collect 1 + candidate check 1 + 6 queries + 30000 terms, then the final check (the run took more than one tick): legality 1 + 6 queries + 30000 terms
			// + the verdict 1 (SP-QUOTA-FIX-01: the verdict has its own unit).
			Assert.That(d.TotalWork, Is.EqualTo(1 + 1 + 6 + 30000 + 1 + 6 + 30000 + 1));
			Assert.That(d.Ticks, Is.EqualTo((d.TotalWork + 99) / 100));
		}

		[Test]
		public void AtAQuotaOfOneEveryTickSpendsExactlyOneUnit()
		{
			var w = RandomWorld(new Random(7), 12, 6);
			var engine = w.Engine(12);
			var run = new SupportPowerQuotaRun<int, int, int>(Range(12), 0);
			var d = Drive(run, w, 1);

			Assert.That((run.Found, run.Found ? run.Best : -1, run.Found ? run.BestScore : 0), Is.EqualTo(engine));
			Assert.That(d.MaxTickWork, Is.EqualTo(1));
			Assert.That(d.Ticks, Is.EqualTo(d.TotalWork));
		}

		[Test]
		public void ARunThatEndsInTheTickItBeganHasNoFinalCheck()
		{
			var w = RandomWorld(new Random(3), 10, 4);
			var engine = w.Engine(10);
			var run = new SupportPowerQuotaRun<int, int, int>(Range(10), 0);
			var d = Drive(run, w, 1000000);

			Assert.That(d.Ticks, Is.EqualTo(1));
			Assert.That((run.Found, run.Found ? run.Best : -1), Is.EqualTo((engine.Found, engine.Best)));
			Assert.That(w.Queries, Is.EqualTo(CountLegal(w, 10) * w.ConsiderationCount * 2 - OffMapLegal(w, 10) * w.ConsiderationCount * 2), "one score per legal candidate on the map, none again");
		}

		static int CountLegal(World w, int n)
		{
			var k = 0;
			for (var i = 0; i < n; i++)
				if (w.LegalNow[i])
					k++;

			return k;
		}

		static int OffMapLegal(World w, int n)
		{
			var k = 0;
			for (var i = 0; i < n; i++)
				if (w.LegalNow[i] && w.OffMap[i])
					k++;

			return k;
		}

		static World TwoCandidates()
		{
			// Candidate 0 scores 50, candidate 1 scores 300 (three actors of 100); minimum 100.
			var w = new World { ConsiderationCount = 1, MinimumScore = 100, LegalNow = [true, true] };
			w.Items[(0, 0, false)] = [0];
			w.Term[0] = 50;
			w.Items[(1, 0, false)] = [1, 2, 3];
			w.Term[1] = w.Term[2] = w.Term[3] = 100;
			return w;
		}

		[Test]
		public void AFinalTargetThatTurnedIllegalIsNotFired()
		{
			var w = TwoCandidates();
			var run = new SupportPowerQuotaRun<int, int, int>([0, 1], 0);
			Drive(run, w, 3, _ => { if (run.HasBest) w.LegalNow[1] = false; });
			Assert.That(run.HasBest && run.Best == 1, Is.True);
			Assert.That(run.Found, Is.False);
		}

		[Test]
		public void AFinalPlaceThatLostItsWorthOrAPowerNoLongerAffordableIsNotFired()
		{
			var w = TwoCandidates();
			var run = new SupportPowerQuotaRun<int, int, int>([0, 1], 0);
			Drive(run, w, 3, _ => { if (run.HasBest) w.Gone.UnionWith([1, 2, 3]); });
			Assert.That(run.HasBest && run.BestScore == 300, Is.True);
			Assert.That(run.Found, Is.False, "the actors that made the place worth it left before the final check");

			w = TwoCandidates();
			run = new SupportPowerQuotaRun<int, int, int>([0, 1], 0);
			Drive(run, w, 3, _ => { if (run.HasBest) w.CanAfford = false; });
			Assert.That(run.Found, Is.False);

			// Unchanged world over several ticks: the final check passes.
			w = TwoCandidates();
			run = new SupportPowerQuotaRun<int, int, int>([0, 1], 0);
			var d = Drive(run, w, 3);
			Assert.That(d.Ticks, Is.GreaterThan(1));
			Assert.That(run.Found && run.Best == 1, Is.True);
		}

		[Test]
		public void AnItemThatLeftTheWorldScoresNothingOnlyWhenTheScoreResumesInALaterTick()
		{
			// In one tick: the engine's score.
			var w = new World { ConsiderationCount = 1, MinimumScore = 1, LegalNow = [true] };
			w.Items[(0, 0, false)] = [0, 1, 2, 3];
			w.Term[0] = w.Term[1] = w.Term[2] = w.Term[3] = 10;
			var run = new SupportPowerQuotaRun<int, int, int>([0], 0);
			Drive(run, w, 1000);
			Assert.That(run.BestScore, Is.EqualTo(40));

			// A quota of 4: collect, check, query and the first term in tick 0; items 1-3 resume in tick 1, where item 3 has left the world.
			run = new SupportPowerQuotaRun<int, int, int>([0], 0);
			Drive(run, w, 4, _ => w.Gone.Add(3));
			Assert.That(run.HasBest && run.BestScore == 30, Is.True);
		}

		[Test]
		public void AHiddenCandidateIsNeverScoredAndLeavesTheAnswerAsIfItWereNotThere()
		{
			// A pair of worlds that differ only by one enemy the bot cannot see (the candidate rule says it is not legal): same answer, and it is not scored.
			var seen = RandomWorld(new Random(11), 8, 5);
			var hidden = RandomWorld(new Random(11), 9, 5);
			Array.Copy(seen.LegalNow, hidden.LegalNow, 8);
			Array.Copy(seen.OffMap, hidden.OffMap, 8);
			hidden.LegalNow[8] = false;
			hidden.OffMap[8] = false;
			hidden.ConsiderationCount = seen.ConsiderationCount;
			hidden.MinimumScore = seen.MinimumScore;
			hidden.Items.Clear();
			hidden.Term.Clear();
			foreach (var pair in seen.Items)
				hidden.Items[pair.Key] = pair.Value;
			foreach (var pair in seen.Term)
				hidden.Term[pair.Key] = pair.Value;
			hidden.Items[(8, 0, false)] = [999999];
			hidden.Term[999999] = 1000000;

			foreach (var perTick in new[] { 1, 5, 2000 })
			{
				var a = new SupportPowerQuotaRun<int, int, int>(Range(8), 0);
				var b = new SupportPowerQuotaRun<int, int, int>(Range(9), 0);
				hidden.ScoredItems = seen.ScoredItems = 0;
				Drive(a, seen, perTick);
				Drive(b, hidden, perTick);
				Assert.That((b.Found, b.Found ? b.Best : -1, b.BestScore), Is.EqualTo((a.Found, a.Found ? a.Best : -1, a.BestScore)), $"perTick={perTick}");
				Assert.That(hidden.ScoredItems, Is.EqualTo(seen.ScoredItems), "the hidden one is never looked at");
			}
		}

		[Test]
		public void ACandidateOffTheMapCostsOnlyItsCheckAndScoresNothing()
		{
			var w = new World { ConsiderationCount = 2, MinimumScore = 1, LegalNow = [true], OffMap = [true] };
			w.Items[(0, 0, false)] = [0];
			w.Term[0] = 500;
			var run = new SupportPowerQuotaRun<int, int, int>([0], 0);
			var d = Drive(run, w, 1000);
			Assert.That(run.Found, Is.False);
			Assert.That(w.Queries, Is.EqualTo(0));
			Assert.That(d.TotalWork, Is.EqualTo(2), "collect + candidate check");
		}

		// SP-QUOTA-FIX-01 (ChatGPT S6 P1): a dense query is fetched in parts, one unit each, and an item a later part repeats counts once.
		[Test]
		public void AQueryInPartsGivesTheEngineAnswerWithinTheQuotaAndCountsARepeatOnce()
		{
			var rng = new Random(1209);
			for (var round = 0; round < 150; round++)
			{
				var n = rng.Next(0, 30);
				var maxItems = rng.Next(1, 60);
				foreach (var chunk in new[] { 1, 3, 17 })
					foreach (var perTick in new[] { 1, 7, 100, 1000000 })
					{
						var w = RandomWorld(new Random(round), n, maxItems);
						w.ChunkSize = chunk;
						var engine = w.Engine(n);
						var run = new SupportPowerQuotaRun<int, int, int>(Range(n), 0);
						var d = Drive(run, w, perTick);
						Assert.That((run.Found, run.Found ? run.Best : -1, run.Found ? run.BestScore : 0), Is.EqualTo(engine), $"round={round} chunk={chunk} perTick={perTick}");
						Assert.That(d.MaxTickWork, Is.AtMost(Math.Max(1, perTick)));
					}
			}
		}

		[Test]
		public void OneHugeQueryInPartsCostsOneUnitPerPartAndPerItem()
		{
			// One candidate, one consideration, 1000 actors in parts of 10: 100 parts; every part after the first repeats one item (99 repeats, never scored).
			var w = new World { ConsiderationCount = 1, MinimumScore = 1, LegalNow = [true], ChunkSize = 10 };
			var items = new int[1000];
			for (var k = 0; k < items.Length; k++)
			{
				items[k] = k;
				w.Term[k] = 1;
			}

			w.Items[(0, 0, false)] = items;
			var run = new SupportPowerQuotaRun<int, int, int>([0], 0);
			var d = Drive(run, w, 1000000);
			Assert.That(run.Found && run.BestScore == 1000, Is.True, "a repeat counts once");
			Assert.That(w.ScoredItems, Is.EqualTo(1000));

			// Collect 1 + check 1 + actors: 100 parts + 1000 terms; frozen: this world splits an empty query into 0 parts, so it fetches nothing and costs nothing
			// (TRAIN-FIX-01: the old "+ 1" assumed one part; the run meters only fetches, and the module's bin count is never 0 for a real circle).
			Assert.That(d.TotalWork, Is.EqualTo(1 + 1 + 100 + 1000));
			Assert.That(d.Ticks, Is.EqualTo(1));

			// At 50 units a tick the same score resumes across ticks, never past the quota, and ends with the metered final check.
			w.ScoredItems = 0;
			run = new SupportPowerQuotaRun<int, int, int>([0], 0);
			d = Drive(run, w, 50);
			Assert.That(d.MaxTickWork, Is.AtMost(50));
			Assert.That(run.Found && run.BestScore == 1000, Is.True);
		}

		[Test]
		public void CandidatesInPartsAreTakenOnceAndCostAUnitPerPartAndPerCandidate()
		{
			// The engine order 0..n-1 in parts of up to 4, each part after the first repeating the last candidate of the part before (an actor that moved bins).
			foreach (var seed in new[] { 1, 2, 3, 4, 5 })
			{
				var n = 13;
				var w = RandomWorld(new Random(seed), n, 6);
				var parts = new List<int[]>();
				for (var start = 0; start < n; start += 4)
				{
					var part = new List<int>();
					if (start > 0)
						part.Add(start - 1);

					for (var k = start; k < Math.Min(n, start + 4); k++)
						part.Add(k);

					parts.Add(part.ToArray());
				}

				w.CollectParts = parts;
				var engine = w.Engine(n);
				foreach (var perTick in new[] { 1, 3, 1000000 })
				{
					var run = new SupportPowerQuotaRun<int, int, int>(0);
					var d = Drive(run, w, perTick);
					Assert.That((run.Found, run.Found ? run.Best : -1, run.Found ? run.BestScore : 0), Is.EqualTo(engine), $"seed={seed} perTick={perTick}");
					Assert.That(run.CandidateCount, Is.EqualTo(CountLegal(w, n)), "a repeated candidate is taken once");

					// Fable N1: the candidate order is the parts' order; on a tie the first in that order keeps the best (strictly higher replaces).
					if (run.Found)
						for (var k = 0; k < run.Best; k++)
							Assert.That(!w.LegalNow[k] || w.EngineScore(k) < run.BestScore || w.EngineScore(k) < w.MinimumScore, Is.True, $"no earlier candidate ties the best: {k}");
					Assert.That(d.MaxTickWork, Is.AtMost(Math.Max(1, perTick)));
				}

				// No parts at all: the run ends with nothing found and spends nothing more than its checks.
				var empty = new World { ConsiderationCount = 1, MinimumScore = 1, LegalNow = [], CollectParts = [] };
				var none = new SupportPowerQuotaRun<int, int, int>(0);
				Drive(none, empty, 10);
				Assert.That(none.Found, Is.False);
			}
		}

		[Test]
		public void TheVerdictTakesItsOwnUnitAndNeverRunsAtZeroBudget()
		{
			var q = Source("mods/Cameo/Traits/BotModules/SupportPowerQuotaRun.cs");
			Assert.That(q, Does.Contain("\t\t\t\t\t\tphase = Phase.FinalVerdict;\n"));
			Assert.That(q, Does.Contain("\t\t\t\t\tcase Phase.FinalVerdict:\n\t\t\t\t\t\t// Asked in the tick the verdict runs: the target must still be legal, the power affordable, the place worth it.\n\t\t\t\t\t\twork--;\n\t\t\t\t\t\tFinish(world.Legal(Best) && world.Affordable() && answer >= world.Minimum);"));

			// At one unit a tick every tick spends exactly one unit, the verdict included.
			var w = TwoCandidates();
			var run = new SupportPowerQuotaRun<int, int, int>([0, 1], 0);
			var d = Drive(run, w, 1);
			Assert.That(d.Ticks, Is.EqualTo(d.TotalWork));
			Assert.That(run.Found && run.Best == 1, Is.True);
		}

		[Test]
		public void TheBinPartsMatchTheEnginePartitions()
		{
			// ActorMap: every coordinate falls in exactly the bin whose span holds it, the spans of a row of bins are disjoint and cover every coordinate.
			var rng = new Random(1210);
			foreach (var (bin, count) in new[] { (10, 1), (10, 13), (7, 5), (1, 40) })
			{
				for (var k = 0; k < 2000; k++)
				{
					var x = rng.Next(-30000, count * bin * 1024 + 30000);
					var b = SupportPowerSliceBotModule.ActorBinOf(x, bin, count);
					var (lo, hi) = SupportPowerSliceBotModule.ActorBinSpan(b, bin, count);
					Assert.That(x, Is.InRange(lo, hi), $"x={x} bin={bin} count={count}");
				}

				for (var b = 0; b + 1 < count; b++)
					Assert.That(SupportPowerSliceBotModule.ActorBinSpan(b + 1, bin, count).Lo, Is.EqualTo(SupportPowerSliceBotModule.ActorBinSpan(b, bin, count).Hi + 1));
			}

			// Frozen region: the aligned parts cover [from, to) exactly, in order, and each lies in one partition bin.
			for (var k = 0; k < 2000; k++)
			{
				var bin = rng.Next(1, 16);
				var from = rng.Next(0, 200);
				var to = rng.Next(0, 260);
				var parts = SupportPowerSliceBotModule.AlignedParts(from, to, bin);
				if (to <= from)
				{
					Assert.That(parts, Is.EqualTo(0));
					continue;
				}

				var at = from;
				for (var i = 0; i < parts; i++)
				{
					var (start, end) = SupportPowerSliceBotModule.AlignedPart(from, to, bin, i);
					Assert.That(start, Is.EqualTo(at));
					Assert.That(end, Is.GreaterThan(start));
					Assert.That((end - 1) / bin, Is.EqualTo(start / bin), "one bin per part");
					at = end;
				}

				Assert.That(at, Is.EqualTo(to), $"from={from} to={to} bin={bin}");
			}
		}

		[Test]
		public void TheModuleSplitsBothQueriesAndTheCollectionAtTheEngineBins()
		{
			var q = Quota();
			Assert.That(q, Does.Contain("foreach (var scrutinized in world.ActorMap.ActorsInBox(tl, br))\n\t\t\t\t\t\tif ((scrutinized.CenterPosition - pos).HorizontalLengthSquared <= radiusToUse.LengthSquared)"));
			Assert.That(q, Does.Contain("module.player.FrozenActorLayer.FrozenActorsInRegion(new CellRegion(world.Map.Grid.Type, new CPos(sx, sy), new CPos(ex, ey)))"));
			Assert.That(q, Does.Contain("public int CollectChunks => module.actorCols * module.actorRows;"));
			Assert.That(q, Does.Contain("foreach (var a in m.world.ActorMap.ActorsInBox(new WPos(xLo, yLo, 0), new WPos(xHi, yHi, 0)))"));

			// The bin layout is the engine's: ActorMap cols = width / bin + 1 (ActorMap.cs), the frozen partition rounds away from zero (SpatiallyPartitioned).
			Assert.That(q, Does.Contain("actorCols = size.Width / actorBin + 1;"));
			Assert.That(q, Does.Contain("frozenCols = Exts.IntegerDivisionRoundingAwayFromZero(size.Width, frozenBin);"));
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
		public void TheModuleRunsTheRunWithTheEngineQueriesAndTermsAndNothingIsTimed()
		{
			var q = Quota();

			// QuotaTick hands the shared budget to the run; the run, not the module, decides when to stop.
			Assert.That(q, Does.Contain("work = Math.Max(1, Info.WorkPerTick);"));
			Assert.That(q, Does.Contain("run.Step(scan.World, ref work, now);"));
			Assert.That(q, Does.Contain("var sp = quotaOrder[(first + i) % count];"), "the powers take turns at the head of the tick");
			// SP-QUOTA-FIX-01 (ChatGPT S6 P1): no whole-index copy; the run collects bin by bin on the budget.
			Assert.That(q, Does.Contain("scan = new QuotaScan(new SupportPowerQuotaRun<Actor, WPos, object>(now), new QuotaWorld(this, sp, decision));"));
			Assert.That(q, Does.Not.Contain("ActorsHavingTrait"));
			Assert.That(q, Does.Not.Contain(".Where("), "no whole-world filter in one tick");

			// The queries and terms of SupportPowerDecisionAS.GetAttractiveness(WPos, Player).
			Assert.That(q, Does.Contain("public bool OnMap(WPos pos) => module.world.Map.Contains(module.world.Map.CellContaining(pos));"));
			Assert.That(q, Does.Contain("var radiusToUse = new WDist(decision.Considerations[index].CheckRadius.Length);"));
			Assert.That(q, Does.Contain("foreach (var scrutinized in world.FindActorsInCircle(pos, radiusToUse))"));
			Assert.That(q, Does.Contain("var delta = new WVec(radiusToUse, radiusToUse, WDist.Zero);"));
			Assert.That(q, Does.Contain("foreach (var scrutinized in module.player.FrozenActorLayer.FrozenActorsInRegion(new CellRegion(world.Map.Grid.Type, tl, br)))"));
			Assert.That(q, Does.Contain("return consideration.GetAttractiveness(fa, player.RelationshipWith(fa.Owner), player);"));
			Assert.That(q, Does.Contain("return consideration.GetAttractiveness(a, player.RelationshipWith(a.Owner), player, decision.IgnoreVisibility);"));
			Assert.That(q, Does.Contain("if (resumed && (a.IsDead || !a.IsInWorld))"));
			Assert.That(q, Does.Contain("if (resumed && !fa.IsValid)"));
			Assert.That(q, Does.Contain("{ SuppressVisualFeedback = true, ExtraData = uint.MaxValue });"));

			// A power replaced under the same key is dropped as well (the key alone kept the old instance forever).
			Assert.That(MainFile(), Does.Contain("bool Gone(SupportPowerInstance sp) => !supportPowerManager.Powers.TryGetValue(sp.Key, out var current) || current != sp;"));

			foreach (var file in new[] { q, Source("mods/Cameo/Traits/BotModules/SupportPowerQuotaRun.cs") })
			{
				Assert.That(file, Does.Not.Contain("Stopwatch"));
				Assert.That(file, Does.Not.Contain("Elapsed"));
			}
		}

		[Test]
		public void TheEngineFormulaTheModuleCopiesIsUnchanged()
		{
			// Fable N3: the module copies SupportPowerDecisionAS.GetAttractiveness(WPos, Player) as queries and terms. If the engine changes it, this fails.
			var e = Source("engine/SupportPowerDecisionAS.cs");
			Assert.That(e, Does.Contain(
				"\t\t\tif (!world.Map.Contains(targetTile))\n\t\t\t\treturn 0;\n\n" +
				"\t\t\tforeach (var consideration in Considerations)\n\t\t\t{\n" +
				"\t\t\t\tvar radiusToUse = new WDist(consideration.CheckRadius.Length);\n\n" +
				"\t\t\t\tvar checkActors = world.FindActorsInCircle(pos, radiusToUse);\n" +
				"\t\t\t\tforeach (var scrutinized in checkActors)\n" +
				"\t\t\t\t\tanswer += consideration.GetAttractiveness(scrutinized, firedBy.RelationshipWith(scrutinized.Owner), firedBy, IgnoreVisibility);\n\n" +
				"\t\t\t\tvar delta = new WVec(radiusToUse, radiusToUse, WDist.Zero);\n" +
				"\t\t\t\tvar tl = world.Map.CellContaining(pos - delta);\n" +
				"\t\t\t\tvar br = world.Map.CellContaining(pos + delta);\n" +
				"\t\t\t\tvar checkFrozen = firedBy.FrozenActorLayer.FrozenActorsInRegion(new CellRegion(world.Map.Grid.Type, tl, br));\n\n" +
				"\t\t\t\t// IsValid check filters out Frozen Actors that have not initizialized their Owner\n" +
				"\t\t\t\tforeach (var scrutinized in checkFrozen)\n" +
				"\t\t\t\t\tanswer += consideration.GetAttractiveness(scrutinized, firedBy.RelationshipWith(scrutinized.Owner), firedBy);\n" +
				"\t\t\t}\n\n\t\t\treturn answer;"));
		}
	}
}
