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
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// REF-LATENCY-01 (RCA REF_STALL_RCA_01, playtest 1v1 2026-12-06): the refinery episode read "still queued 9 ticks after the order" as a rejection,
	// while an order needs 12 to 14 ticks. Every finished refinery was ordered again at another cell, and the log looked for the building at that second cell.
	[TestFixture]
	public sealed class RefLatency01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheLatencyBoundIsTheMeasuredFourteenTicks()
		{
			Assert.That(new ExpansionPlannerBotModuleInfo().RefineryOrderLatencyTicks, Is.EqualTo(14));
		}

		[Test]
		public void FourteenIsTheLargestValueTheLintAllows()
		{
			Assert.That(RefinerySiteSearchLogic.LatencyLintFailures(14), Is.Empty);
			Assert.That(RefinerySiteSearchLogic.LatencyLintFailures(15), Is.Not.Empty);
		}

		[Test]
		public void AnOrderIsOverdueOnlyAfterTheBound()
		{
			Assert.That(RefinerySiteSearchLogic.OrderOverdue(1069 + 9, 1069, 14), Is.False, "the tick the old bound re-ordered at");
			Assert.That(RefinerySiteSearchLogic.OrderOverdue(1069 + 13, 1069, 14), Is.False);
			Assert.That(RefinerySiteSearchLogic.OrderOverdue(1069 + 14, 1069, 14), Is.False, "exactly 14 ticks is on time");
			Assert.That(RefinerySiteSearchLogic.OrderOverdue(1069 + 15, 1069, 14), Is.True, "15 ticks is a rejection");
		}

		[Test]
		public void TheEpisodeUsesTheInclusiveBound()
		{
			var src = Source("mods/CA/Traits/BotModules/BotModuleLogic/RefinerySiteSearch.cs");
			Assert.That(src, Does.Contain("if (e.Outstanding != null && RefinerySiteSearchLogic.OrderOverdue(now, e.OrderTick, latency))"));
			Assert.That(src, Does.Not.Contain("now >= e.OrderTick + latency"));
		}

		[Test]
		public void ATransitionCarriesThePlacementReceipt()
		{
			var placed = new BotQueueTransition(8121, "td_gdi_tiberiumrefinery", "Building", BuildingType.Refinery, 4, 15,
				BotQueueTransitionKind.Placed, BotQueueTransitionReason.None, true, true, BotQueueCancellationClass.None,
				new CPos(85, 43), 1234);
			Assert.That(placed.Site, Is.EqualTo(new CPos(85, 43)));
			Assert.That(placed.PlacedActorId, Is.EqualTo(1234u));

			var queued = new BotQueueTransition(7357, "td_gdi_tiberiumrefinery", "Building", BuildingType.Refinery, 4, 15,
				BotQueueTransitionKind.Queued, BotQueueTransitionReason.None, true, true, BotQueueCancellationClass.None);
			Assert.That(queued.Site, Is.Null);
			Assert.That(queued.PlacedActorId, Is.EqualTo(0u));
		}

		[Test]
		public void ConcurrentProducerHoldsUseDistinctKeysAndEmitProducer()
		{
			var src = Source("mods/Cameo/Traits/BotModules/BuildQueueDecisionObserver.cs");
			Assert.That(src, Does.Contain("var key = (transition.ProducerActorId, transition.Queue, transition.ItemId, transition.EpisodeId);"));
			Assert.That(src, Does.Contain("heldByItem.TryGetValue(key"));
			Assert.That(src, Does.Contain("heldByItem.Remove(key);"));
			Assert.That(src, Does.Contain(".Long(\"producer\", transition.ProducerActorId)"));
		}

		[Test]
		public void TheDecisionLogWritesTheCellAndTheProvingActor()
		{
			var src = Source("mods/Cameo/Traits/BotModules/BuildQueueDecisionObserver.cs");
			Assert.That(src, Does.Contain("line.Int(\"cx\", site.X).Int(\"cy\", site.Y);"));
			Assert.That(src, Does.Contain("line.Long(\"actor\", transition.PlacedActorId);"));
		}
	}
}
