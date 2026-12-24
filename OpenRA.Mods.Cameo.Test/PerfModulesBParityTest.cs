#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class PerfModulesBParityTest
	{
		// Supply deterministic queue times rather than constructing a world. One identity
		// may be offered at different speeds by multiple distinct queues.
		sealed record Offer(string Name, int Cost, bool Power);
		readonly HashSet<Offer> seen = new(System.Collections.Generic.ReferenceEqualityComparer.Instance);

		readonly Offer first = new Offer("first", 300, true);
		readonly Offer tie = new Offer("tie", 300, true);
		readonly Offer other = new Offer("other", 200, false);
		readonly Offer expensive = new Offer("unused", 900, false);

		(string Name, int Ticks)[] Plan(bool lazy, int producers, bool prerequisite, int handicap, out int reads)
		{
			var legal = new List<(Offer Item, int Cost, int Ticks)>();
			(Offer Item, int Cost, int Ticks) link = default, plant = default;
			var calls = 0;
			seen.Clear();
			foreach (var queue in new[] { 1, 1, 2 }.Distinct())
				foreach (var item in new[] { first, tie, other, expensive })
				{
					if (!prerequisite && ReferenceEquals(item, first))
						continue;

					int Time()
					{
						calls++;
						return item.Cost * handicap / (100 * producers) + queue;
					}

					var cost = item.Cost;
					int? ticks = lazy ? null : Time();
					(Offer, int, int) Entry() => (item, cost, ticks ??= Time());
					if (link.Item == null || cost < link.Cost)
						link = Entry();

					if (ReferenceEquals(item, expensive))
						continue;

					if (lazy ? seen.Add(item) : !legal.Any(e => ReferenceEquals(e.Item, item)))
						legal.Add(Entry());

					if (item.Power && (plant.Item == null || cost < plant.Cost))
						plant = Entry();
				}

			reads = calls;
			return legal.Prepend(plant).Prepend(link).Select(x => (x.Item.Name, x.Ticks)).ToArray();
		}

		[Test]
		public void FirstQueueAndFirstTieWinAndEachReplanReadsFreshTime()
		{
			foreach (var (count, unlocked, speed, expected) in new[]
			{
				(1, true, 100, 301), (2, true, 100, 151), (2, false, 100, 151),
				(2, false, 120, 181), (1, true, 100, 301)
			})
			{
				var oldPlan = Plan(false, count, unlocked, speed, out var eager);
				var current = Plan(true, count, unlocked, speed, out var lazy);
				Assert.That(current, Is.EqualTo(oldPlan));
				Assert.That(current[1], Is.EqualTo((unlocked ? "first" : "tie", expected)));
				Assert.That(current.Length, Is.EqualTo(unlocked ? 5 : 4));
				Assert.That(lazy, Is.EqualTo(current.Length - 2));
				Assert.That(lazy, Is.LessThan(eager));
			}
		}

		[Test]
		public void LiveAvailabilityAndDrawStreamAgreeAcrossRolls()
		{
			static ReplacementMapCA.Fact Unit(string name, params string[] to) =>
				new(name, new HashSet<string> { "Infantry" }, new HashSet<string>(), new HashSet<string> { "upgrade" }, to);

			var map = ReplacementMapCA.Build(new[] { Unit("a", "new"), Unit("b", "new"), Unit("new"), Unit("plain") });
			var table = new Dictionary<string, int> { ["plain"] = 2, ["a"] = 3, ["b"] = 7, ["absent"] = 4 };
			var plans = map.MappedPlans(table.Keys);
			Assert.That(plans, Is.EqualTo(new[] { "a", "b" }));
			Assert.That(map.MappedPlans(new[] { "absent", "plain" }), Is.Empty);
			var scratch = new HashSet<string>(StringComparer.Ordinal);

			foreach (var (available, expected) in new[]
			{
				(new[] { "new", "plain", "new" }, 7), (new[] { "b", "new" }, 3),
				(new[] { "a", "b", "new" }, 0), (new[] { "plain" }, 0),
				(Array.Empty<string>(), 0), (new[] { "new" }, 7)
			})
			{
				string Trace(IEnumerable<string> keys, HashSet<string> live)
				{
					var shares = new Dictionary<string, int>();
					foreach (var key in keys)
					{
						var target = map.FirstBuildableReplacement(key, live);
						if (target != null)
							shares[target] = Math.Max(shares.GetValueOrDefault(target), table[key]);
					}

					Assert.That(shares.GetValueOrDefault("new"), Is.EqualTo(expected));
					var pool = live.Where(x => table.ContainsKey(x) || shares.ContainsKey(x)).OrderBy(x => x, StringComparer.Ordinal).ToArray();
					if (pool.Length == 0)
						return "no draw";

					var fractions = pool.Select(x => Math.Max(table.GetValueOrDefault(x), shares.GetValueOrDefault(x))).ToArray();
					var neutral = Enumerable.Repeat(100, pool.Length).ToArray();
					var draws = new List<int>();
					var result = UnitPickArbiter.Decide(fractions, neutral, neutral, 1, Enumerable.Repeat(1d, pool.Length).ToArray(),
						null, bound => { draws.Add(bound); return bound / 2; });
					Assert.That(draws, Is.EqualTo(new[] { result.Bound }));
					return $"{string.Join(",", pool)}|{string.Join(",", result.Units)}|{result.Bound}|{pool[result.Pick]}";
				}

				var before = Trace(table.Keys, available.ToHashSet(StringComparer.Ordinal));
				scratch.Clear();
				foreach (var name in available)
					scratch.Add(name);

				Assert.That(Trace(plans, scratch), Is.EqualTo(before));
			}
		}

		[Test]
		public void ProductionSeamsKeepLocalTimeAndDoNotDraw()
		{
			static string Read(string part) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source/mods", part));
			var planner = Read("Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			var pick = planner.Substring(planner.IndexOf("int Queues) CheapestBuildables()", StringComparison.Ordinal));
			Assert.That(pick, Does.Contain("crawlLinkSeen.Clear();").And.Contain("crawlLinkSeen.Add(item)")
				.And.Contain("int? ticks = null;").And.Contain("ticks ??= queue.GetBuildTime(item, bi)"));
			var unit = Read("CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			var roll = unit.Substring(unit.IndexOf("Dictionary<string, int> RollHandOver(", StringComparison.Ordinal));
			roll = roll.Substring(0, roll.IndexOf("ActorInfo ChooseRandomUnitToBuild(", StringComparison.Ordinal));
			Assert.That(roll, Does.Contain("replacementMap.MappedPlans(table.Keys)").And.Contain("buildable.Clear();")
				.And.Contain("foreach (var item in queue.BuildableItems())").And.Contain("foreach (var planned in plans)"));
			Assert.That(pick + roll, Does.Not.Contain("BotRng").And.Not.Contain(".Next(").And.Not.Contain("RollDraw"));
			Assert.That(unit, Does.Contain("UnitPickArbiter.Decide(fractions, biases, counterPcts, RollParameters.FloorPct, boosts, coreLift, RollDraw)"));
		}
	}
}
