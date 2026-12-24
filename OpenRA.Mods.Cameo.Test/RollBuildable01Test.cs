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
using OpenRA.Mods.CA.Traits;
using OpenRA.Support;

namespace OpenRA.Mods.Cameo.Test
{
	// ROLL-BUILDABLE-01 (SPIKE_FIX_DESIGN_01 9874d2a0; row roll_buildable_01). The S5 and S10 rolls leave the listed types this queue cannot build out before the draw. The
	// rolls and the walk are tested directly against the old path, the world wiring and the arm by pins.
	[TestFixture]
	public sealed class RollBuildable01Test
	{
		const string Modules = "mods/CA/Traits/BotModules/";
		const string Logic = Modules + "BotModuleLogic/";
		const int Rolls = 20000;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static readonly string[] Own = ["own_a", "own_b", "own_c"];

		// 40 listed types, 3 of them buildable here, spread over the key order.
		static KeyValuePair<string, int>[] Listed()
		{
			var list = Enumerable.Range(0, 37).Select(i => new KeyValuePair<string, int>((i % 2 == 0 ? "a" : "z") + i.ToString("D2"), 1 + i % 7)).ToList();
			list.Add(new KeyValuePair<string, int>("own_a", 1));
			list.Add(new KeyValuePair<string, int>("own_b", 3));
			list.Add(new KeyValuePair<string, int>("own_c", 6));
			return list.ToArray();
		}

		static BaseBuildSnapshot Snap(bool on, bool defenceQueue = true, bool firstCopies = false) => new()
		{
			Bank = 5000,
			DefenceQueue = defenceQueue,
			QueueSplit = true,
			Owned = new Dictionary<string, int>(),
			InFlight = new Dictionary<string, int>(),
			BuildingCount = 10,
			Fractions = Listed(),
			CoreOnceListedOnly = true,
			DefenceFirstCopies = firstCopies,
			DefenceQueueFirstCopyKind = firstCopies ? (Func<string, bool>)(name => name != "own_b") : null,
			RollBuildable = on ? new HashSet<string>(Own, StringComparer.Ordinal) : null,
		};

		static List<string> Names(BaseBuildSnapshot s, BaseBuildStage stage, MersenneTwister rng) =>
			BaseBuildPlanCA.StageCandidates(stage, s, rng).Select(c => c.Name).ToList();

		sealed class FakeFeasibility : IBaseBuildFeasibility
		{
			public readonly HashSet<string> Buildable = new(Own, StringComparer.Ordinal);
			public readonly HashSet<string> Infeasible = new(StringComparer.Ordinal);
			public readonly List<string> Tested = new();

			public bool StageAdmits(BaseBuildCandidate candidate) => Buildable.Contains(candidate.Name);

			public bool Feasible(BaseBuildCandidate candidate, out string admitted)
			{
				Tested.Add(candidate.Name);
				admitted = Infeasible.Contains(candidate.Name) ? null : candidate.Name;
				return admitted != null;
			}

			public bool TryClaim(BaseBuildCandidate candidate, string admitted) => true;
		}

		[Test]
		public void OnOffersOnlyWhatTheQueueCanBuild()
		{
			for (var seed = 1; seed <= 20; seed++)
			{
				Assert.That(Names(Snap(true), BaseBuildStage.S10Fractions, new MersenneTwister(seed)), Is.EquivalentTo(Own));
				Assert.That(Names(Snap(true, defenceQueue: false), BaseBuildStage.S10Fractions, new MersenneTwister(seed)), Is.EquivalentTo(Own));
				Assert.That(Names(Snap(true, defenceQueue: false), BaseBuildStage.S5CoreOnce, new MersenneTwister(seed)), Is.EquivalentTo(Own),
					"S5 of the building queue: every buildable first copy, no kind test");
				Assert.That(Names(Snap(true, firstCopies: true), BaseBuildStage.S5CoreOnce, new MersenneTwister(seed)), Is.EquivalentTo(new[] { "own_a", "own_c" }),
					"S5 of the defence queue: buildable and of the first-copy kind");
			}
		}

