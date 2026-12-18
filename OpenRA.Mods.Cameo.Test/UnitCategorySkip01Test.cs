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

namespace OpenRA.Mods.Cameo.Test
{
	// INF-STARVE-01 (Orchestrator 12-18; PT1217_USER_VS_BOT_01 section 7): the DEV row ub_category_skip is observation only. Source pins: every hook is a [Conditional] call that a
	// release build drops, the DEV state is inside CAMEO_DEV_LOGGING, and no hook sits in a decision expression.
	[TestFixture]
	public sealed class UnitCategorySkip01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Dir = "mods/CA/Traits/BotModules/";

		[Test]
		public void TheHooksAreConditionalAndTheStateIsDevOnly()
		{
			var row = Source(Dir + "UnitBuilderBotModuleCA.CategorySkip01.cs");
			foreach (var method in new[] { "void CatSkip(string category, string reason)", "void CatPass(int gapTicks)", "void CatSkipDescribeState(IBotDecisionSink sink, int tick)" })
				Assert.That(row, Does.Contain("[Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\t" + method), method);

			var devFields = row.IndexOf("#if CAMEO_DEV_LOGGING\n\t\treadonly Dictionary<string, Dictionary<string, int>> catSkipCounts", StringComparison.Ordinal);
			Assert.That(devFields, Is.GreaterThan(0), "the counters exist only in a DEV build");
			Assert.That(row, Does.Contain(".Str(\"name\", \"ub_category_skip\")"));
			foreach (var banned in new[] { "Random", "QueueOrder", "StartProduction" })
				Assert.That(row, Does.Not.Contain(banned), banned);
		}

		[Test]
		public void EveryCategorySkipReasonIsRecordedAtItsCut()
		{
			var ub = Source(Dir + "UnitBuilderBotModuleCA.cs");
			foreach (var reason in new[] { "upgrade_service", "no_queue", "sweep_stop", "queue_covered", "no_free_slot", "first_round_deferred", "capped_out", "roll_empty", "roll_none_affordable", "ordered", "no_order", "budget_stopped", "budget_ok" })
				Assert.That(ub, Does.Contain("\"" + reason + "\""), reason);

			Assert.That(ub, Does.Contain("CatPass(visitGapTicks);"));
			Assert.That(ub, Does.Contain("var offerBudget = offers;"));

			// a hook is a statement of its own, never part of an if/while condition or a returned value
			foreach (var line in ub.Split('\n'))
				if (line.Contains("CatSkip(") || line.Contains("CatPass("))
					Assert.That(line.TrimStart(), Does.StartWith("CatSkip(").Or.StartWith("CatPass("), line);
		}

		[Test]
		public void TheStateRowIsWrittenFromTheStateDump()
		{
			var log = Source(Dir + "UnitBuilderBotModuleCA.DecisionLog.cs");
			Assert.That(log.IndexOf("CatSkipDescribeState(sink, tick);", StringComparison.Ordinal), Is.GreaterThan(log.IndexOf("F0DescribeState(sink, tick);", StringComparison.Ordinal)));
		}

		[Test]
		public void ThePinnedFillLinesAreUntouched()
		{
			var ub = Source(Dir + "UnitBuilderBotModuleCA.cs");
			Assert.That(ub, Does.Contain("var freeSlots = depthQueue ? QueueDepthCA.FreeSlots(queuedItems, loadedTicks, visitGapTicks) : LiveFreeSlots(queue);"));
			Assert.That(ub, Does.Contain("for (var k = 0; k < queues.Count && offers > 0; k++)"));
			Assert.That(ub, Does.Contain("var offers = UnitProducerServiceCA.OfferBudget(queues.Count, maxQueues);"));
		}
	}
}
