#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// T24 H2: logging on never changes a decision (part A, runtime), and a DEV-logging block never orders, claims,
	// draws or releases (part B, text scan). Part C (Release and DEV both compile) is the gate's job, not a test.
	// The H1 harness and the first real decision cores come later; this slice proves the mechanism on a toy core.
	[TestFixture]
	public sealed class DecisionLogParityTest
	{
		// The only sink a decision core gets is IBotDecisionSink, which has no read side. The test reads Lines, not the core.
		sealed class RecordingSink : IBotDecisionSink
		{
			public readonly List<string> Lines = [];

			public bool Enabled => true;
			public void Register(IBotDecisionSource source) { }
			public void Commit(BotDecisionLine line) => Lines.Add(line.Build());
		}

		// The toy decision core: a pure function of its seed. It writes a log line only when the sink is enabled, as callers do.
		static string ToyCore(IBotDecisionSink sink, int seed)
		{
			var score = seed * 31 % 97;
			if (sink.Enabled)
				sink.Commit(BotDecisionLine.Begin("decision", seed).Int("score", score));

			return seed + ":" + score + "\n";
		}

		static readonly int[] Seeds = [1, 2, 3, 4, 5];

		static string RunToy(IBotDecisionSink sink) => string.Concat(Seeds.Select(seed => ToyCore(sink, seed)));

		static string Golden(string file, [System.Runtime.CompilerServices.CallerFilePath] string testPath = "") =>
			File.ReadAllText(Path.Combine(Path.GetDirectoryName(testPath), "Golden", file)).Replace("\r\n", "\n");

		static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string testPath = "") =>
			Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testPath), ".."));

		[Test]
		public void LoggingOnGivesTheSameOutputAsLoggingOff()
		{
			var recording = new RecordingSink();

			Assert.That(RunToy(recording), Is.EqualTo(RunToy(NullBotDecisionSink.Instance)));
			Assert.That(recording.Lines, Has.Count.EqualTo(Seeds.Length), "the recording sink really was written");
		}

		[Test]
		public void ToyCoreOutputMatchesTheStoredGolden()
		{
			Assert.That(RunToy(NullBotDecisionSink.Instance), Is.EqualTo(Golden("decision_parity_toy.golden.txt")));
		}

		[Test]
		public void ScanFlagsAnOrderInsideADevBlock()
		{
			const string Toy = "#if CAMEO_DEV_LOGGING\n\t\t\tw.IssueOrder(x);\n#endif\n";

			var hits = DevBlockScan.ForbiddenCalls(Toy);

			Assert.That(hits, Has.Count.EqualTo(1));
			Assert.That(hits[0].Name, Is.EqualTo("IssueOrder"));
		}

		[Test]
		public void ScanAllowsLoggingCallsWhoseNamesContainAForbiddenWord()
		{
			const string Toy = "#if CAMEO_DEV_LOGGING\nRaidLogRelease(run, lost, now);\nLog.Write(\"debug\", text);\n#endif\n";

			Assert.That(DevBlockScan.ForbiddenCalls(Toy), Is.Empty);
		}

		[Test]
		public void ScanOnlyLooksInsideTheBlockAndStopsAtElse()
		{
			const string Outside = "IssueOrder(x);\n#if CAMEO_DEV_LOGGING\nLog.Write(\"debug\", text);\n#else\nRandom.Next();\n#endif\n";

			Assert.That(DevBlockScan.ForbiddenCalls(Outside), Is.Empty, "release code outside the block and the #else branch are not scanned");
		}

		[Test]
		public void ScanKeepsScanningAfterANestedIfEndsInsideTheBlock()
		{
			const string Toy = "#if CAMEO_DEV_LOGGING\n#if FOO\nLog.Write(\"a\");\n#endif\nIssueOrder(1);\n#endif\n";

			Assert.That(DevBlockScan.ForbiddenCalls(Toy).Count, Is.EqualTo(1));
		}

		[Test]
		public void ScanIgnoresCommentedCalls()
		{
			const string Toy = "#if CAMEO_DEV_LOGGING\n// QueueOrder(x);\n#endif\n";

			Assert.That(DevBlockScan.ForbiddenCalls(Toy), Is.Empty);
		}

		// Known hits at the reviewed master base. Each is a log writer, a DEV-only read, or a call the same in both branches.
		// Two need a purity read before the next slice: SelectProtectionRequest (SquadManagerBotModuleCA.LatePush.cs:102) and
		// TeamLeadOpenOrder (SquadManagerBotModuleCA.LatePush.cs:250, SquadManagerBotModuleCA.TeamLead.cs:510). Counts may only go down.
		static readonly Dictionary<string, int> ReviewedBaseline = new()
		{
			["OpenRA.Mods.CA/Traits/BotModules/CameoLogHub.cs"] = 1,
			["OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.LatePush.cs"] = 7,
			["OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.GatherHoldSnapshot01.cs"] = 2, // Two pure reads: orderability and lease ownership.
			["OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.TeamLead.cs"] = 1,
			["OpenRA.Mods.Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs"] = 1,
			["OpenRA.Mods.Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs"] = 1,
			// G-REF-2 F2 (the follow's claim detail; the whole file is DEV only): FollowClaimDetail (declaration + one call), AnchorBlockedForClaims x2 and
			// CrawlRefineryFollow.ClaimDetailOf. All are reads. The planner's per-tick caches they touch (FieldGateBlocks, DemandVerdict) were already
			// filled by UpdateAnchorClaim earlier in the same Replan, so a DEV read refreshes nothing the release path would not have.
			["OpenRA.Mods.Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlRefineryFollow.cs"] = 5,
			["OpenRA.Mods.Cameo/Traits/ModularBot.cs"] = 2, // P4 order_src, log-only
			["OpenRA.Mods.Cameo/Traits/ModularBot.OrderSource.cs"] = 3, // P4 order_src, log-only
		};

		[Test]
		public void BotModuleDevBlocksDoNotGrowTheirForbiddenCalls()
		{
			var root = RepoRoot();
			var actual = new Dictionary<string, int>();
			foreach (var dir in new[] { "OpenRA.Mods.CA", "OpenRA.Mods.Cameo" })
				foreach (var file in Directory.EnumerateFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
				{
					var parts = file.Split(Path.DirectorySeparatorChar);
					if (parts.Contains("obj") || parts.Contains("bin"))
						continue;

					var hits = DevBlockScan.ForbiddenCalls(File.ReadAllText(file)).Count;
					if (hits > 0)
						actual[Path.GetRelativePath(root, file).Replace('\\', '/')] = hits;
				}

			foreach (var (file, count) in actual)
				Assert.That(count, Is.LessThanOrEqualTo(ReviewedBaseline.GetValueOrDefault(file)),
					$"{file}: a DEV-logging block now calls a method that may order, claim, release, grant, lease, request or draw. Review it before it joins the baseline.");
		}
	}
}