		[Test]
		public void OffOffersEveryListedType()
		{
			var all = Listed().Select(kv => kv.Key).ToArray();
			Assert.That(Names(Snap(false), BaseBuildStage.S10Fractions, new MersenneTwister(3)), Is.EquivalentTo(all));
			Assert.That(Names(Snap(false, defenceQueue: false), BaseBuildStage.S5CoreOnce, new MersenneTwister(3)), Is.EquivalentTo(all));
			Assert.That(new BaseBuildSnapshot().RollBuildable, Is.Null, "the default is the old path");
		}

		[Test]
		public void TheOrderDoesNotDependOnTheInputOrder()
		{
			foreach (var stage in new[] { BaseBuildStage.S5CoreOnce, BaseBuildStage.S10Fractions })
			{
				var a = Snap(true, defenceQueue: false);
				var b = Snap(true, defenceQueue: false);
				b.Fractions = Enumerable.Reverse(Listed()).ToArray();
				b.RollBuildable = new HashSet<string>(Enumerable.Reverse(Own), StringComparer.Ordinal);
				for (var seed = 1; seed <= 20; seed++)
					Assert.That(Names(b, stage, new MersenneTwister(seed)), Is.EqualTo(Names(a, stage, new MersenneTwister(seed))),
						"keys are sorted before the draw, so every client draws the same");
			}
		}

		// The share of rolls in which each buildable type comes first among the buildable ones, against its exact odds: weight / sum of the buildable weights.
		static void AssertOdds(Func<bool, BaseBuildSnapshot> snap, BaseBuildStage stage, Dictionary<string, double> odds)
		{
			foreach (var on in new[] { false, true })
			{
				var s = snap(on);
				var rng = new MersenneTwister(4711);
				var first = odds.Keys.ToDictionary(k => k, _ => 0, StringComparer.Ordinal);
				for (var i = 0; i < Rolls; i++)
					first[BaseBuildPlanCA.StageCandidates(stage, s, rng).First(c => odds.ContainsKey(c.Name)).Name]++;

				foreach (var kv in odds)
					Assert.That((double)first[kv.Key] / Rolls, Is.EqualTo(kv.Value).Within(0.02), (on ? "on: " : "off: ") + kv.Key);
			}
		}

		[Test]
		public void TheUniformRollKeepsTheOdds()
		{
			var odds = new Dictionary<string, double> { ["own_a"] = 1 / 3d, ["own_b"] = 1 / 3d, ["own_c"] = 1 / 3d };
			AssertOdds(on => Snap(on), BaseBuildStage.S10Fractions, odds);
			AssertOdds(on => Snap(on, defenceQueue: false), BaseBuildStage.S5CoreOnce, odds);
		}

		[Test]
		public void TheBiasedRollKeepsTheOdds()
		{
			BaseBuildSnapshot Biased(bool on)
			{
				var s = Snap(on);
				s.BiasMilli = name => name == "own_a" ? 3000 : name == "own_b" ? 2000 : 1000;
				return s;
			}

			AssertOdds(Biased, BaseBuildStage.S10Fractions, new Dictionary<string, double> { ["own_a"] = 3 / 6d, ["own_b"] = 2 / 6d, ["own_c"] = 1 / 6d });
		}

		[Test]
		public void TheFirstCopyRollKeepsTheOddsOfItsCombinedWeights()
		{
			BaseBuildSnapshot Weighted(bool on, bool defenceQueue)
			{
				var s = Snap(on, defenceQueue, firstCopies: defenceQueue);
				s.FractionMilli = name => name == "own_a" ? 2000 : 1000;
				return s;
			}

			// own_a: 1 x 2000, own_b: 3 x 1000 (no first-copy kind on the defence queue), own_c: 6 x 1000.
			AssertOdds(on => Weighted(on, true), BaseBuildStage.S5CoreOnce, new Dictionary<string, double> { ["own_a"] = 2 / 8d, ["own_c"] = 6 / 8d });
			AssertOdds(on => Weighted(on, false), BaseBuildStage.S5CoreOnce, new Dictionary<string, double> { ["own_a"] = 2 / 11d, ["own_b"] = 3 / 11d, ["own_c"] = 6 / 11d });
		}

