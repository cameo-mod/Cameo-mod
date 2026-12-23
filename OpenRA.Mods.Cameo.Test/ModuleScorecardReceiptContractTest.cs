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
	public sealed class ModuleScorecardReceiptContractTest
	{
		static string DevSource(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods", "Cameo.Dev", file));

		[Test]
		public void PlacementWriterNeedsExplicitDevOptInAndTheDecisionSink()
		{
			var writer = DevSource("ModuleScorecardReceiptWriterDev.cs");
			Assert.That(writer, Does.Contain("#if CAMEO_DEV_LOGGING"));
			Assert.That(writer, Does.Contain("Cameo.ModuleScorecardReceipts"));
			Assert.That(writer, Does.Contain("sink == null || !sink.Enabled || !CameoDevArgs.IsEnabled(SwitchArg)"));
			Assert.That(writer, Does.Contain("AblationGate.Off(player, AblationIds.BotDecisionLog)"));
			Assert.That(writer, Does.Not.Contain("QueueOrder("));
		}

		[Test]
		public void PlacementConfirmationUsesTheQueueOwnersActorReceipt()
		{
			var observer = DevSource("AiEconomyHealthRecorderDev.cs");
			Assert.That(observer, Does.Contain("scorecard?.ObservePlacement(self.Owner, transition);"));
			var writer = DevSource("ModuleScorecardReceiptWriterDev.cs");
			Assert.That(writer, Does.Contain("transition.Kind == BotQueueTransitionKind.Placed && transition.PlacedActorId != 0"));
			Assert.That(writer, Does.Contain("placed ? \"own_world_placement\" : null"));
			Assert.That(writer, Does.Contain("open.Count >= MaxOpen"));
			Assert.That(writer, Does.Contain("issuers.Count >= MaxIssuers"));
		}

		[Test]
		public void FinalScopeRecordsPrecedeTheExistingDecisionLogEnd()
		{
			var installer = DevSource("CameoDevLogSinkInstaller.cs");
			var seal = installer.IndexOf("Scorecard?.Finish(world.WorldTick);", StringComparison.Ordinal);
			var end = installer.IndexOf("decisions?.Finish(world.WorldTick);", StringComparison.Ordinal);
			Assert.That(seal, Is.GreaterThanOrEqualTo(0));
			Assert.That(end, Is.GreaterThan(seal));
		}
	}
}
