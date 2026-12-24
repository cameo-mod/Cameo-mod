#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class McvGraceContractTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source",
			"mods", "Cameo", "Traits", "BotModules", file));

		[TestCase(1000, 1000, 0, true)]
		[TestCase(1000, 1071, 1, true)]
		[TestCase(1000, 1001, 2, false)]
		[TestCase(1000, 1072, 0, false)]
		[TestCase(-1, 1000, 0, false)]
		public void OwnerVisitAndAbsoluteTickBoundsAreIndependent(int failedAt, int now, int visits, bool mayDefer)
		{
			Assert.That(ExpansionPlannerBotModule.McvGraceMayDefer(failedAt, now, visits), Is.EqualTo(mayDefer));
		}

		[Test]
		public void TaggedPlanUsesManagerFactoriesAndNoDirectOrders()
		{
			var source = Source("ExpansionPlannerBotModule.McvGrace.cs");
			Assert.That(source, Does.Contain("BotMcvPlan.FieldSiteWithRejection(centre, normal.Via, state.Token)"));
			Assert.That(source, Does.Contain("BotMcvPlan.RecoverAtField(candidate.Cell, candidate.Field.Center, candidate.Via, state.Token)"));
			Assert.That(source, Does.Contain("state.TerminalTick + McvGraceNoCellBackoffTicks"));
			Assert.That(source, Does.Contain("state.LocalMoveIssued |= state.LocalMoveProposed"));
			Assert.That(source, Does.Not.Contain("QueueOrder("));
			Assert.That(source, Does.Not.Contain("CrawlStallClock"));
		}
	}
}
