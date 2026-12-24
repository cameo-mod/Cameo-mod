#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class SquadShadowCoverageTest
	{
		[Test]
		public void QueueCountCanDisagreeWithThePathCounters()
		{
			var queue = new SquadShadowAccounting();
			queue.Enqueue();
			Assert.That(queue.Classify(false, false, false, 4), Is.False);
			Assert.That(queue.FirstReadyTick, Is.Null);
			queue.Enqueue();
			Assert.That(queue.Classify(true, false, false, 4), Is.False);
			queue.NoteReady(true, 5);
			queue.Enqueue();
			Assert.That(queue.Classify(true, true, true, 6), Is.False, "emergency wins the partition");
			queue.Enqueue();
			Assert.That(queue.Classify(false, true, true, 7), Is.False);

			var paths = new SquadShadowCounts[4];
			for (var i = 0; i < paths.Length; i++)
			{
				queue.Enqueue();
				Assert.That(queue.Classify(false, false, true, 8 + i), Is.True);
				paths[i].Count(i == 0);
			}

			Assert.That(queue.FirstReadyTick, Is.EqualTo(5));
			Assert.That(queue.NotReady, Is.EqualTo(1));
			Assert.That(queue.Emergency, Is.EqualTo(2));
			Assert.That(queue.BeforeReady, Is.EqualTo(2));
			Assert.That(queue.Parting, Is.EqualTo(1));
			Assert.That(queue.Eligible, Is.EqualTo(4));
			long PathTotal() => paths[0].UnderFire + paths[1].Normal + paths[2].Normal + paths[3].Normal;
			var excluded = queue.Emergency + queue.Parting + queue.NotReady;
			Assert.That(excluded + PathTotal(), Is.EqualTo(queue.All));
			paths[3] = default;
			Assert.That(excluded + PathTotal(), Is.Not.EqualTo(queue.All), "a missed path must change the proof");
		}

		[Test]
		public void FirstSixteenSamplesShareTheBudgetAcrossSeats()
		{
			var samples = new SquadShadowSamples();
			for (var i = 0; i < 16; i++)
				Assert.That(samples.Reserve((uint)(i % 2), i, "SquadManagerBotModuleCA@0", "Move", 4, 1, i % 2 == 0),
					Is.EqualTo(i));

			Assert.That(samples.Reserve(2, 16, "SquadManagerBotModuleCA@0", "Attack", 1, 1, true), Is.EqualTo(-1));
			Assert.That(samples.Count, Is.EqualTo(16));
			Assert.That(samples.At(15).Seat, Is.EqualTo(1u));
			Assert.That(samples.At(15).Members, Is.EqualTo(4));
			Assert.That(samples.At(15).MissingStamps, Is.EqualTo(1));
		}

		[Test]
		public void ExactQueueOccurrenceSurvivesDeferralAndCompletesOnlyOnce()
		{
			var samples = new SquadShadowSamples();
			var first = samples.Reserve(0, 3, "SquadManagerBotModuleCA@0", "Attack", 1, 1, true);
			var other = samples.Reserve(0, 3, "SquadManagerBotModuleCA@0", "Attack", 1, 1, true);
			var prior = new object();
			var deferred = new object();
			var secondOrder = new object();
			samples.Bind(first, prior);
			samples.Bind(other, secondOrder);
			samples.Rebind(prior, deferred);
			samples.Complete(prior, "refused");
			Assert.That(samples.At(first).Outcome, Is.EqualTo("pending_at_end"));
			samples.Complete(deferred, "dispatched");
			samples.Complete(deferred, "dispatch_unknown");
			samples.Complete(secondOrder, "evicted");
			Assert.That(samples.At(first).Outcome, Is.EqualTo("dispatched"));
			Assert.That(samples.At(other).Outcome, Is.EqualTo("evicted"));
		}
	}
}
#endif
