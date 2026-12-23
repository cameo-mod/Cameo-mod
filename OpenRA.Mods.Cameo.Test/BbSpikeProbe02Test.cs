#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
#if CAMEO_DEV_LOGGING
using OpenRA.Mods.CA.Traits;
#endif

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class BbSpikeProbe02Test
	{
		static string Source(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void OwnerTerminalVerdictsAreCountedBeforeTheLegacyFallbackScope()
		{
			var source = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			var placement = source.Split("int claimRadius, int claimFieldId = -1)")[1]
				.Split("const int FartherCellsPerCall")[0];
			var ownerNone = placement.IndexOf("bbSpike?.ProvenNone();", StringComparison.Ordinal);
			var ownerSuccess = placement.IndexOf("bbSpike?.OwnerServed();", StringComparison.Ordinal);
			var fallbackStart = placement.IndexOf("var scanStart =", StringComparison.Ordinal);
			var firstMove = placement.IndexOf("firstMove = System.Diagnostics.Stopwatch.GetTimestamp();", StringComparison.Ordinal);

			Assert.That(ownerNone, Is.GreaterThan(0));
			Assert.That(ownerSuccess, Is.GreaterThan(ownerNone));
			Assert.That(fallbackStart, Is.GreaterThan(ownerSuccess));
			Assert.That(firstMove, Is.GreaterThan(fallbackStart));
			Assert.That(placement, Does.Contain("bbSpike?.FallbackComplete(lawStart, scanStart, firstMove"));
		}

		[Test]
		public void DetailsAndTerminalReceiptsArePublishedOnlyByTheBoundedDelayedPump()
		{
			var probe = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderBotModuleCA.BbSpikeProbe.cs");
			Assert.That(probe, Does.Contain("#if CAMEO_DEV_LOGGING\nusing System;"));
			Assert.That(probe, Does.Contain("const int PublishBudget = 32;"));
			Assert.That(probe, Does.Contain("FinalSummaries = new(128);"));
			Assert.That(probe, Does.Contain("Game.RunAfterDelay(50, Callback);"));
			Assert.That(probe, Does.Contain("while (count < PublishBudget && FinalSummaries.TryRead(out var final))"));
			Assert.That(probe, Does.Contain("BbSpikePublishPump.Offer(detail)"));
		}

#if CAMEO_DEV_LOGGING
		[TestCase(0, 1000000, false)]
		[TestCase(10, 1000000, false)]
		[TestCase(11, 4999, false)]
		[TestCase(11, 5000, true)]
		public void ThresholdStartsOnTickElevenAndIncludesExactlyFiveMilliseconds(int tick, long elapsed, bool expected) =>
			Assert.That(BbSpikeVisitProbe.IsSlow(tick, elapsed, 1000000), Is.EqualTo(expected));
#endif
	}
}