		[Test]
		public void TheWalkRunsTheSameTestsAndPicksAsOften()
		{
			for (var seed = 1; seed <= 50; seed++)
			{
				foreach (var defenceQueue in new[] { true, false })
				{
					foreach (var blocked in new[] { Array.Empty<string>(), new[] { "own_a" }, Own })
					{
						var off = new FakeFeasibility();
						var on = new FakeFeasibility();
						off.Infeasible.UnionWith(blocked);
						on.Infeasible.UnionWith(blocked);
						var before = BaseBuildPlanCA.Plan(Snap(false, defenceQueue), off, new MersenneTwister(seed));
						var after = BaseBuildPlanCA.Plan(Snap(true, defenceQueue), on, new MersenneTwister(seed));

						Assert.That(after.IsNone, Is.EqualTo(before.IsNone), "a visit starts a building exactly when it did before");
						Assert.That(after.Stage, Is.EqualTo(before.Stage));
						Assert.That(after.IsNone, Is.EqualTo(blocked.Length == Own.Length));
						Assert.That(off.Tested, Is.SubsetOf(Own), "an unbuildable type never cost a test");
						if (blocked.Length == Own.Length)
							Assert.That(on.Tested, Is.EquivalentTo(off.Tested), "all three are tested either way");
					}
				}
			}
		}

		[Test]
		public void TheEightTestLimitStopsTheSameVisits()
		{
			var many = Listed().Take(10).Select(kv => kv.Key).ToArray();
			for (var seed = 1; seed <= 20; seed++)
			{
				foreach (var on in new[] { false, true })
				{
					var f = new FakeFeasibility();
					f.Buildable.UnionWith(many);
					f.Infeasible.UnionWith(f.Buildable);
					var s = Snap(on, defenceQueue: false);
					if (on)
						s.RollBuildable.UnionWith(many);

					var pick = BaseBuildPlanCA.Plan(s, f, new MersenneTwister(seed));
					Assert.That(pick.IsNone, Is.True);
					Assert.That(pick.Tests, Is.EqualTo(BaseBuildPlanCA.MaxFeasibilityTests), "13 buildable types that all fail: the visit ends at the limit either way");
				}
			}
		}

		[Test]
		public void TheDecisionLogGetsOneCountPerRollInsteadOfARowPerType()
		{
			var stages = new Dictionary<bool, BaseBuildStage[]>
			{
				[true] = [BaseBuildStage.S10Fractions],
				[false] = [BaseBuildStage.S5CoreOnce, BaseBuildStage.S10Fractions],
			};

			foreach (var defenceQueue in new[] { true, false })
			{
				var f = new FakeFeasibility();
				f.Infeasible.UnionWith(Own);
				var before = new List<BuildingRefusal>();
				BaseBuildPlanCA.Plan(Snap(false, defenceQueue), f, new MersenneTwister(5), before);
				foreach (var stage in stages[defenceQueue])
					Assert.That(before.Count(r => r.Stage == stage && r.Reason == BuildingReason.StageCap), Is.EqualTo(37));

				Assert.That(before.Any(r => r.Reason == BuildingReason.NotBuildable), Is.False);

				var after = new List<BuildingRefusal>();
				var r0 = new MersenneTwister(5);
				var r1 = new MersenneTwister(5);
				BaseBuildPlanCA.Plan(Snap(true, defenceQueue), f, r1, after);
				BaseBuildPlanCA.Plan(Snap(true, defenceQueue), f, r0, null);
				Assert.That(after.Where(r => r.Reason == BuildingReason.NotBuildable), Is.EqualTo(stages[defenceQueue].Select(stage =>
					new BuildingRefusal("37", stage, BuildingReason.NotBuildable, stage == BaseBuildStage.S5CoreOnce ? BuildingRule.FirstCopyListed : BuildingRule.Fractions))));
				Assert.That(after.Any(r => r.Reason == BuildingReason.StageCap), Is.False);
				Assert.That(r1.Next(), Is.EqualTo(r0.Next()), "recording draws nothing");
			}
		}

