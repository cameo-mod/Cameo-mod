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
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class BotDecisionLogStateRecordTest
	{
		// BOT-DECISION-LOG-01 B4: the expansion planner's decision-log records observe only plain fields. None of them may
		// reach the MCV reservation scan (ActiveMcvReservationCenters, AddPhysicalMcvCenters, ExpandContext), which builds
		// and caches a per-tick context from a live scan that must not run on the logging path.
		[Test]
		public void ExpansionPlannerDecisionLogNeverReadsTheMcvReservationScan()
		{
			var path = Path.Combine(AppContext.BaseDirectory, "source", "mods", "Cameo", "Traits", "BotModules", "ExpansionPlannerBotModule.DecisionLog.cs");
			var source = File.ReadAllText(path).Replace("\r\n", "\n");
			Assert.That(source, Does.Contain("public void DescribeState(IBotDecisionSink sink, int tick)"), "the state record is found");
			Assert.That(source, Does.Not.Contain("active_mcv_reservations"), "the state record has no MCV reservation field");
			Assert.That(source, Does.Not.Contain("ActiveMcvReservationCenters"));
			Assert.That(source, Does.Not.Contain("AddPhysicalMcvCenters"));
			Assert.That(source, Does.Not.Contain("ExpandContext").And.Not.Contain("ReadAlliedAssets").And.Not.Contain("ReadPhysicalMcvs"));
		}
	}
}
