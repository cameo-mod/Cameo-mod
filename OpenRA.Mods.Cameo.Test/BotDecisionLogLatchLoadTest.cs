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
	public sealed class BotDecisionLogLatchLoadTest
	{
		// LATCH-LOAD-01 (Leader ruling 12-06): the planner resolves its five ablation latches and the lobby cache allyBuildEnabled once, in the
		// constructor, right after the owner is set. The decision-log record never makes a first call. The test project has no World fixture, so
		// the order is pinned by source text.
		static string Read(string name) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods", "Cameo", "Traits", "BotModules", name)).Replace("\r\n", "\n");

		[Test]
		public void ConstructorResolvesTheLoadTimeAblationsRightAfterTheOwnerIsSet()
		{
			var source = Read("ExpansionPlannerBotModule.cs");
			const string owner = "player = self.Owner;";
			var ownerAt = source.IndexOf(owner, StringComparison.Ordinal);
			var callAt = source.IndexOf("ResolveLoadTimeAblations();", StringComparison.Ordinal);
			Assert.That(ownerAt, Is.GreaterThanOrEqualTo(0), "the constructor sets the owner");
			Assert.That(callAt, Is.GreaterThan(ownerAt), "the resolve call comes after the owner is known");
			var between = source.Substring(ownerAt + owner.Length, callAt - ownerAt - owner.Length);
			Assert.That(between.Trim(), Is.Empty, "nothing runs between the owner and the resolve call");
		}

		[Test]
		public void TheLoadTimeResolveCoversEveryLatchTheDecisionLogReads()
		{
			var load = Read("ExpansionPlannerBotModule.LatchLoad.cs");
			Assert.That(load, Does.Contain("void ResolveLoadTimeAblations()"));
			Assert.That(load, Does.Contain("ablateCrawlAdvance.Off(player, AblationIds.CrawlAdvanceOnly)"));
			Assert.That(load, Does.Contain("ablateCrawlSearch.Off(player, AblationIds.CrawlAdvanceSearch)"));
			Assert.That(load, Does.Contain("ablateMcvDeployFail.Off(player, AblationIds.McvDeployFailPark)"));
			Assert.That(load, Does.Contain("ablateCrawlAllyAnchor.Off(player, AblationIds.CrawlAllyAnchor)"));
			Assert.That(load, Does.Contain("ablateMcvLeaseStall.Off(player, AblationIds.McvLeaseStallRelease)"));
			Assert.That(load, Does.Contain("allyBuildEnabled ??= world.WorldActor.TraitOrDefault<MapBuildRadius>()"));
		}

		[Test]
		public void TheDecisionLogRecordNeverMakesALatchOrLobbyCacheCall()
		{
			var log = Read("ExpansionPlannerBotModule.DecisionLog.cs");
			Assert.That(log, Does.Not.Contain(".Off("), "the record makes no ablation call of its own");
			Assert.That(log, Does.Not.Contain("??="), "the record fills no lazy cache");
		}
	}
}