		[Test]
		public void TheTierRowStillGetsTheNamesTheFirstCopyRollLeavesOut()
		{
			var s = Snap(true, defenceQueue: false);
			Assert.That(BaseBuildPlanCA.LeftOutOfFirstCopies(s, "a00", 1), Is.False, "this walk did not reach S5");
			s.CoreOnceWalked = true;
			Assert.That(BaseBuildPlanCA.LeftOutOfFirstCopies(s, "a00", 1), Is.True);
			Assert.That(BaseBuildPlanCA.LeftOutOfFirstCopies(s, "own_a", 1), Is.False, "a buildable type still goes through StageAdmits");
			Assert.That(BaseBuildPlanCA.LeftOutOfFirstCopies(s, "a00", 0), Is.False, "S5 never offered a type of weight 0");
			s.Owned = new Dictionary<string, int> { ["a00"] = 1 };
			Assert.That(BaseBuildPlanCA.LeftOutOfFirstCopies(s, "a00", 1), Is.False, "no first copy");

			var defence = Snap(true, firstCopies: true);
			defence.CoreOnceWalked = true;
			Assert.That(BaseBuildPlanCA.LeftOutOfFirstCopies(defence, "a00", 1), Is.True);
			defence.DefenceQueueFirstCopyKind = name => name != "a00";
			Assert.That(BaseBuildPlanCA.LeftOutOfFirstCopies(defence, "a00", 1), Is.False, "not of the first-copy kind");

			var off = Snap(false, defenceQueue: false);
			off.CoreOnceWalked = true;
			Assert.That(BaseBuildPlanCA.LeftOutOfFirstCopies(off, "a00", 1), Is.False, "row off: StageAdmits writes the row itself");
		}

		[Test]
		public void TheWiring()
		{
			var pipeline = Source(Logic + "BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(pipeline, Does.Contain("snapshot.RollBuildable = qm.RollBuildableOn ? buildableNames : null;"), "the set StageAdmits tests, no second one");
			Assert.That(pipeline, Does.Contain("RollObserved(queue, snapshot, pick); // ROLL-BUILDABLE-01, DEV only"));
			var part = Source(Logic + "BaseBuilderQueueManagerCA.RollBuildable01.cs");
			Assert.That(part, Does.Contain("bool RollBuildableOn => baseBuilder.RollBuildableArmed && !ablateRollBuildable.Off(player, AblationIds.RollBuildable01);"));
			Assert.That(part, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid RollObserved(ProductionQueue queue, BaseBuildSnapshot s, BaseBuildPick pick)"));
			Assert.That(part, Does.Contain("baseBuilder.BuildableFilterRow(queue, false, name);"));
			Assert.That(Source(Logic + "BaseBuildPlanCA.cs"), Does.Contain("NoteCoreOnce(snapshot, stage);"));
			Assert.That(Source(Modules + "BaseBuilderBotModuleCA.cs"),
				Does.Contain("public bool RollBuildableArmed => Info.RollBuildable && switchesActive;"), "the Classic bot keeps the old path");
			Assert.That(AblationIds.RollBuildable01, Is.EqualTo("roll_buildable_01"));
			Assert.That(new BaseBuilderBotModuleCAInfo().RollBuildable, Is.False, "code default off");

			var ai = Source("packaging/ai.yaml");
			const string ArmLine = "\t\tRollBuildable: true\n";
			var arm = ai.IndexOf(ArmLine, StringComparison.Ordinal);
			Assert.That(arm, Is.GreaterThan(ai.IndexOf("BaseBuilderBotModuleCA@generic:", StringComparison.Ordinal)));
			Assert.That(ai.IndexOf(ArmLine, arm + ArmLine.Length, StringComparison.Ordinal), Is.EqualTo(-1), "armed once");
		}
	}
}
