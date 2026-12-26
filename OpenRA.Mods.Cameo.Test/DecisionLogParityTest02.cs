#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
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
	// T24 H2: logging on never changes a decision (part A, runtime), and a DEV-logging block never orders, claims,
	// draws or releases (part B, text scan). Part C (Release and DEV both compile) is the gate's job, not a test.
	// The H1 harness and the first real decision cores come later; this slice proves the mechanism on a toy core.
	[TestFixture]
	public sealed class DecisionLogParityTest02
	{
		// GATE-FIX e738fb65 successor: source shape changed in reviewed commit b3c0b733 / 01c50095; pinned original remains unedited.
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
			// BUILD2-PROOF-ROWS-01: the declaration of the record-only observer method BuildingOrder (empty default body, returns nothing). It logs a start; it issues no order.
			["OpenRA.Mods.CA/Traits/BotModules/IBotBuildingPickObserver.cs"] = 1,
			["OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs"] = 1, // the one call of that observer, after the start was decided
			// M8-SPEND-OWNER-S1 (build 5 row 81): SpendShadow.IncludeOrderedQueues, one call in the base builder's DEV queue walk and its declaration. The whole SpendShadow class is DEV only.
			// The method adds the queues the shadow saw an order for to the DEV sampling list and drops expired entries of its own tables. It issues, claims and draws nothing.
			["OpenRA.Mods.CA/Traits/BotModules/BaseBuilderBotModuleCA.cs"] = 1,
			["OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/SpendShadow.cs"] = 1,
			// M9.03 G1: ScoutCooloffCredit.Assign (one call and its declaration) opens a DEV learning episode for a region. The scout order below it is the same in both builds.
			["OpenRA.Mods.Cameo/Traits/BotModules/ScoutBotModule.cs"] = 1,
			["OpenRA.Mods.Cameo/Traits/BotModules/ScoutBotModule.Cooloff.cs"] = 1,
			["OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.LatePush.cs"] = 7,
			["OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.GatherHoldSnapshot01.cs"] = 2, // Two pure reads: orderability and lease ownership.
			["OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.TeamLead.cs"] = 1,
			["OpenRA.Mods.Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs"] = 1,
			["OpenRA.Mods.Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs"] = 1,
			// REF-FIRST-SERVICE-01: FlushClaimExcluded only picks the reason of the DEV zone row; it reads the finished flush verdict.
			["OpenRA.Mods.Cameo/Traits/BotModules/ExpansionPlannerBotModule.RefFirstService01.cs"] = 1,
			// G-REF-2 F2 (the follow's claim detail; the whole file is DEV only): FollowClaimDetail (declaration + one call), AnchorBlockedForClaims x2 and
			// CrawlRefineryFollow.ClaimDetailOf. All are reads. The planner's per-tick caches they touch (FieldGateBlocks, DemandVerdict) were already
			// filled by UpdateAnchorClaim earlier in the same Replan, so a DEV read refreshes nothing the release path would not have.
			["OpenRA.Mods.Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlRefineryFollow.cs"] = 5,
			// ENGINEER-SEARCH-COST-01: `new SafeRouteCA.Request(...)`, the input record of a route search, in the DEV check of the skipped search. It orders, claims and draws nothing. The search runs
			// on a SafeRouteCA of its own, so no slot or memo of the module is used, and it reads the cells the real search of the same tick has already priced (else it reports MISMATCH).
			["OpenRA.Mods.Cameo/Traits/BotModules/EngineerBotModule.SearchCost01.cs"] = 1,
			["OpenRA.Mods.Cameo/Traits/ModularBot.cs"] = 3, // P4 order_src, log-only; M2-e shadow: TransportOrderAdmission.OrderIssuer, a pure name lookup for the DEV refusal counters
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

					var source = File.ReadAllText(file);
					var hits = DevBlockScan.ForbiddenCalls(source).ToList();
					var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
					if (relative == "OpenRA.Mods.CA/Traits/BotModules/SquadOrderDoor.cs")
					{
						// Exact, reviewed parity exemption: only SquadOrderDoor.Issue may issue in its DEV tally branch, and Release must issue the same order.
						const string issueSignature = "public static void Issue(IBot bot, Order order,";
						var issueStart = source.IndexOf(issueSignature, StringComparison.Ordinal);
						var issueEnd = issueStart < 0 ? -1 : source.IndexOf("\n\t\t}", issueStart, StringComparison.Ordinal);
						var elseStart = issueEnd < 0 ? -1 : source.IndexOf("#else", issueEnd, StringComparison.Ordinal);
						var endifStart = elseStart < 0 ? -1 : source.IndexOf("#endif", elseStart, StringComparison.Ordinal);
						Assert.That(issueStart, Is.GreaterThanOrEqualTo(0), "named DEV parity exemption method exists");
						Assert.That(issueEnd, Is.GreaterThan(issueStart), "the exemption is limited to the Issue method body");
						Assert.That(elseStart, Is.GreaterThan(issueEnd), "the matching Release implementation is present");
						Assert.That(endifStart, Is.GreaterThan(elseStart));

						var issueMethod = "#if CAMEO_DEV_LOGGING\n" + source.Substring(issueStart, issueEnd - issueStart) + "\n#endif";
						var issueHits = DevBlockScan.ForbiddenCalls(issueMethod);
						Assert.That(issueHits, Has.Count.EqualTo(1), "the DEV exemption contains exactly one forbidden call");
						Assert.That(issueHits[0].Name, Is.EqualTo("QueueOrder"), "only the named Issue method's same-order call is exempt");
						Assert.That(source.Substring(issueStart, issueEnd - issueStart), Does.Contain("bot.QueueOrder(order);"));
						var releaseIssue = source.Substring(elseStart, endifStart - elseStart);
						Assert.That(releaseIssue, Does.Contain("public static void Issue(IBot bot, Order order) => bot.QueueOrder(order);"),
							"Release issues the same order as the DEV branch");

						var devCall = source.IndexOf("bot.QueueOrder(order);", issueStart, StringComparison.Ordinal);
						Assert.That(devCall, Is.GreaterThanOrEqualTo(issueStart));
						Assert.That(devCall, Is.LessThan(issueEnd));
						var devCallLine = source.Take(devCall).Count(c => c == '\n') + 1;
						hits.RemoveAll(hit => hit.Line == devCallLine && hit.Name == "QueueOrder");
					}

					if (hits.Count > 0)
						actual[relative] = hits.Count;
				}

			foreach (var (file, count) in actual)
				Assert.That(count, Is.LessThanOrEqualTo(ReviewedBaseline.GetValueOrDefault(file)),
					$"{file}: a DEV-logging block now calls a method that may order, claim, release, grant, lease, request or draw. Review it before it joins the baseline.");
		}
	}
}
