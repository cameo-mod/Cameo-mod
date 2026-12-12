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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// P1 coverage cache S1 (design 77ced8db, addendum 01 6d7a6559): the skip rule of the coverage input step, and the source pins of the F1 guard, the D2 early return and the DEV verify switch.
	[TestFixture]
	public sealed class CoverageInputEpochTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Between(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "missing: " + from);
			var end = text.IndexOf(to, start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "missing: " + to);
			return text.Substring(start, end - start);
		}

		[Test]
		public void SkipOnlyWhenBuiltAndEveryInputIsUnchanged()
		{
			Assert.That(CoverageInputEpoch.CanSkip(true, 4, 4, 17, 17, false), Is.True);
			Assert.That(CoverageInputEpoch.CanSkip(false, 4, 4, 17, 17, false), Is.False, "never built: the first visit is a full one");
			Assert.That(CoverageInputEpoch.CanSkip(true, 5, 4, 17, 17, false), Is.False, "an actor edge moved the epoch");
			Assert.That(CoverageInputEpoch.CanSkip(true, 4, 4, 18, 17, false), Is.False, "the poll moved");
			Assert.That(CoverageInputEpoch.CanSkip(true, 4, 4, 17, 17, true), Is.False, "a cached actor is dead, gone or flipped");
		}

		[Test]
		public void EveryInputChangeForcesTheFullPathAndTheFullPathRefreshesTheKeys()
		{
			// Truth table over (epoch moved, poll moved, anyGone): only the all-quiet row skips.
			for (var mask = 0; mask < 8; mask++)
			{
				var epochMoved = (mask & 1) != 0;
				var pollMoved = (mask & 2) != 0;
				var gone = (mask & 4) != 0;
				var expected = mask == 0;
				Assert.That(CoverageInputEpoch.CanSkip(true, epochMoved ? 9 : 8, 8, pollMoved ? 2 : 1, 1, gone), Is.EqualTo(expected), "mask " + mask);
			}

			// After a full visit stores the new keys, the same state skips again.
			Assert.That(CoverageInputEpoch.CanSkip(true, 9, 9, 2, 2, false), Is.True);
		}

		[Test]
		public void ARefDemandFlipInEitherDirectionMovesThePoll()
		{
			var off = CoverageInputEpoch.Fold(CoverageInputEpoch.Fold(0, true), false);
			var on = CoverageInputEpoch.Fold(CoverageInputEpoch.Fold(0, true), true);
			Assert.That(on, Is.Not.EqualTo(off));
			Assert.That(CoverageInputEpoch.CanSkip(true, 1, 1, on, off, false), Is.False, "off -> on takes the full path");
			Assert.That(CoverageInputEpoch.CanSkip(true, 1, 1, off, on, false), Is.False, "on -> off takes the full path");
			Assert.That(CoverageInputEpoch.CanSkip(true, 1, 1, on, on, false), Is.True);
		}

		[Test]
		public void TheFoldKeepsTheOrderAndTheLengthOfTheDockStates()
		{
			var a = CoverageInputEpoch.Fold(CoverageInputEpoch.Fold(0, true), false);
			var b = CoverageInputEpoch.Fold(CoverageInputEpoch.Fold(0, false), true);
			var c = CoverageInputEpoch.Fold(0, true);
			Assert.That(a, Is.Not.EqualTo(b), "a swap of two dock states is seen");
			Assert.That(a, Is.Not.EqualTo(c), "a dock more or less is seen");
			Assert.That(CoverageInputEpoch.Fold(0, false), Is.Not.EqualTo(0L), "an empty list and one disabled dock differ");
		}

		// The F1 rule as the planner states it: the model counts as built for a tick once CoverageTick ran, and a second call that tick builds nothing.
		sealed class ModelModel
		{
			public int Version;
			public int ModelTick = -1;
			public bool Built;
			public int Epoch;
			public int LastEpoch;
			public long Poll;
			public long LastPoll;
			public bool AnyGone;

			// EnsureAnchorModel's guard: a build bumps the version.
			public void EnsureAnchorModel(int tick)
			{
				if (ModelTick == tick)
					return;

				ModelTick = tick;
				Version++;
			}

			public void CoverageTick(int tick)
			{
				if (CoverageInputEpoch.CanSkip(Built, Epoch, LastEpoch, Poll, LastPoll, AnyGone))
				{
					ModelTick = tick;
					return;
				}

				EnsureAnchorModel(tick);
				Built = true;
				LastEpoch = Epoch;
				LastPoll = Poll;
			}
		}

		[Test]
		public void ASkippedVisitFollowedByTheReplanPathCallDoesNotBumpTheVersion()
		{
			var m = new ModelModel();
			m.CoverageTick(100);
			m.EnsureAnchorModel(100);
			Assert.That(m.Version, Is.EqualTo(1), "the first visit is full and the replan call is a no-op");

			m.CoverageTick(101);
			m.EnsureAnchorModel(101);
			m.EnsureAnchorModel(101);
			Assert.That(m.Version, Is.EqualTo(1), "a skipped visit: the replan and the claim update stay no-ops");

			m.Epoch++;
			m.CoverageTick(102);
			m.EnsureAnchorModel(102);
			Assert.That(m.Version, Is.EqualTo(2), "an actor edge: one full build, the later call is a no-op");

			m.AnyGone = true;
			m.CoverageTick(103);
			Assert.That(m.Version, Is.EqualTo(3), "a dead cached actor: full path");
		}

		[Test]
		public void ThePlannerSkipBranchKeepsTheModelBuiltForTheTickAndTheGuardIsUntouched()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			var skip = Between(planner, "if (CoverageInputEpoch.CanSkip(", "CoverageEvaluate();");
			Assert.That(skip, Does.Contain("anchorModelTick = world.WorldTick;"), "F1: the later same-visit EnsureAnchorModel calls stay no-ops");
			Assert.That(skip, Does.Not.Contain("EnsureAnchorModel("), "a skipped visit never builds the model");

			Assert.That(planner, Does.Contain("			if (anchorModelTick == world.WorldTick)\n				return;\n\n			anchorModelTick = world.WorldTick;\n			EnsureFieldModel();"),
				"EnsureAnchorModel's guard text is unchanged");
			Assert.That(planner, Does.Contain("public readonly bool CoverageInputEpoch = false;"), "F2 (Fable 214979fa): off in code, armed in ai.yaml");
			Assert.That(planner, Does.Contain("public readonly bool VerifyCoverageCache = false;"));
		}

		[Test]
		public void TheIdleEarlyReturnMovesTheCursorByExactlyTheAnchorCountAndPatchCellsIsKeyedOnItsInputs()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			var idle = Between(planner, "if (!verdictsReset && coveragePendingAnchors == 0", "var specs = HarvesterSpecs();");
			Assert.That(idle, Does.Contain("coverageFirstBudgetDeferred < 0"), "a deferred pair keeps the full walk (it may re-arm the budget)");
			Assert.That(idle, Does.Contain("coverageCursor += anchors.Count;"));
			Assert.That(idle, Does.Contain("coverageSweepScanned += anchors.Count;"));

			Assert.That(planner, Does.Contain("&& cached.Anchor == anchor && cached.FieldId == fieldId && ReferenceEquals(cached.Cells, cells))"));
			var reopen = Between(planner, "coverageVersion++;", "evaluatedSites.Clear();");
			Assert.That(reopen, Does.Not.Contain("patchCellsCache.Clear();"), "a blocker-only change keeps the ordered patch cells");
			Assert.That(reopen, Does.Contain("patchProbeProgress.Clear();"));
		}

		[Test]
		public void TheVerifyBlockIsDevOnlyAndNeverBuildsTheModel()
		{
			var cache = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CoverageCache.cs");
			var verify = Between(cache, "[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid CovDevVerify()", "// end CovDevVerify");
			Assert.That(verify, Does.Contain("#if CAMEO_DEV_LOGGING"));
			Assert.That(verify, Does.Contain("COVERAGE-CACHE MISMATCH"));
			Assert.That(verify, Does.Not.Contain("EnsureAnchorModel("));
			Assert.That(verify, Does.Not.Contain("CoverageTick("));

			var gather = Between(cache, "CovDevInputs CovDevGather()", "// The first difference");
			Assert.That(gather, Does.Not.Contain("EnsureAnchorModel("));
			Assert.That(cache, Does.Contain("world.ActorAdded += CovActorAdded;"));
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpandFix.cs"), Does.Contain("UnhookCoverageEpoch();"), "the hook is removed in Disposing");
		}

		[Test]
		public void TheSpreaderTestAllowsSeveralSeedTraitsOnOneActor()
		{
			// B1 (Fable 214979fa): starwars.yaml gives one actor SeedsResource@C, @N and @M; TraitOrDefault throws on an actor with several traits of the asked type,
			// and the add/remove hooks run for every actor of every owner. The test must allow several traits; it is cached per ActorInfo.
			var cache = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CoverageCache.cs");
			Assert.That(cache, Does.Not.Contain("TraitOrDefault<ISeedableResource>"), "the single-trait query throws on several seed traits");
			Assert.That(cache, Does.Not.Contain(".Trait<ISeedableResource>("), "the single-trait query throws on several seed traits");

			var affects = Between(cache, "bool CovAffectsInputs(Actor a) =>", "bool CovIsSpreader(Actor a)");
			Assert.That(affects, Does.Contain("|| CovIsSpreader(a);"));

			var spreader = Between(cache, "bool CovIsSpreader(Actor a)", "/// <summary>");
			Assert.That(spreader, Does.Contain("covSpreaderInfo.TryGetValue(a.Info, out var spreads)"), "one answer per ActorInfo: the hooks allocate nothing after the first actor of a type");
			Assert.That(spreader, Does.Contain("spreads = a.TraitsImplementing<ISeedableResource>().Any();"), "several traits allowed");
			Assert.That(spreader, Does.Contain("covSpreaderInfo[a.Info] = spreads;"));
			Assert.That(cache, Does.Contain("readonly Dictionary<ActorInfo, bool> covSpreaderInfo = new();"));
		}

		[Test]
		public void TheSwitchIsArmedInAiYamlOnceWithItsRow()
		{
			// F2 (Fable 214979fa): off in code, one armed line in the planner block, and the increment switch row (precedent perf_exp_load_models).
			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, @"\n\t\tCoverageInputEpoch: true\n").Count, Is.EqualTo(1), "one armed line");
			var block = Between(ai, "\n\tExpansionPlannerBotModule:\n", "\n\t\tCoverageInputEpoch: true\n");
			Assert.That(Regex.IsMatch(block.Substring(1), @"\n\t[A-Za-z]"), Is.False, "the armed line sits inside the planner block");

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  p1_coverage_cache: neutral  #"), "decision-identical perf switch: neutral, like perf_exp_load_models");
			Assert.That(Regex.IsMatch(switches, @"\n  p1_coverage_cache: +# P1 COVERAGE CACHE S1\. No prerequisite\.[^\n]*\n    ExpansionPlannerBotModule:\n      CoverageInputEpoch: true\n"), Is.True, "the switch row");
		}
	}
}
