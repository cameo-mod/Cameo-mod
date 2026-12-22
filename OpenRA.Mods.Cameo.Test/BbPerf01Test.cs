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
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// BB-PERF-01 (PT1218 finding 5): the BaseBuilder phase line is DEV only, record only, marked in code order, and bounded. The marks add no behaviour.
	[TestFixture]
	public sealed class BbPerf01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Module = "mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs";
		const string Manager = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs";
		const string Perf = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderBotModuleCA.BbPerf01.cs";

		[Test]
		public void EveryHelperIsConditionalAndAReleaseBuildKeepsNothing()
		{
			var perf = Source(Perf);
			Assert.That(Regex.Matches(perf, Regex.Escape("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]")).Count, Is.EqualTo(5), "begin, mark, visit, econ mark, end");
			Assert.That(perf, Does.Not.Contain("Random"), "no draw");
			Assert.That(perf, Does.Not.Contain("static int").And.Not.Contain("static long"), "no static counter");

			// The fields and the clock sit inside the DEV block: a release object holds none.
			var dev = perf.IndexOf("#if CAMEO_DEV_LOGGING\n\t\tconst double BbPerfCallMs", StringComparison.Ordinal);
			var firstEndif = perf.IndexOf("#endif", dev, StringComparison.Ordinal);
			Assert.That(dev, Is.GreaterThan(0));
			Assert.That(perf.IndexOf("readonly long[] bbPerfMarks", StringComparison.Ordinal), Is.InRange(dev, firstEndif));
			Assert.That(perf.IndexOf("Stopwatch.GetTimestamp", StringComparison.Ordinal), Is.GreaterThan(firstEndif), "the clock is read only inside the DEV blocks of the helpers");
			Assert.That(Regex.Matches(perf, "#if CAMEO_DEV_LOGGING").Count, Is.EqualTo(Regex.Matches(perf, "#endif").Count), "every DEV block is closed");
		}

		[Test]
		public void TheLineIsBoundedSkipsTheFirstTicksAndUsesWholeMicroseconds()
		{
			var perf = Source(Perf);
			Assert.That(perf, Does.Contain("const double BbPerfCallMs = 5.0;"));
			Assert.That(perf, Does.Contain("const int BbPerfLineCap = 400;"));
			Assert.That(perf, Does.Contain("if (totalUs < (long)(BbPerfCallMs * 1000) || world.WorldTick <= 10 || bbPerfLines >= BbPerfLineCap)\n\t\t\t\treturn;"), "5 ms or more, never in the first 10 ticks, at most 400 lines");
			Assert.That(perf, Does.Contain("Log.Write(\"debug\", $\"BB-PERF-01 player={player.ClientIndex} tick={world.WorldTick} total_us={totalUs} visits={bbPerfVisits} gc0="));
			Assert.That(perf, Does.Not.Contain("ToString(\"F"), "no decimal formatting");
			Assert.That(perf, Does.Contain("{ \"pre\", \"head\", \"power\", \"econ\", \"mgrpre\", \"mgrhead\", \"mgrqueues\", \"mgrtail\" };\n\t\treadonly long[] bbPerfMarks = new long[8];"), "one name per index");
		}

		[Test]
		public void TheMarksSitInCodeOrderAndTheGuardWrapsTheUnchangedBody()
		{
			var bb = Source(Module);
			Assert.That(bb, Does.Contain("public partial class BaseBuilderBotModuleCA : ConditionalTrait<BaseBuilderBotModuleCAInfo>"));
			Assert.That(bb, Does.Contain("void IBotTick.BotTick(IBot bot)\n\t\t{\n\t\t\tSampleSpendIncome();\n\t\t\tBbPerfBegin();"), "the spend meter line stays first");
			Assert.That(bb, Does.Contain("\t\t\tBbPerfMark(BbPerfPre);\n\t\t\tBotTickBody(bot);\n\t\t\tBbPerfEnd();\n\t\t}"));

			var head = bb.IndexOf("BbPerfMark(BbPerfHead);\n\t\t\tBuildingsBeingProduced.Clear();", StringComparison.Ordinal);
			var power = bb.IndexOf("BbPerfMark(BbPerfPower);\n\t\t\tif (ExpansionPrebuildEnabled)", StringComparison.Ordinal);
			var econ = bb.IndexOf("BbPerfMark(BbPerfEcon);\n\t\t\tbuilders[currentBuilderIndex].Tick(bot);", StringComparison.Ordinal);
			Assert.That(head, Is.GreaterThan(0));
			Assert.That(power, Is.GreaterThan(head));
			Assert.That(econ, Is.GreaterThan(power));
			Assert.That(Regex.Matches(bb, "builders\\[currentBuilderIndex\\]\\.Tick\\(bot\\);").Count, Is.EqualTo(1));

			var mgr = Source(Manager);
			var pre = mgr.IndexOf("baseBuilder.BbPerfMark(BaseBuilderBotModuleCA.BbPerfMgrPre);\n\t\t\tif (!BaseBuilderQueueEvalCA.QueueSweepDue(WaitCooldown, world.WorldTick))", StringComparison.Ordinal);
			var mhead = mgr.IndexOf("baseBuilder.BbPerfMark(BaseBuilderBotModuleCA.BbPerfMgrHead);\n\t\t\tforeach (var queue in AIUtils.FindQueues(player, Category))", StringComparison.Ordinal);
			var visit = mgr.IndexOf("baseBuilder.BbPerfVisit();\n\t\t\t\tif (VisitPlacementQueue(bot, queue))", StringComparison.Ordinal);
			var queues = mgr.IndexOf("baseBuilder.BbPerfMark(BaseBuilderBotModuleCA.BbPerfMgrQueues);", StringComparison.Ordinal);
			var tail = mgr.IndexOf("WaitCooldownStarted = true;\n\t\t\tbaseBuilder.BbPerfMark(BaseBuilderBotModuleCA.BbPerfMgrTail);", StringComparison.Ordinal);
			Assert.That(pre, Is.GreaterThan(0));
			Assert.That(mhead, Is.GreaterThan(pre));
			Assert.That(visit, Is.GreaterThan(mhead));
			Assert.That(queues, Is.GreaterThan(visit));
			Assert.That(tail, Is.GreaterThan(queues));
			Assert.That(mgr, Does.Contain("ResumePlacementSearches(bot);\n\t\t\t\tResumePendingAnywhere(bot);\n\t\t\t\treturn;"), "the pinned off-sweep branch is untouched");

			var perf = Source(Perf);
			Assert.That(perf, Does.Contain("internal const int BbPerfPre = 0;"));
			Assert.That(perf, Does.Contain("internal const int BbPerfEcon = 3;"));
			Assert.That(perf, Does.Contain("internal const int BbPerfMgrPre = 4;"));
			Assert.That(perf, Does.Contain("internal const int BbPerfMgrTail = 7;"));
		}
	}
}
