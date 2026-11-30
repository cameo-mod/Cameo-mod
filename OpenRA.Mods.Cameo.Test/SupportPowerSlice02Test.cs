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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// SUPPORTPOWER-SLICE-02 (Orchestrator 11-30): with slice 01 on, one place still costs 3.7 to 13.6 ms (game PT-M2), because the engine's score walks the
	// actors near the place once per consideration and weighs every one of them again for every place. The memo weighs an actor once per bot tick and asks the
	// world once per distinct radius per place. Pins: the score is the engine's sum for every place (overflow included); a scan gives the same target with
	// either scorer; a weight is computed once per bot tick and forgotten at the next; the switch is off by default and has its own row.
	[TestFixture]
	public sealed class SupportPowerSlice02Test
	{
		sealed record Rule(int Id, int Radius, int Scale);

		sealed record Thing(int Id, int X, int Y, int Value);

		sealed class TestWorld
		{
			public readonly List<Thing> Actors = [];
			public readonly List<Thing> Frozen = [];
			public int ActorQueries;
			public int FrozenQueries;
			public int WeightCalls;
			public int Bonus;

			// A circle for actors and a square for frozen actors, as in the engine.
			public IEnumerable<Thing> ActorsIn(int x, int y, int r)
			{
				ActorQueries++;
				return Actors.Where(a => ((long)(a.X - x) * (a.X - x)) + ((long)(a.Y - y) * (a.Y - y)) <= (long)r * r);
			}

			public IEnumerable<Thing> FrozenIn(int x, int y, int r)
			{
				FrozenQueries++;
				return Frozen.Where(f => Math.Abs(f.X - x) <= r && Math.Abs(f.Y - y) <= r);
			}

			public int Weight(Rule rule, Thing t)
			{
				WeightCalls++;
				return unchecked((rule.Scale * t.Value) + Bonus);
			}
		}

		// The engine's function (SupportPowerDecisionAS.GetAttractiveness(WPos, Player)) written out: for every consideration, every actor in the circle, then
		// every frozen actor in the square, one weight each, added in that order.
		static int Engine(TestWorld w, IReadOnlyList<Rule> rules, int x, int y)
		{
			var answer = 0;
			foreach (var rule in rules)
			{
				foreach (var a in w.ActorsIn(x, y, rule.Radius))
					answer = unchecked(answer + w.Weight(rule, a));

				foreach (var f in w.FrozenIn(x, y, rule.Radius))
					answer = unchecked(answer + w.Weight(rule, f));
			}

			return answer;
		}

		static int Memo(SupportPowerSliceMemo<Rule, Thing, Thing> memo, TestWorld w, IReadOnlyList<Rule> rules, int x, int y) =>
			memo.Score(rules, r => r.Radius, r => w.ActorsIn(x, y, r), r => w.FrozenIn(x, y, r), w.Weight, w.Weight);

		static TestWorld RandomWorld(Random random, int actors, int frozen, bool huge)
		{
			var w = new TestWorld();
			for (var i = 0; i < actors; i++)
				w.Actors.Add(new Thing(i, random.Next(0, 60), random.Next(0, 60), huge ? random.Next(int.MinValue, int.MaxValue) : random.Next(-50, 2000)));

			for (var i = 0; i < frozen; i++)
				w.Frozen.Add(new Thing(1000 + i, random.Next(0, 60), random.Next(0, 60), huge ? random.Next(int.MinValue, int.MaxValue) : random.Next(0, 2000)));

			return w;
		}

		static List<Rule> RandomRules(Random random, int count)
		{
			// few distinct radii on purpose: several considerations share one, as in the shipped decisions
			var radii = new[] { 3, 5, 5, 8, 12 };
			var rules = new List<Rule>();
			for (var i = 0; i < count; i++)
				rules.Add(new Rule(i, radii[random.Next(radii.Length)], random.Next(-3, 120)));

			return rules;
		}

		[Test]
		public void TheScoreIsTheEnginesSumForEveryPlaceOverflowIncluded()
		{
			var random = new Random(20261130);
			for (var round = 0; round < 60; round++)
			{
				var huge = round % 3 == 0;
				var w = RandomWorld(random, random.Next(0, 80), random.Next(0, 20), huge);
				var rules = RandomRules(random, random.Next(0, 9));
				var memo = new SupportPowerSliceMemo<Rule, Thing, Thing>();

				for (var tick = 0; tick < 3; tick++)
				{
					memo.NewTick();
					for (var place = 0; place < 25; place++)
					{
						var x = random.Next(-5, 65);
						var y = random.Next(-5, 65);
						Assert.That(Memo(memo, w, rules, x, y), Is.EqualTo(Engine(w, rules, x, y)), $"round {round} tick {tick} place {place}");
					}
				}
			}
		}

		[Test]
		public void AWeightIsComputedOncePerBotTickAndTheWorldIsAskedOncePerDistinctRadius()
		{
			var w = new TestWorld();
			for (var i = 0; i < 10; i++)
				w.Actors.Add(new Thing(i, i, 0, 10 + i));

			w.Frozen.Add(new Thing(1000, 2, 2, 7));
			var rules = new List<Rule> { new(0, 5, 2), new(1, 5, 3), new(2, 100, 1), new(3, 5, 4) };
			var memo = new SupportPowerSliceMemo<Rule, Thing, Thing>();
			memo.NewTick();

			// one place: two distinct radii = two actor queries and two frozen queries, for four considerations
			Memo(memo, w, rules, 0, 0);
			Assert.That((w.ActorQueries, w.FrozenQueries, memo.Queries), Is.EqualTo((2, 2, 4)));

			// radius 5 at (0,0) holds actors 0..5 and the frozen one; radius 100 holds all ten and the frozen one
			var first = (3 * 7) + 11;
			Assert.That((w.WeightCalls, memo.Computed, memo.Reused), Is.EqualTo((first, first, 0)));

			// the same place again, and a place next to it: no weight of a known actor is computed twice
			Memo(memo, w, rules, 0, 0);
			Assert.That(w.WeightCalls, Is.EqualTo(first));
			Assert.That(memo.Reused, Is.EqualTo(first));
			Memo(memo, w, rules, 1, 0);
			Assert.That(w.WeightCalls, Is.EqualTo(first + 3), "actor 6 is new for the three radius-5 considerations, everything else is remembered");

			// a new bot tick forgets everything: a weight that changed is seen
			w.Bonus = 1;
			Assert.That(Memo(memo, w, rules, 0, 0), Is.Not.EqualTo(Engine(w, rules, 0, 0)), "inside one bot tick the remembered weight stands (nothing changes inside one)");
			memo.NewTick();
			Assert.That((memo.Computed, memo.Reused, memo.Queries), Is.EqualTo((0, 0, 0)));
			Assert.That(Memo(memo, w, rules, 0, 0), Is.EqualTo(Engine(w, rules, 0, 0)));
		}

		[Test]
		public void AScanFindsTheSameTargetWithEitherScorerAtAnyBudget()
		{
			var random = new Random(4711);
			for (var round = 0; round < 40; round++)
			{
				var w = RandomWorld(random, random.Next(1, 70), random.Next(0, 15), round % 4 == 0);
				var rules = RandomRules(random, random.Next(1, 7));
				var minimum = new[] { 1, 500, 100000 }[round % 3];
				var candidates = w.Actors.ToList();

				foreach (var budget in new[] { 0, 1, 7, 32 })
				{
					// the order stream of the two: (step, found, target, score) at the end of the scan
					var engine = Run(candidates, budget, minimum, t => Engine(w, rules, t.X, t.Y), null);
					var memo = new SupportPowerSliceMemo<Rule, Thing, Thing>();
					var memoed = Run(candidates, budget, minimum, t => Memo(memo, w, rules, t.X, t.Y), memo.NewTick);
					Assert.That(memoed, Is.EqualTo(engine), $"round {round} budget {budget}");
				}
			}
		}

		static (int Steps, bool Found, int Target, int Score) Run(List<Thing> candidates, int budget, int minimum, Func<Thing, int> score, Action newTick)
		{
			var scan = new SupportPowerSliceScan<Thing>(candidates, 0);
			var steps = 0;
			do
			{
				newTick?.Invoke();
				scan.Step(budget, _ => true, score, minimum);
				steps++;
			}
			while (!scan.Done);

			return (steps, scan.HasBest, scan.HasBest ? scan.Best.Id : -1, scan.BestScore);
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// Sonnet N2: a source pin is about the code, not its layout. Both sides are compared with every run of whitespace as one space.
		static string Flat(string text) => Regex.Replace(text, @"\s+", " ").Trim();

		static void Has(string source, string code, string why = null) => Assert.That(Flat(source), Does.Contain(Flat(code)), why);

		[Test]
		public void TheSwitchIsOffByDefaultHasItsOwnRowAndIsArmedOnceForTheGenericBot()
		{
			Assert.That(AblationIds.SupportPowerSliceMemo, Is.EqualTo("sp_slice_memo"));
			var info = Activator.CreateInstance(typeof(SupportPowerSliceBotModuleInfo));
			Assert.That(typeof(SupportPowerSliceBotModuleInfo).GetField("ScoreMemo").GetValue(info), Is.EqualTo(false));
			Assert.That(typeof(SupportPowerSliceBotModuleInfo).GetField("ScoreMemoOracle").GetValue(info), Is.EqualTo(false));

			var m = Source("mods/Cameo/Traits/BotModules/SupportPowerSliceBotModule.cs");
			Has(m, "bool MemoOn => Info.ScoreMemo && !ablateMemo.Off(player, AblationIds.SupportPowerSliceMemo);");
			Has(m, "if (!memoOn) return decision.GetAttractiveness(pos, player);", "switch or row off = the engine's function, as in slice 01");
			var y = Source("packaging/ai.yaml");
			Assert.That(y.Split("ScoreMemo: true").Length - 1, Is.EqualTo(1), "armed once");
			Assert.That(y, Does.Contain("\tSupportPowerSliceBotModule:\n\t\tRequiresCondition: genericbot\n\t\tSliceEnabled: true\n"), "in the genericbot-only block: the classic bot has no slice module");
			Assert.That(y.IndexOf("ScoreMemo: true", StringComparison.Ordinal), Is.GreaterThan(y.IndexOf("\tSupportPowerSliceBotModule:\n", StringComparison.Ordinal)));
			Assert.That(y.IndexOf("ScoreMemo: true", StringComparison.Ordinal), Is.LessThan(y.IndexOf("\tSupportPowerBotASModule:\n", StringComparison.Ordinal)));
			Assert.That(y, Does.Not.Contain("ScoreMemoOracle"), "the oracle doubles the cost: it is set in a parity game's tree only, never in the shipped yaml");
		}

		[Test]
		public void TheModuleUsesTheEnginesQueriesAndWeightsAndForgetsEveryBotTick()
		{
			var m = Source("mods/Cameo/Traits/BotModules/SupportPowerSliceBotModule.cs");

			// the engine's map test comes first, as in the engine
			Has(m, "if (!world.Map.Contains(world.Map.CellContaining(pos))) return 0;");

			// the engine's two queries and two weight calls
			Has(m, "actorsIn = r => world.FindActorsInCircle(scorePos, new WDist(r));");
			Has(m, "var delta = new WVec(radiusToUse, radiusToUse, WDist.Zero); var tl = world.Map.CellContaining(scorePos - delta); var br = world.Map.CellContaining(scorePos + delta); " +
				"return player.FrozenActorLayer.FrozenActorsInRegion(new CellRegion(world.Map.Grid.Type, tl, br));");
			Has(m, "actorWeight = (c, a) => c.GetAttractiveness(a, player.RelationshipWith(a.Owner), player, scoreDecision.IgnoreVisibility);");
			Has(m, "frozenWeight = (c, f) => c.GetAttractiveness(f, player.RelationshipWith(f.Owner), player);");

			// forgotten at the start of every bot tick, before the first score
			Has(m, "var wasOn = memoOn; memoOn = MemoOn; if (memoOn || wasOn) memo.NewTick(); var unlimited", "also on the tick the memo goes from on to off (Sonnet delta N3)");
			Has(m, "if (!Active) { ForgetMemo(); return; }");
			Has(m, "void ForgetMemo() { if (!memoOn) return; memo.NewTick(); memoOn = false; }");

			// and nothing is kept once the module is no longer active (Sonnet N3)
			Has(m, "running.Clear(); // Sonnet N3: nothing is remembered past the module's active time (the weights hold actor references). ForgetMemo();");

			// both score sites go through the one function
			Assert.That(m.Split("decision.GetAttractiveness(").Length - 1, Is.EqualTo(2), "the engine's function is called in Score (memo off) and in the DEV oracle, nowhere else");

			// the remembered weights are looked up, never walked: nothing depends on dictionary order
			var k = Source("mods/Cameo/Traits/BotModules/SupportPowerSliceMemo.cs");
			Assert.That(k, Does.Not.Contain("in actorWeights"));
			Assert.That(k, Does.Not.Contain("in frozenWeights"));
		}
	}
}
