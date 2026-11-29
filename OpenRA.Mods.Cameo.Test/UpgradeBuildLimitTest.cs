#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// UQ-02 BuildLimit gap: an upgrade-service item at its BuildLimit was offered and refused silently by ResolveOrder on every pass.
	// The predicate is pure and tested directly; the wiring is pinned in source (no headless world fixture), as in UpgradeQueueServiceTest.
	[TestFixture]
	public sealed class UpgradeBuildLimitTest
	{
		static string Unit() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs")).Replace("\r\n", "\n");

		[Test]
		public void AnItemWithNoLimitIsNeverAtTheLimit()
		{
			Assert.That(UpgradeServiceCA.AtBuildLimit(0, 0), Is.False);
			Assert.That(UpgradeServiceCA.AtBuildLimit(0, 50), Is.False);
		}

		[Test]
		public void AnItemIsAtTheLimitOnceTheCountReachesIt()
		{
			Assert.That(UpgradeServiceCA.AtBuildLimit(1, 0), Is.False);
			Assert.That(UpgradeServiceCA.AtBuildLimit(1, 1), Is.True, "a limit-1 item already owned, queued or reserved is not offered again");
			Assert.That(UpgradeServiceCA.AtBuildLimit(2, 1), Is.False);
			Assert.That(UpgradeServiceCA.AtBuildLimit(2, 2), Is.True);
			Assert.That(UpgradeServiceCA.AtBuildLimit(2, 5), Is.True);
		}

		[Test]
		public void TheLiveCandidateLoopChoosesWithTheLimitAwareHelperOnly()
		{
			var src = Unit();
			var from = src.IndexOf("void ServeUpgradeQueues(IBot bot)", StringComparison.Ordinal);
			var to = src.IndexOf("void TryBuildOpeningDefense(IBot bot)", from, StringComparison.Ordinal);
			var service = src.Substring(from, to - from);
			// the live choice drops at-limit items; no plain choice over the candidates can pick one
			Assert.That(service, Does.Contain("UpgradeServiceCA.ChooseBelowLimit(candidates, inProduction, heldByPause"), "the live choice is the limit-aware one");
			Assert.That(service, Does.Not.Contain("UpgradeServiceCA.Choose(candidates"), "no plain choice over the candidates");
			Assert.That(service, Does.Contain("BuildLimitFor(queue, byName[name])"), "the limit is the engine's BuildLimit for this queue");
		}

		[Test]
		public void TheLimitCountMirrorsTheEngineCountOwnedQueuedAndReserved()
		{
			var src = Unit();
			var from = src.IndexOf("int BuildLimitCountFor(ActorInfo item)", StringComparison.Ordinal);
			var to = src.IndexOf("void ServeUpgradeQueues(IBot bot)", from, StringComparison.Ordinal);
			var count = src.Substring(from, to - from);
			Assert.That(count, Does.Contain("ActorsHavingTrait<Buildable>()"), "owned, as ProductionQueue.BuildLimitCount");
			Assert.That(count, Does.Contain("AllQueued()"), "queued, as ProductionQueue.BuildLimitCount");
			Assert.That(count, Does.Contain("IBuildLimitReservations"), "reserved, as ProductionQueue.BuildLimitCount");
		}

		[Test]
		public void ALimitReachedItemIsNotRechosenOnEachPassUntilItsCountFalls()
		{
			// "a" carries the higher weight, so the plain choice picks it; at its limit it must be skipped every pass.
			var items = new List<UpgradeServiceCA.Candidate> { new("a", 0, 5), new("b", 0, 1) };
			var excluded = new HashSet<string>();
			var count = new Dictionary<string, int> { ["a"] = 1, ["b"] = 0 };
			int Limit(string n) => n == "a" ? 1 : 0;
			int Count(string n) => count[n];

			Assert.That(UpgradeServiceCA.Choose(items, excluded, false), Is.EqualTo(0), "without the gate the limit-reached item wins");
			for (var pass = 0; pass < 3; pass++)
				Assert.That(UpgradeServiceCA.ChooseBelowLimit(items, excluded, false, Limit, Count), Is.EqualTo(1), "pass " + pass + ": the at-limit item is not chosen");

			count["a"] = 0;
			Assert.That(UpgradeServiceCA.ChooseBelowLimit(items, excluded, false, Limit, Count), Is.EqualTo(0), "re-offered once its count falls below the limit");
		}

		[Test]
		public void AnUnlimitedItemNeverReadsItsCount()
		{
			var items = new List<UpgradeServiceCA.Candidate> { new("a", 0, 5), new("b", 0, 1) };
			var read = new List<string>();
			int Count(string n) { read.Add(n); return 99; }

			Assert.That(UpgradeServiceCA.ChooseBelowLimit(items, new HashSet<string>(), false, _ => 0, Count), Is.EqualTo(0));
			Assert.That(read, Is.Empty, "BuildLimit 0 skips the world scan entirely");
		}

		[Test]
		public void TheLimitTestUsesTheSameBuildableInfoTheEngineResolvesOrdersWith()
		{
			var src = Unit();
			var from = src.IndexOf("int BuildLimitFor(ProductionQueue queue, ActorInfo item)", StringComparison.Ordinal);
			var to = src.IndexOf("int BuildLimitCountFor(ActorInfo item)", from, StringComparison.Ordinal);
			Assert.That(src.Substring(from, to - from), Does.Contain("BuildableInfo.GetTraitForQueue(item, queue.Info.Type)"));
		}
	}
}
