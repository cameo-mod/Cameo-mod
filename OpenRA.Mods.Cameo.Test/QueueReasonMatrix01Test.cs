#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class QueueReasonMatrix01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods", "CA", "Traits", "BotModules", file)).Replace("\r\n", "\n");

#if CAMEO_DEV_LOGGING
		[Test]
		public void BudgetBoundsRowsAndReportsSuppressionAtNextTick()
		{
			var budget = new QueueReasonBudget();
			for (var i = 0; i < 32; i++)
			{
				Assert.That(budget.Admit(42, out var previous, out _), Is.True);
				Assert.That(previous, Is.Zero);
			}

			Assert.That(budget.Admit(42, out _, out _), Is.False);
			Assert.That(budget.Admit(42, out _, out _), Is.False);
			Assert.That(budget.Admit(43, out var lost, out var lostTick), Is.True);
			Assert.That(lost, Is.EqualTo(2));
			Assert.That(lostTick, Is.EqualTo(42));
			Assert.That(budget.Admit(43, out var repeated, out _), Is.True);
			Assert.That(repeated, Is.Zero);
		}
#endif

		[Test]
		public void ExistingClassifierKeepsAllDistinctReasonGatePairs()
		{
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 1, 0, 0, 0, 0, null)), Is.EqualTo((QueueBusyCA.CashStarved, (string)null)));
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 0, 1, 0, 0, 0, null)), Is.EqualTo((QueueBusyCA.NoLegalSpace, (string)null)));
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 0, 0, 1, 0, 0, null)), Is.EqualTo((QueueBusyCA.LimitReached, (string)null)));
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 0, 0, 0, 0, 0, null, 1)), Is.EqualTo((QueueBusyCA.EconHoldNoJustifiedItem, (string)null)));
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(1, 0, 0, 0, 0, 0, null)), Is.EqualTo((QueueBusyCA.BugOther, "rescue_missed_feasible")));
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 0, 0, 0, 0, 1, "ref2_holds")), Is.EqualTo((QueueBusyCA.BugOther, "ref2_holds")));
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 0, 0, 0, 1, 0, null)), Is.EqualTo((QueueBusyCA.BugOther, "all_delayed")));
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 0, 0, 0, 0, 0, null)), Is.EqualTo((QueueBusyCA.BugOther, "no_candidate")));
		}

		[Test]
		public void HooksUseExistingObservationsAndStayInDev()
		{
			var sample = Source("UnitBuilderBotModuleCA.IdleQueueF0.cs");
			Assert.That(sample, Does.Contain("if (Info.QueueReasonMatrix && DecisionLogOn)\n\t\t\t\t\tQueueReasonObserve(queue, \"sample\", state.ToString(), null, -1, -1, true, force);"));
			Assert.That(sample, Does.Contain("F0SampleQueues(true);"));
			Assert.That(sample, Does.Contain("!force && f0LastSample >= 0"));
			var unit = Source("UnitBuilderBotModuleCA.cs");
			var release = unit.IndexOf("if (StaleVoteReleased(held, baseBuilderPause))", StringComparison.Ordinal);
			var branch = unit.IndexOf("if (held)", release, StringComparison.Ordinal);
			var receipt = unit.IndexOf("QueueReasonObserve(null, \"global_hold\"", branch, StringComparison.Ordinal);
			var existing = unit.IndexOf("NoteProductionGate(\"held\"", branch, StringComparison.Ordinal);
			Assert.That(release, Is.GreaterThanOrEqualTo(0));
			Assert.That(branch, Is.GreaterThan(release));
			Assert.That(receipt, Is.GreaterThan(branch).And.LessThan(existing));
			var builder = Source("BotModuleLogic/BaseBuilderQueueManagerCA.QueueBusy01.cs");
			Assert.That(builder, Does.Contain("QueueReasonBase(sink, queue, reason, gate, snapshot.Bank);"));
			Assert.That(builder, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tif (baseBuilder.Info.QueueReasonMatrix)\n\t\t\t\tQueueReasonBase(sink, queue, reason, gate, snapshot.Bank);\n#endif"));
			var implementation = Source("QueueReasonMatrix.Dev.cs");
			Assert.That(implementation, Does.Contain("#if CAMEO_DEV_LOGGING"));
			Assert.That(implementation, Does.Contain("\"coverage\", \"partial\""));
			Assert.That(implementation, Does.Contain("\"unknown_unsampled\""));
			Assert.That(implementation, Does.Not.Contain("BuildableItems("));
		}
	}
}