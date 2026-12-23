// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Diagnostics;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class LearnProcessDevTest
	{
		[Test]
		public void PairOrNeither()
		{
			using var p = Process.GetCurrentProcess();
			Assert.That(LearnProcessDev.Current, Is.EqualTo(new LearnProcessDev(p.Id, p.StartTime.ToUniversalTime().Ticks)));
			Assert.That(LearnProcessDev.Read(() => throw new InvalidOperationException()), Is.EqualTo(default(LearnProcessDev)));
			Assert.That(LearnProcessDev.Read(() => (1, 0L)), Is.EqualTo(default(LearnProcessDev)));
			Assert.That(LearnProcessDev.Read(() => (0, 1L)), Is.EqualTo(default(LearnProcessDev)));
		}

		[Test]
		public void CountBatchesAsRecordsOnlyWhenSettled()
		{
			var bad = new AiLogStreamSnapshot(1, 1, 0, 0, 1, 1, 1, 0, 0, 1);
			var counts = LearnProcessDev.Counts(true, 1, 2, bad, default, 4, 0);
			Assert.That(counts.Errors, Is.EqualTo(4L));
			Assert.That(counts.Discards, Is.EqualTo(6L));
			Assert.That(LearnProcessDev.Counts(false, 0, 0, default, default, 4, 0).Errors, Is.Null);
			Assert.That(LearnProcessDev.Counts(true, 0, 0, default, default, 4, 0).Discards, Is.Null);
		}

		[Test]
		public void NoReceiptTypesInRuntimeMod()
		{
			var mod = typeof(OpenRA.Mods.Cameo.Traits.BotModules.LearnAllBotModule).Assembly;
			Assert.That(mod.GetType("OpenRA.Mods.Cameo.Traits.LearnProcessDev"), Is.Null);
			Assert.That(mod.GetType("OpenRA.Mods.Cameo.Traits.LearnEndDev"), Is.Null);
		}
	}
}
